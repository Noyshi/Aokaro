// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private sealed class CharacterDraft
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string? Image { get; set; }
        public string? PendingImage { get; set; }
    }

    private async Task EditGameDetails(Game game)
    {
        var entry = settings.EntryFor(game.Folder) ?? throw new IOException("这款游戏已移出游戏库。");
        var original = CachedDetails(game);
        var effective = GameDetails(game);
        var sourceCharacters = original?.Characters ?? [];
        var sourceTitle = original?.Title ?? LocalTitle(game);
        var sourceDescription = original?.Description ?? "";
        var priorEdits = settings.CustomizationFor(game.Folder);
        var drafts = (priorEdits?.Characters ?? sourceCharacters)
            .Select(character => new CharacterDraft
            {
                Name = character.Name,
                Description = character.Description,
                Image = character.Image,
            }).ToList();
        var title = new TextBox { Header = "名称", Text = effective?.Title ?? sourceTitle, MaxLength = 512, FontFamily = Typeface };
        var description = new TextBox
        {
            Header = "简介", Text = effective?.Description ?? "", MaxLength = 24000, FontFamily = Typeface,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 120,
        };
        AutomationProperties.SetName(title, "名称");
        AutomationProperties.SetName(description, "简介");
        var cover = priorEdits?.Cover;
        string? pendingCover = null;
        var coverStatus = Label(cover is null ? "来源封面" : "自定义封面", 13, muted: true);
        var banner = priorEdits?.Banner;
        string? pendingBanner = null;
        var bannerStatus = Label(banner is null ? "使用来源背景或封面" : "自定义背景", 13, muted: true);
        var launcherStatus = Label("", 13, muted: true);
        var characterPanel = new StackPanel { Spacing = 10 };
        var characterStatus = Label("", 12, muted: true);
        var launcher = entry.Launcher;
        string LauncherText() => launcher is null
            ? game.SteamAppId is null ? "下次启动时选择程序" : "从 Steam 启动"
            : Path.GetFileName(launcher);
        launcherStatus.Text = LauncherText();

        void RefreshCharacters()
        {
            characterPanel.Children.Clear();
            if (drafts.Count == 0)
            {
                characterPanel.Children.Add(Label("尚未添加角色。", 13, muted: true));
                return;
            }
            foreach (var draft in drafts) characterPanel.Children.Add(CharacterRow(draft));
        }

        Border CharacterRow(CharacterDraft draft)
        {
            var imageStatus = Label(CharacterImageLabel(draft), 12, muted: true);
            var name = new TextBox { Header = "角色名称", Text = draft.Name, MaxLength = 120, FontFamily = Typeface };
            var details = new TextBox
            {
                Header = "角色简介", Text = draft.Description, MaxLength = 4000, FontFamily = Typeface,
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 76,
            };
            name.TextChanged += (_, _) => draft.Name = name.Text;
            details.TextChanged += (_, _) => draft.Description = details.Text;
            var pick = new Button { Content = "选择图片", FontFamily = Typeface };
            pick.Click += async (_, _) =>
            {
                if (await PickCustomImage("选择角色图片", imageStatus) is not { } path) return;
                draft.PendingImage = path;
                imageStatus.Text = Path.GetFileName(path);
            };
            var clear = new Button { Content = "清除图片", FontFamily = Typeface };
            clear.Click += (_, _) =>
            {
                draft.PendingImage = null;
                draft.Image = null;
                imageStatus.Text = "无图片";
            };
            var remove = new Button { Content = "删除角色", FontFamily = Typeface };
            remove.Click += (_, _) =>
            {
                drafts.Remove(draft);
                RefreshCharacters();
            };
            return Card(Group(name, details, imageStatus, Actions(pick, clear, remove)));
        }

        RefreshCharacters();

        var pickCover = new Button { Content = "选择图片", FontFamily = Typeface };
        pickCover.Click += async (_, _) =>
        {
            if (await PickCustomImage("选择游戏封面", coverStatus) is not { } path) return;
            pendingCover = path;
            coverStatus.Text = Path.GetFileName(path);
        };
        var resetCover = new Button { Content = "使用来源封面", FontFamily = Typeface };
        resetCover.Click += (_, _) =>
        {
            pendingCover = null;
            cover = null;
            coverStatus.Text = "来源封面";
        };
        var pickBanner = new Button { Content = "选择图片", FontFamily = Typeface };
        pickBanner.Click += async (_, _) =>
        {
            if (await PickCustomImage("选择横版背景", bannerStatus) is not { } path) return;
            pendingBanner = path;
            bannerStatus.Text = Path.GetFileName(path);
        };
        var resetBanner = new Button { Content = "使用来源背景", FontFamily = Typeface };
        resetBanner.Click += (_, _) =>
        {
            pendingBanner = null;
            banner = null;
            bannerStatus.Text = "使用来源背景或封面";
        };
        var addCharacter = new Button { Content = "添加角色", FontFamily = Typeface };
        addCharacter.Click += (_, _) =>
        {
            if (drafts.Count >= 12)
            {
                characterStatus.Text = "最多添加 12 个角色。";
                return;
            }
            drafts.Add(new CharacterDraft());
            RefreshCharacters();
        };
        var resetCharacters = new Button { Content = "使用来源角色", FontFamily = Typeface };
        resetCharacters.Click += (_, _) =>
        {
            drafts = sourceCharacters.Select(character => new CharacterDraft
            {
                Name = character.Name,
                Description = character.Description,
                Image = character.Image,
            }).ToList();
            characterStatus.Text = sourceCharacters.Length == 0 ? "来源没有角色资料。" : "";
            RefreshCharacters();
        };
        var clearCharacters = new Button { Content = "清空角色", FontFamily = Typeface };
        clearCharacters.Click += (_, _) =>
        {
            drafts.Clear();
            characterStatus.Text = "";
            RefreshCharacters();
        };
        var pickLauncher = new Button { Content = "选择程序", FontFamily = Typeface };
        pickLauncher.Click += async (_, _) =>
        {
            try
            {
                if (await PickLauncher(game, "选择") is not { } path) return;
                launcher = path;
                launcherStatus.Text = LauncherText();
            }
            catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
            { launcherStatus.Text = "无法打开启动程序选择窗口"; }
        };
        var resetLauncher = new Button { Content = "恢复默认启动方式", FontFamily = Typeface };
        resetLauncher.Click += (_, _) =>
        {
            launcher = null;
            launcherStatus.Text = LauncherText();
        };
        var resetText = new Button { Content = "使用来源名称和简介", FontFamily = Typeface };
        resetText.Click += (_, _) =>
        {
            title.Text = sourceTitle;
            description.Text = sourceDescription;
        };
        var fields = Group(title, description, resetText,
            Label("封面", 14, bold: true), coverStatus, Actions(pickCover, resetCover),
            Label("横版背景", 14, bold: true), bannerStatus, Actions(pickBanner, resetBanner),
            Label("主要角色", 14, bold: true), characterPanel, Actions(addCharacter, resetCharacters, clearCharacters),
            characterStatus,
            Label("启动程序", 14, bold: true), launcherStatus, Actions(pickLauncher, resetLauncher));
        var dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "自定义资料",
            PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
            Content = new ScrollViewer { MaxHeight = 540, Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        title.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(title.Text);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (launcher != entry.Launcher && launcher is not null && !ValidLauncher(launcher))
            throw new IOException("请选择可访问的游戏启动程序（.exe）。");

        var token = metadataLifetime.Token;
        var imported = new List<string>();
        var saved = false;
        var priorKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (priorEdits?.Cover is { } oldCover) priorKeys.Add(oldCover);
        if (priorEdits?.Banner is { } oldBanner) priorKeys.Add(oldBanner);
        foreach (var character in priorEdits?.Characters ?? [])
            if (character.Image is { } image) priorKeys.Add(image);
        try
        {
            if (pendingCover is not null)
            {
                cover = await Task.Run(() => Metadata.ImportCustomCover(game, pendingCover, token), token);
                imported.Add(cover);
            }
            if (pendingBanner is not null)
            {
                banner = await Task.Run(() => Metadata.ImportCustomArtwork(game, pendingBanner, "背景", 1920, token), token);
                imported.Add(banner);
            }
            foreach (var draft in drafts)
            {
                if (draft.PendingImage is not { } pending) continue;
                draft.Image = await Task.Run(() => Metadata.ImportCustomArtwork(game, pending, "角色", 800, token), token);
                imported.Add(draft.Image);
            }
            var characters = drafts.Where(draft => !string.IsNullOrWhiteSpace(draft.Name))
                .Select(draft => new CharacterMetadata(draft.Name.Trim(), draft.Description.Trim(), draft.Image)).ToArray();
            var charactersOverride = SameCharacters(characters, sourceCharacters) ? null : characters;
            var name = title.Text.Trim();
            var edits = new GameCustomization(name == sourceTitle ? null : name,
                description.Text == sourceDescription ? null : description.Text, cover, banner, charactersOverride);
            settings = Settings.Update(latest => latest.CustomizeGame(game.Folder, edits, launcher));
            saved = true;
            Metadata.DeleteUnusedCustomArtwork(game, new[] { cover, banner }.Concat(characters.Select(character => character.Image)));
            UpdateGameView(game);
            Notify("已保存自定义资料。", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (closing) { }
        finally
        {
            if (!saved)
                foreach (var key in imported.Where(key => !priorKeys.Contains(key)))
                    Metadata.DeleteCustomArtwork(game.Folder, key);
        }
    }

    private static bool SameCharacters(IReadOnlyList<CharacterMetadata> left, IReadOnlyList<CharacterMetadata> right)
    {
        if (left.Count != right.Count) return false;
        for (int index = 0; index < left.Count; index++)
        {
            if (left[index].Name != right[index].Name ||
                left[index].Description != right[index].Description ||
                !string.Equals(left[index].Image, right[index].Image, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static string CharacterImageLabel(CharacterDraft draft) => draft.PendingImage is { } pending
        ? Path.GetFileName(pending) : draft.Image is null ? "无图片" : "已选择图片";

    private async Task<string?> PickCustomImage(string title, TextBlock status)
    {
        var picker = new FileOpenPicker(AppWindow.Id) { Title = title };
        foreach (var extension in new[] { ".jpg", ".jpeg", ".png", ".webp", ".avif" }) picker.FileTypeFilter.Add(extension);
        try { return (await picker.PickSingleFileAsync())?.Path; }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            status.Text = "无法打开图片选择窗口";
            return null;
        }
    }

    private async Task<string?> PickLauncher(Game game, string confirm)
    {
        var picker = new FileOpenPicker(AppWindow.Id) { Title = "选择游戏启动程序", CommitButtonText = confirm };
        if (Directory.Exists(game.Folder)) picker.SuggestedFolder = game.Folder;
        picker.FileTypeFilter.Add(".exe");
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private static bool ValidLauncher(string? path) => path is not null && Path.IsPathFullyQualified(path) &&
        Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);
}
