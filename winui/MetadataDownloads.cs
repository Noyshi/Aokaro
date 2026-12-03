// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private const int DownloadPageSize = 12;
    private readonly HashSet<string> requestedMetadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> forcedMetadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Title, string Status)> downloadResults = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> downloadOrder = new();
    private readonly NavigationViewItem downloadNav = new() { Tag = "downloads" };
    private readonly ProgressBar downloadBar = new()
    {
        Width = 124, Height = 4, Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock downloadLabel = Label("元数据下载", 13);
    private string? downloadingFolder;
    private string? downloadingTitle;
    private MetadataProgress? downloadState;
    private CancellationTokenSource? activeMetadataJob;
    private Border? currentDownload;
    private TextBlock? currentDownloadTitle;
    private TextBlock? currentDownloadStatus;
    private ProgressBar? currentDownloadBar;
    private StackPanel? downloadRows;
    private Button? moreDownloads;
    private TextBlock? noDownloads;
    private int shownDownloads = DownloadPageSize;

    private NavigationViewItem DownloadsItem()
    {
        var expanded = Group(downloadLabel, downloadBar);
        expanded.Spacing = 1;
        downloadNav.Icon = SystemIcon("\uE896");
        AutomationProperties.SetName(downloadNav, "元数据下载");
        void UpdateContent() => downloadNav.Content = navigation.IsPaneOpen ? expanded : "元数据下载";
        UpdateContent();
        navigation.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) => UpdateContent());
        return downloadNav;
    }

    private CancellationTokenSource StartMetadataJob()
    {
        var job = CancellationTokenSource.CreateLinkedTokenSource(metadataLifetime.Token);
        job.CancelAfter(TimeSpan.FromSeconds(65));
        activeMetadataJob = job;
        return job;
    }

    private IProgress<MetadataProgress> BeginDownload(Game game)
    {
        downloadingFolder = game.Folder;
        downloadingTitle = DisplayTitle(game);
        UpdateDownload(new("正在匹配元数据", 0, 0));
        var job = activeMetadataJob;
        var last = Environment.TickCount64;
        return new Progress<MetadataProgress>(state =>
        {
            if (closing || !ReferenceEquals(activeMetadataJob, job) || downloadingFolder != game.Folder) return;
            var now = Environment.TickCount64;
            if (downloadState?.Stage == state.Stage && downloadState.Completed == state.Completed && now - last < 120) return;
            last = now;
            UpdateDownload(state);
        });
    }

    private static void SetDownloadProgress(ProgressBar bar, MetadataProgress state)
    {
        bar.IsIndeterminate = state.Total == 0;
        bar.Maximum = Math.Max(1, state.Total);
        var fraction = state is { Size: > 0 } ? Math.Clamp((double)state.Bytes / state.Size.Value, 0, 1) : 0;
        bar.Value = Math.Clamp(state.Completed + fraction, 0, bar.Maximum);
    }

    private void UpdateDownload(MetadataProgress state)
    {
        downloadState = state;
        var status = state.Stage + (state.Total > 0 ? $"（{state.Completed}/{state.Total}）" : "");
        downloadLabel.Text = "下载元数据中";
        AutomationProperties.SetHelpText(downloadNav, downloadingTitle + " · " + status);
        downloadBar.Visibility = Visibility.Visible;
        SetDownloadProgress(downloadBar, state);
        if (currentPage != Page.Downloads || currentDownload is null) return;
        currentDownload.Visibility = Visibility.Visible;
        if (noDownloads is not null) noDownloads.Visibility = Visibility.Collapsed;
        currentDownloadTitle!.Text = downloadingTitle;
        currentDownloadStatus!.Text = status;
        SetDownloadProgress(currentDownloadBar!, state);
    }

    private void EndDownload(Game game, string status)
    {
        activeMetadataJob = null;
        downloadingFolder = downloadingTitle = null;
        downloadState = null;
        ForgetDownload(game.Folder);
        downloadOrder.AddFirst(game.Folder);
        downloadResults[game.Folder] = (DisplayTitle(game), status);
        downloadLabel.Text = "元数据下载";
        AutomationProperties.SetHelpText(downloadNav, "");
        downloadBar.Visibility = Visibility.Collapsed;
        if (currentPage == Page.Downloads)
        {
            if (currentDownload is not null) currentDownload.Visibility = Visibility.Collapsed;
            RefreshDownloadRows();
        }
    }

    private void ForgetDownload(string folder)
    {
        downloadResults.Remove(folder);
        downloadOrder.Remove(folder);
        var card = downloadRows?.Children.OfType<Border>().FirstOrDefault(item => Equals(item.Tag, folder));
        if (card is not null) downloadRows!.Children.Remove(card);
    }

    private void RefreshDownloadRows()
    {
        if (downloadRows is null || moreDownloads is null) return;
        // Reuse cards for existing rows. A completion adds at most one visible card.
        var wanted = downloadOrder.Take(shownDownloads).ToArray();
        for (int index = downloadRows.Children.Count - 1; index >= 0; index--)
            if (downloadRows.Children[index] is Border { Tag: string folder } && !wanted.Contains(folder))
                downloadRows.Children.RemoveAt(index);
        for (int index = 0; index < wanted.Length; index++)
        {
            var folder = wanted[index];
            var (title, status) = downloadResults[folder];
            if (index < downloadRows.Children.Count && downloadRows.Children[index] is Border existing && Equals(existing.Tag, folder))
                continue;
            var stale = downloadRows.Children.OfType<Border>().FirstOrDefault(card => Equals(card.Tag, folder));
            if (stale is not null) downloadRows.Children.Remove(stale);
            var card = Card(Group(Label(title, 15, bold: true), Label(status, 13, muted: true)));
            card.Tag = folder;
            downloadRows.Children.Insert(index, card);
        }
        moreDownloads.Visibility = downloadOrder.Count > shownDownloads ? Visibility.Visible : Visibility.Collapsed;
        if (noDownloads is not null)
            noDownloads.Visibility = downloadOrder.Count == 0 && downloadState is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderDownloads()
    {
        Task QueueDownloads(bool all)
        {
            var sources = Metadata.EnabledProviders(settings);
            if (sources.Length == 0)
            {
                Notify("请先在设置中开启元数据来源。", InfoBarSeverity.Informational);
                return Task.CompletedTask;
            }
            foreach (var game in scan.Games.Where(item => item.Folder != downloadingFolder &&
                !Metadata.IsLocked(item) && (all || CachedDetails(item) is null)))
            {
                if (all) forcedMetadata.Add(game.Folder);
                else requestedMetadata.Add(game.Folder);
            }
            _ = FetchNewMetadata();
            return Task.CompletedTask;
        }
        detail.Children.Add(Actions(Action("重试未匹配的元数据", () => QueueDownloads(false)),
            Action("重新下载全部元数据", () => QueueDownloads(true))));
        noDownloads = Label("暂无下载任务", 14, muted: true);
        detail.Children.Add(noDownloads);
        currentDownloadTitle = Label("", 16, bold: true);
        currentDownloadStatus = Label("", 13, muted: true);
        currentDownloadBar = new ProgressBar { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        var cancel = new Button { Content = "取消当前任务", FontFamily = Typeface };
        cancel.Click += (_, _) => activeMetadataJob?.Cancel();
        currentDownload = Card(Group(currentDownloadTitle, currentDownloadStatus, currentDownloadBar, cancel));
        currentDownload.Visibility = Visibility.Collapsed;
        detail.Children.Add(currentDownload);
        if (downloadState is { } state) UpdateDownload(state);
        downloadRows = new StackPanel { Spacing = 8 };
        detail.Children.Add(downloadRows);
        moreDownloads = Action("显示更多", () =>
        {
            shownDownloads += DownloadPageSize;
            RefreshDownloadRows();
            return Task.CompletedTask;
        });
        detail.Children.Add(moreDownloads);
        RefreshDownloadRows();
    }
}
