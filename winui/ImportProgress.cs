// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private enum ImportMatchChoice { Foreground, Background, Manual }
    private readonly HashSet<string> unmatchedMetadata = new(StringComparer.OrdinalIgnoreCase);

    private async Task<ImportMatchChoice> ShowImportProgress(Game[] chosen)
    {
        foreach (var game in chosen) unmatchedMetadata.Remove(game.Folder);
        var summary = Label("正在准备匹配元数据…", 13, muted: true);
        var bar = new ProgressBar
        {
            Height = 8, Margin = new Thickness(0, 2, 0, 2), IsIndeterminate = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0, 120, 212)),
        };
        var rows = new StackPanel { Spacing = 6 };
        var statuses = new Dictionary<string, TextBlock>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in chosen)
        {
            var status = Label(CachedDetails(game) is null ? "等待匹配" : "已匹配（本地缓存）", 12, muted: true);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = Label(DisplayTitle(game), 14, bold: true);
            title.MaxLines = 1;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Children.Add(title);
            Grid.SetColumn(status, 1);
            row.Children.Add(status);
            rows.Children.Add(row);
            statuses[game.Folder] = status;
        }
        var body = new StackPanel { Spacing = 9 };
        body.Children.Add(summary);
        body.Children.Add(bar);
        body.Children.Add(rows);
        var dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "正在匹配元数据",
            Content = body, PrimaryButtonText = "后台匹配", SecondaryButtonText = "手动添加元数据",
            DefaultButton = ContentDialogButton.Primary,
        };
        var choice = ImportMatchChoice.Foreground;
        var open = true;
        var autoClosed = false;
        dialog.PrimaryButtonClick += (_, _) => { choice = ImportMatchChoice.Background; open = false; };
        dialog.SecondaryButtonClick += (_, _) => { choice = ImportMatchChoice.Manual; open = false; };
        var started = Environment.TickCount64;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        timer.Tick += (_, _) =>
        {
            if (!open) return;
            UpdateImportProgress(chosen, summary, bar, statuses);
            if (Environment.TickCount64 - started < 1400 || !chosen.All(ImportSettled)) return;
            MarkImportUnmatched(chosen);
            autoClosed = true;
            open = false;
            dialog.Hide();
        };
        timer.Start();
        try { await dialog.ShowAsync(); }
        finally { open = false; timer.Stop(); }
        if (autoClosed) return ImportMatchChoice.Foreground;
        if (choice == ImportMatchChoice.Foreground) MarkImportUnmatched(chosen);
        return choice;
    }

    private bool ImportSettled(Game game)
    {
        if (Metadata.EnabledProviders(settings).Length == 0) return true;
        if (CachedDetails(game) is not null || downloadResults.ContainsKey(game.Folder)) return true;
        return !fetchingMetadata && !requestedMetadata.Contains(game.Folder) && !forcedMetadata.Contains(game.Folder);
    }

    private void UpdateImportProgress(Game[] chosen, TextBlock summary, ProgressBar bar,
        Dictionary<string, TextBlock> statuses)
    {
        var current = downloadingFolder is { Length: > 0 } folder
            ? chosen.FirstOrDefault(game => string.Equals(game.Folder, folder, StringComparison.OrdinalIgnoreCase)) : null;
        if (current is not null && downloadState is { } state)
        {
            summary.Text = "正在匹配 " + DisplayTitle(current) + " · " + state.Stage +
                (state.Total > 0 ? "（" + state.Completed + "/" + state.Total + "）" : "");
            SetDownloadProgress(bar, state);
        }
        else
        {
            var done = chosen.Count(ImportSettled);
            summary.Text = "正在匹配元数据 · " + done + "/" + chosen.Length + " 已完成";
            bar.IsIndeterminate = true;
            bar.Maximum = Math.Max(1, chosen.Length);
            bar.Value = done;
        }
        foreach (var game in chosen)
        {
            if (statuses.TryGetValue(game.Folder, out var status))
                status.Text = ImportStatusText(game);
        }
    }

    private string ImportStatusText(Game game)
    {
        if (downloadResults.TryGetValue(game.Folder, out var result))
            return result.Status switch
            {
                "已保存" => "已匹配",
                "未匹配" => "没有匹配到元数据",
                "获取或保存元数据失败" => "匹配失败",
                "已取消或超时" => "匹配已取消",
                _ => result.Status,
            };
        if (CachedDetails(game) is not null) return "已匹配（本地缓存）";
        if (string.Equals(downloadingFolder, game.Folder, StringComparison.OrdinalIgnoreCase) && downloadState is { } state)
            return "匹配中 · " + state.Stage;
        if (!fetchingMetadata && !requestedMetadata.Contains(game.Folder) && !forcedMetadata.Contains(game.Folder))
            return "没有匹配到元数据";
        return "等待匹配";
    }

    private void MarkImportUnmatched(Game[] chosen)
    {
        foreach (var game in chosen.Where(game => CachedDetails(game) is null))
            unmatchedMetadata.Add(game.Folder);
        foreach (var game in chosen) UpdateLibraryTile(game);
    }

    private async Task OpenManualImport(Game[] chosen)
    {
        activeMetadataJob?.Cancel();
        foreach (var game in chosen)
        {
            requestedMetadata.Remove(game.Folder);
            forcedMetadata.Remove(game.Folder);
        }
        var first = chosen.FirstOrDefault();
        if (first is null) return;
        OpenGameDetails(first);
        Notify("已切换为手动匹配，可在详情页选择来源或填写作品链接。", InfoBarSeverity.Informational);
        await MatchGame(first, new Button { Content = "匹配元数据", FontFamily = Typeface });
    }

    private async Task ShowImportResultInBackground(Game[] chosen)
    {
        try { await ShowImportResult(chosen); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!closing) Notify(error.Message, InfoBarSeverity.Error);
        }
    }
}
