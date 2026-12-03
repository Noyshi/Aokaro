// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml.Controls;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private static CheckBox CacheRemovalOption() => new() { Content = "同时删除离线元数据", FontFamily = Typeface };

    private async Task RemoveGame(Game game)
    {
        var deleteCache = CacheRemovalOption();
        var dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "移出游戏库",
            Content = Group(Label(DisplayTitle(game), 16, bold: true), deleteCache),
            PrimaryButtonText = "移出", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await ChangeLibraryMembership(latest => latest.Exclude(game.Folder), deleteCache.IsChecked == true, scan);
    }

    private async Task ChangeLibraryMembership(Func<Settings, Settings> update, bool deleteCache, ScanResult prior)
    {
        if (deleteCache) activeMetadataJob?.Cancel();
        if (deleteCache) await metadataGate.WaitAsync(metadataLifetime.Token);
        try
        {
            var removed = Array.Empty<string>();
            var customCovers = new Dictionary<string, string>();
            settings = Settings.Update(latest =>
            {
                var next = update(latest);
                var retained = (next.Members ?? []).Select(item => item.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
                removed = (latest.Members ?? []).Select(item => item.Folder).Where(path => !retained.Contains(path)).ToArray();
                if (!deleteCache) return next;
                foreach (var path in removed)
                    if (latest.CustomizationFor(path)?.Cover is { } cover) customCovers[path] = cover;
                return next.DropCustomizations(removed);
            });
            try
            {
                foreach (var path in removed)
                {
                    requestedMetadata.Remove(path);
                    forcedMetadata.Remove(path);
                    if (!deleteCache) continue;
                    metadata.Remove(path);
                    ForgetDownload(path);
                    await Task.Run(() =>
                    {
                        Metadata.DeleteGame(path);
                        if (customCovers.TryGetValue(path, out var cover)) Metadata.DeleteCustomCover(path, cover);
                    });
                }
            }
            finally { ShowMembers(prior); }
        }
        finally { if (deleteCache) metadataGate.Release(); }
    }

    private async Task DeleteAllMetadata()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "删除所有元数据",
            Content = Label("将清除已下载的元数据及锁定状态。手动修改的数据会保留。", 14),
            PrimaryButtonText = "删除", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        activeMetadataJob?.Cancel();
        await metadataGate.WaitAsync(metadataLifetime.Token);
        try
        {
            try { await Task.Run(Metadata.DeleteAll); }
            finally
            {
                metadata.Clear();
                downloadResults.Clear();
                downloadOrder.Clear();
                requestedMetadata.Clear();
                forcedMetadata.Clear();
                RefreshCards();
                Render();
            }
        }
        finally { metadataGate.Release(); }
        Notify("离线元数据已清除。", InfoBarSeverity.Success);
    }

    private async Task ToggleMetadataLock(Game game)
    {
        if (downloadingFolder == game.Folder) activeMetadataJob?.Cancel();
        await metadataGate.WaitAsync(metadataLifetime.Token);
        try
        {
            var locked = Metadata.IsLocked(game);
            if (!locked && CachedDetails(game) is null) return;
            Metadata.SetLocked(game, !locked);
            UpdateGameView(game);
        }
        finally { metadataGate.Release(); }
    }

    private async Task DeleteUnmatchedMetadata()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "删除未匹配的元数据",
            Content = Label("清理没有有效作品记录的缓存。已匹配的介绍、封面和锁定资料会保留。", 14),
            PrimaryButtonText = "删除", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        activeMetadataJob?.Cancel();
        await metadataGate.WaitAsync(metadataLifetime.Token);
        try
        {
            var count = await Task.Run(Metadata.DeleteUnmatched);
            Notify(count > 0 ? $"已清理 {count} 项未匹配缓存。" : "没有需要清理的未匹配缓存。", InfoBarSeverity.Success);
        }
        finally { metadataGate.Release(); }
    }
}
