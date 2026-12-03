// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Aokaro;

internal sealed partial class MainWindow
{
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
        if (discover) await ReviewCandidates([], result);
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

    private async Task ReviewCandidates(GameSource[] requested, ScanResult found)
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
        var confirmation = await ConfirmGames(candidates, roots, found.Games.Count);
        if (confirmation is null) return;
        var chosen = confirmation;
        var existingFolders = (settings.Members ?? []).Select(item => item.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        settings = Settings.Update(latest =>
        {
            foreach (var source in roots.Concat(singles.Where(s => chosen.Any(g => s.Covers(g.Folder)))))
                latest = latest.AddSource(source, []);
            return latest.Include(chosen);
        });
        if (requested.Length > 0) selectedScope = null;
        search.Text = "";
        filter.SelectedIndex = 0;
        var combined = found.Games.Concat(scan.Games).DistinctBy(x => x.Folder, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var game in chosen.Where(game => settings.AutoMetadata && !existingFolders.Contains(game.Folder)))
        {
            if (Metadata.IsLocked(game) || CachedDetails(game) is not null) continue;
            requestedMetadata.Add(game.Folder);
        }
        ShowMembers(found with { Games = combined });
        ScrollTo(0);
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

    private async Task<Game[]?> ConfirmGames(Game[] candidates, GameSource[] roots, int recognized)
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 330 };
        AutomationProperties.SetName(list, "待添加游戏");
        foreach (var game in candidates)
        {
            var row = new ListViewItem { Tag = game, Content = Group(Label(game.Title, 15), Label(game.Folder, 12, muted: true)) };
            AutomationProperties.SetName(row, game.Title + " · " + game.Folder);
            list.Items.Add(row);
        }
        var body = new StackPanel { Spacing = 6 };
        var toggle = new Button { Content = "全选", FontFamily = Typeface };
        if (roots.Length > 0)
        {
            var paths = new StackPanel { Spacing = 3 };
            foreach (var root in roots) paths.Children.Add(Label(root.Path, 13, muted: true));
            body.Children.Add(new ScrollViewer { Content = paths, MaxHeight = 88 });
        }
        if (candidates.Length > 1) body.Children.Add(Actions(toggle, Label($"选择要添加的游戏（{candidates.Length}）", 13, muted: true)));
        if (candidates.Length > 0) body.Children.Add(list);
        else body.Children.Add(Label(recognized > 0 ? $"已识别 {recognized} 款游戏，均已在库中" : "未找到游戏", 14));
        var dialog = new ContentDialog { XamlRoot = layout.XamlRoot, Title = roots.Length > 0 ? "添加游戏库" : "添加游戏", Content = body,
            FontFamily = Typeface, PrimaryButtonText = candidates.Length == 0 ? "添加游戏库" : "添加", CloseButtonText = "取消",
            IsPrimaryButtonEnabled = candidates.Length == 0 && roots.Length > 0 };
        list.SelectionChanged += (_, _) =>
        {
            var count = list.SelectedItems.Count;
            dialog.IsPrimaryButtonEnabled = count > 0;
            dialog.PrimaryButtonText = count == 0 ? "添加" : $"添加（{count}）";
            toggle.Content = count == candidates.Length ? "取消全选" : "全选";
        };
        toggle.Click += (_, _) =>
        {
            if (list.SelectedItems.Count == candidates.Length) list.SelectedItems.Clear();
            else list.SelectAll();
        };
        if (candidates.Length == 1) list.SelectedIndex = 0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return list.SelectedItems.Cast<ListViewItem>().Select(item => (Game)item.Tag).ToArray();
    }
}
