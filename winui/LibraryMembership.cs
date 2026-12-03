// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private sealed record GameImport(Game[] Games, bool Match);

    private Task RefreshLibrary() => RefreshLibrary(discover: false);

    private async Task RefreshLibrary(bool discover)
    {
        var feedback = discover ? BeginRescanFeedback() : Task.CompletedTask;
        scanning.IsActive = !discover;
        ScanResult result;
        try
        {
            var scope = selectedScope;
            var alreadyLoaded = metadata.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var refreshed = await Task.Run(() =>
            {
                var (saved, scanned) = Library.RefreshSaved(discover, scope);
                var entries = saved.Members ?? [];
                var cached = entries.Where(entry => !alreadyLoaded.Contains(entry.Folder)).Select(entry =>
                    (entry.Folder, Details: Metadata.Read(new Game(entry.Title, entry.Engine, entry.Folder, [])))).ToArray();
                return (Saved: saved, Scanned: scanned, Cached: cached);
            });
            settings = refreshed.Saved;
            result = refreshed.Scanned;
            foreach (var (folder, data) in refreshed.Cached) metadata.TryAdd(folder, data);
            await feedback;
        }
        finally
        {
            if (discover) EndRescanFeedback();
            scanning.IsActive = false;
        }
        ShowMembers(result);
        if (discover) await ReviewCandidates([], result, rescan: true);
    }

    private void ShowMembers(ScanResult inspected)
    {
        var known = inspected.Games.ToDictionary(game => game.Folder, StringComparer.OrdinalIgnoreCase);
        var members = (settings.Members ?? []).Select(entry => known.TryGetValue(entry.Folder, out var game)
            ? game : new Game(entry.Title, entry.Engine, entry.Folder, []));
        scan = inspected with { Games = members.OrderBy(x => x.Folder, StringComparer.OrdinalIgnoreCase).ToArray() };
        UpdateScopes();
        RefreshCards();
        Render();
        _ = FetchNewMetadata();
    }

    private async Task PickSources(bool single)
    {
        var picker = new FolderPicker(AppWindow.Id);
        var picked = await picker.PickMultipleFoldersAsync();
        if (picked is null || picked.Count == 0) return;
        var sources = picked.DistinctBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(x => GameSource.From(x.Path, single)).ToArray();
        await ReviewSources(sources);
    }

    private async Task ReviewSources(GameSource[] sources)
    {
        settings = Settings.Load();
        scanning.IsActive = true;
        ScanResult found;
        try
        {
            found = await Task.Run(() =>
            {
                var games = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase);
                int unmatched = 0, unreadable = 0;
                foreach (var source in sources)
                {
                    var result = Library.ScanSource(source, settings.Manual);
                    foreach (var game in result.Games)
                        if (game.SteamAppId is not null || games.GetValueOrDefault(game.Folder)?.SteamAppId is null)
                            games[game.Folder] = game;
                    unmatched += result.Unmatched;
                    unreadable += result.Unreadable;
                }
                return new ScanResult(games.Values.ToArray(), unmatched, unreadable);
            });
        }
        finally { scanning.IsActive = false; }
        await ReviewCandidates(sources, found);
    }

    private async Task ReviewCandidates(GameSource[] requested, ScanResult found, bool rescan = false)
    {
        var roots = requested.Where(s => !s.Single && !settings.Sources.Any(x =>
            !x.Single && string.Equals(s.Path, x.Path, StringComparison.OrdinalIgnoreCase))).ToArray();
        var singles = requested.Where(s => s.Single).ToArray();
        var candidates = settings.Candidates(found).Concat(found.Games.Where(game =>
            singles.Any(s => s.Covers(game.Folder)) && !settings.Sources.Any(s => s.Single && s.Covers(game.Folder))))
            .DistinctBy(x => x.Folder, StringComparer.OrdinalIgnoreCase).ToArray();
        if (candidates.Length == 0 && roots.Length == 0)
        {
            var message = found.Games.Count == 0 ? "未找到游戏" : $"已识别 {found.Games.Count} 款游戏，均已在库中";
            if (found.RemovedInstallations > 0) message += $" · 已移除 {found.RemovedInstallations} 款本机已删除的游戏";
            if (found.Unmatched > 0) message += $" · {found.Unmatched} 个目录未匹配";
            if (found.Unreadable > 0) message += $" · {found.Unreadable} 个目录无法读取";
            Notify(message, InfoBarSeverity.Informational);
            return;
        }
        var confirmation = await ConfirmGames(candidates, roots, found.Games.Count, rescan);
        if (confirmation is null) return;
        await AddGames(confirmation.Games,
            roots.Concat(singles.Where(source => confirmation.Games.Any(game => source.Covers(game.Folder)))).ToArray(),
            found, requested.Length > 0, confirmation.Match);
    }

    private async Task AddGames(Game[] chosen, GameSource[] roots, ScanResult found, bool resetScope, bool match)
    {
        if (chosen.Length == 0 && roots.Length == 0) return;
        var existingFolders = (settings.Members ?? []).Select(item => item.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        settings = Settings.Update(latest =>
        {
            foreach (var source in roots)
                latest = latest.AddSource(source, []);
            return latest.Include(chosen);
        });
        if (resetScope)
        {
            selectedScope = null;
            search.Text = "";
            filter.SelectedIndex = 0;
        }
        var combined = found.Games.Concat(scan.Games).Concat(chosen)
            .DistinctBy(x => x.Folder, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var game in chosen.Where(game => match && !existingFolders.Contains(game.Folder)))
        {
            if (Metadata.IsLocked(game) || CachedDetails(game) is not null) continue;
            requestedMetadata.Add(game.Folder);
        }
        var progress = match && chosen.Length > 0 ? ShowImportProgress(chosen) : null;
        ShowMembers(found with { Games = combined });
        ScrollTo(0);
        if (progress is null) return;
        var choice = await progress;
        if (choice == ImportMatchChoice.Background) _ = ShowImportResultInBackground(chosen);
        else if (choice == ImportMatchChoice.Manual) await OpenManualImport(chosen);
    }

    private async Task ShowImportResult(Game[] chosen)
    {
        await WaitForMetadataIdle();
        await Task.Delay(350);
        while (!closing && busy) await Task.Delay(200);
        if (closing) return;
        var unmatched = chosen.Where(game => !Metadata.IsLocked(game) && CachedDetails(game) is null).ToArray();
        if (unmatched.Length == 0)
        {
            Notify("导入完成，作品资料已匹配。", InfoBarSeverity.Success);
            return;
        }
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 260 };
        AutomationProperties.SetName(list, "未匹配元数据的游戏");
        foreach (var candidate in unmatched)
        {
            var row = new ListViewItem
            {
                Tag = candidate,
                Content = Group(Label(DisplayTitle(candidate), 15), Label(candidate.Folder, 12, muted: true)),
            };
            AutomationProperties.SetName(row, DisplayTitle(candidate) + " · " + candidate.Folder);
            list.Items.Add(row);
        }
        list.SelectedIndex = 0;
        var dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "有作品未匹配到元数据",
            Content = Group(
                Label($"以下 {unmatched.Length} 款游戏暂时没有作品资料。可以先打开详情手动匹配，或稍后补充自定义资料。", 13),
                list),
            PrimaryButtonText = "手动匹配", CloseButtonText = "稍后", DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (list.SelectedItems.FirstOrDefault() is not ListViewItem { Tag: Game unmatchedGame }) return;
        OpenGameDetails(unmatchedGame);
        var button = new Button { Content = "匹配元数据", FontFamily = Typeface };
        await MatchGame(unmatchedGame, button);
    }

    private async Task WaitForMetadataIdle()
    {
        var deadline = DateTime.UtcNow.AddSeconds(180);
        while (!closing && DateTime.UtcNow < deadline)
        {
            if (Metadata.EnabledProviders(settings).Length == 0) return;
            if (!fetchingMetadata && requestedMetadata.Count == 0 && forcedMetadata.Count == 0) return;
            if (!fetchingMetadata)
            {
                _ = FetchNewMetadata();
                await Task.Delay(80);
                continue;
            }
            var idle = metadataIdle;
            if (idle is null) await Task.Delay(80);
            else await Task.WhenAny(idle.Task, Task.Delay(400));
        }
    }

    private async Task PickSteamGames()
    {
        settings = Settings.Load();
        var installed = await Task.Run(Steam.InstalledGames);
        if (installed.Length == 0)
        {
            Notify("未找到本机安装的 Steam 游戏。请确认 Steam 已安装并至少登录过一次。", InfoBarSeverity.Informational);
            return;
        }
        var existing = (settings.Members ?? []).Select(member => member.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new StackPanel { Spacing = 2 };
        var search = new TextBox { PlaceholderText = "搜索已安装的 Steam 游戏", FontFamily = Typeface };
        var count = Label("", 12, muted: true);
        var selectAll = new Button { Content = "全选当前列表", FontFamily = Typeface };
        ContentDialog? dialog = null;
        bool Matches(Steam.InstalledGame game, string query) => query.Length == 0 ||
            game.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            game.Folder.Contains(query, StringComparison.OrdinalIgnoreCase);
        void Refresh()
        {
            var query = search.Text.Trim();
            options.Children.Clear();
            foreach (var game in installed.Where(game => Matches(game, query)))
            {
                var check = new CheckBox
                {
                    Tag = game,
                    IsChecked = selected.Contains(game.Folder),
                    Content = Group(Label(game.Name, 14), Label(
                        existing.Contains(game.Folder) ? game.Folder + "（已在库中）" : game.Folder, 11, muted: true)),
                    IsEnabled = !existing.Contains(game.Folder),
                };
                AutomationProperties.SetName(check, game.Name);
                check.Checked += (_, _) =>
                {
                    selected.Add(game.Folder);
                    if (dialog is not null) dialog.IsPrimaryButtonEnabled = true;
                    count.Text = $"已选择 {selected.Count} 款";
                };
                check.Unchecked += (_, _) =>
                {
                    selected.Remove(game.Folder);
                    if (dialog is not null) dialog.IsPrimaryButtonEnabled = selected.Count > 0;
                    count.Text = $"已选择 {selected.Count} 款";
                };
                options.Children.Add(check);
            }
            count.Text = $"已选择 {selected.Count} 款";
        }
        search.TextChanged += (_, _) => Refresh();
        selectAll.Click += (_, _) =>
        {
            var query = search.Text.Trim();
            var visible = installed.Where(game => Matches(game, query) && !existing.Contains(game.Folder)).ToArray();
            var add = visible.Any(game => !selected.Contains(game.Folder));
            foreach (var game in visible)
            {
                if (add) selected.Add(game.Folder);
                else selected.Remove(game.Folder);
            }
            Refresh();
            if (dialog is not null) dialog.IsPrimaryButtonEnabled = selected.Count > 0;
        };
        var body = Group(
            Label("读取本机 Steam 已安装游戏。Steam 客户端没有公开的 Galgame 分类，请勾选要导入的作品。", 12, muted: true),
            search,
            Actions(selectAll, count),
            new ScrollViewer { Content = options, MaxHeight = 330 });
        dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "导入 Steam 游戏", Content = body,
            PrimaryButtonText = "导入", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        Refresh();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || selected.Count == 0) return;
        var picked = installed.Where(game => selected.Contains(game.Folder)).ToArray();
        scanning.IsActive = true;
        Game[] chosen;
        try
        {
            chosen = await Task.Run(() => picked.Select(install =>
            {
                var result = Library.ScanSource(new GameSource(install.Folder, true), settings.Manual);
                return result.Games.FirstOrDefault(game => string.Equals(game.Folder, install.Folder, StringComparison.OrdinalIgnoreCase))
                    ?? new Game(install.Name, "未识别", install.Folder, []);
            }).ToArray());
        }
        finally { scanning.IsActive = false; }
        var roots = picked.Select(install => GameSource.From(install.Folder, true)).ToArray();
        await AddGames(chosen, roots, new ScanResult(chosen, 0, 0), resetScope: false, match: true);
    }

    private async Task ManageSources()
    {
        settings = Settings.Load();
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 320 };
        AutomationProperties.SetName(list, "选择要移除的来源");
        foreach (var source in settings.Sources.OrderBy(s => s.Single))
        {
            var name = Path.GetFileName(source.Path);
            var row = new ListViewItem { Tag = source, Content = Group(
                Label((source.Single ? "游戏 · " : "游戏库 · ") + (name.Length > 0 ? name : source.Path), 15),
                Label(source.Path, 12, muted: true)) };
            AutomationProperties.SetName(row, source.Path);
            list.Items.Add(row);
        }
        var all = new Button { Content = "全选", FontFamily = Typeface };
        var deleteMetadata = CacheRemovalOption();
        all.Click += (_, _) => { if (list.SelectedItems.Count == list.Items.Count) list.SelectedItems.Clear(); else list.SelectAll(); };
        var dialog = new ContentDialog { XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "管理来源",
            Content = Group(Label("移除所选来源，保留游戏文件、存档和备份。", 13, muted: true), all, list, deleteMetadata),
            PrimaryButtonText = "移除", CloseButtonText = "取消", IsPrimaryButtonEnabled = false };
        list.SelectionChanged += (_, _) =>
        {
            var count = list.SelectedItems.Count;
            dialog.IsPrimaryButtonEnabled = count > 0;
            dialog.PrimaryButtonText = count == 0 ? "移除" : $"移除（{count}）";
            all.Content = count == list.Items.Count ? "取消全选" : "全选";
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var selected = list.SelectedItems.Cast<ListViewItem>().Select(x => (GameSource)x.Tag).ToArray();
        await ChangeLibraryMembership(latest => latest.RemoveSources(selected), deleteMetadata.IsChecked == true,
            scan with { Unmatched = 0, Unreadable = 0 });
    }

    private async Task<GameImport?> ConfirmGames(Game[] candidates, GameSource[] roots, int recognized, bool rescan)
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 330 };
        AutomationProperties.SetName(list, "待添加游戏");
        foreach (var game in candidates)
        {
            var detail = game.Engine == "未识别" ? "未识别引擎 · " + game.Folder : game.Engine + " · " + game.Folder;
            var row = new ListViewItem { Tag = game, Content = Group(Label(game.Title, 15), Label(detail, 12, muted: true)) };
            AutomationProperties.SetName(row, game.Title + " · " + game.Folder);
            list.Items.Add(row);
        }
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Label(candidates.Length > 0
            ? "游戏会立即加入游戏库。接下来会显示实时匹配进度，可以留在前台查看，也可以让匹配在后台继续。"
            : "添加后可以重新扫描这个游戏库。", 12, muted: true));
        var toggle = new Button { Content = "全选", FontFamily = Typeface };
        if (roots.Length > 0)
        {
            var paths = new StackPanel { Spacing = 3 };
            foreach (var root in roots) paths.Children.Add(Label(root.Path, 13, muted: true));
            body.Children.Add(new ScrollViewer { Content = paths, MaxHeight = 88 });
        }
        if (candidates.Length > 1) body.Children.Add(Actions(toggle, Label($"选择要添加的游戏（{candidates.Length}）", 13, muted: true)));
        if (candidates.Any(game => game.Engine == "未识别"))
            body.Children.Add(Label("未识别引擎的游戏会以文件夹名加入；添加后可匹配元数据并手动补充存档位置。", 12, muted: true));
        if (candidates.Length > 0) body.Children.Add(list);
        else body.Children.Add(Label(recognized > 0 ? $"已识别 {recognized} 款游戏，均已在库中" : "未找到游戏", 14));
        var dialog = new ContentDialog { XamlRoot = layout.XamlRoot,
            Title = rescan ? "发现新游戏" : roots.Length > 0 ? "添加游戏库" : "添加游戏", Content = body,
            FontFamily = Typeface,
            PrimaryButtonText = candidates.Length == 0 ? "添加游戏库" : "导入",
            SecondaryButtonText = candidates.Length == 0 ? null : "仅添加",
            CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = candidates.Length == 0 && roots.Length > 0 };
        list.SelectionChanged += (_, _) =>
        {
            var count = list.SelectedItems.Count;
            dialog.IsPrimaryButtonEnabled = count > 0;
            dialog.PrimaryButtonText = count == 0 ? "导入" : $"导入（{count}）";
            toggle.Content = count == candidates.Length ? "取消全选" : "全选";
        };
        toggle.Click += (_, _) =>
        {
            if (list.SelectedItems.Count == candidates.Length) list.SelectedItems.Clear();
            else list.SelectAll();
        };
        if (candidates.Length == 1) list.SelectedIndex = 0;
        var answer = await dialog.ShowAsync();
        if (answer is not (ContentDialogResult.Primary or ContentDialogResult.Secondary)) return null;
        var selected = list.SelectedItems.Cast<ListViewItem>().Select(item => (Game)item.Tag).ToArray();
        return new GameImport(selected, answer == ContentDialogResult.Primary);
    }
}