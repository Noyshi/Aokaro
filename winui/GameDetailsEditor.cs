// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private async Task EditGameDetails(Game game)
    {
        var entry = settings.EntryFor(game.Folder) ?? throw new IOException("这款游戏已移出游戏库。");
        var original = CachedDetails(game);
        var effective = GameDetails(game);
        var sourceTitle = original?.Title ?? LocalTitle(game);
        var sourceDescription = original?.Description ?? "";
        var priorEdits = settings.CustomizationFor(game.Folder);
        var title = new TextBox { Header = "名称", Text = effective?.Title ?? sourceTitle, MaxLength = 512, FontFamily = Typeface };
        var description = new TextBox
        {
            Header = "简介", Text = effective?.Description ?? "", MaxLength = 24000, FontFamily = Typeface,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 120,
        };
        AutomationProperties.SetName(title, "名称");
        AutomationProperties.SetName(description, "简介");
        var coverStatus = Label(priorEdits?.Cover is null ? "来源封面" : "自定义封面", 13, muted: true);
        var launcherStatus = Label("", 13, muted: true);
        var cover = priorEdits?.Cover;
        string? pendingCover = null;
        var launcher = entry.Launcher;
        string LauncherText() => launcher is null
            ? game.SteamAppId is null ? "下次启动时选择程序" : "从 Steam 启动"
            : Path.GetFileName(launcher);
        launcherStatus.Text = LauncherText();

        var pickCover = new Button { Content = "选择图片", FontFamily = Typeface };
        pickCover.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker(AppWindow.Id) { Title = "选择游戏封面" };
            foreach (var extension in new[] { ".jpg", ".jpeg", ".png", ".webp", ".avif" }) picker.FileTypeFilter.Add(extension);
            try
            {
                if ((await picker.PickSingleFileAsync())?.Path is not { } path) return;
                pendingCover = path;
                coverStatus.Text = Path.GetFileName(path);
            }
            catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
            { coverStatus.Text = "无法打开图片选择窗口"; }
        };
        var resetCover = new Button { Content = "使用来源封面", FontFamily = Typeface };
        resetCover.Click += (_, _) =>
        {
            pendingCover = null;
            cover = null;
            coverStatus.Text = "来源封面";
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
            Label("启动程序", 14, bold: true), launcherStatus, Actions(pickLauncher, resetLauncher));
        var dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "修改数据",
            PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
            Content = new ScrollViewer { MaxHeight = 500, Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        title.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(title.Text);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (launcher != entry.Launcher && launcher is not null && !ValidLauncher(launcher))
            throw new IOException("请选择可访问的游戏启动程序（.exe）。");

        var token = metadataLifetime.Token;
        string? imported = null;
        var saved = false;
        try
        {
            if (pendingCover is not null)
                cover = imported = await Task.Run(() => Metadata.ImportCustomCover(game, pendingCover, token), token);
            var name = title.Text.Trim();
            var edits = new GameCustomization(name == sourceTitle ? null : name,
                description.Text == sourceDescription ? null : description.Text, cover);
            settings = Settings.Update(latest => latest.CustomizeGame(game.Folder, edits, launcher));
            saved = true;
            if (priorEdits?.Cover is { } old && old != cover) Metadata.DeleteCustomCover(game.Folder, old);
            UpdateGameView(game);
            Notify("已保存游戏数据。", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (closing) { }
        finally
        {
            if (!saved && imported is not null && imported != priorEdits?.Cover)
                Metadata.DeleteCustomCover(game.Folder, imported);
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
