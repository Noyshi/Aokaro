// Copyright (c) 2026 Noyshi

using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private readonly Dictionary<string, Stopwatch> playSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> pendingSteamLaunches = new(StringComparer.OrdinalIgnoreCase);
    private bool CarouselPaused => playSessions.Count > 0 || pendingSteamLaunches.Count > 0;
    private bool closing;

    private string PlaySummary(Game game)
    {
        var record = settings.PlayRecordFor(game.Folder);
        var active = playSessions.GetValueOrDefault(game.Folder);
        if (active is null && record is { Launches: 0, Seconds: 0, LastPlayed: null })
            return "暂未开始游玩";
        var seconds = record.Seconds + (long)(active?.Elapsed.TotalSeconds ?? 0);
        return $"{(active is null ? "游玩" : "正在游玩")} {Duration(seconds)}  ·  启动 {record.Launches} 次" +
            (record.LastPlayed is { } last ? $"  ·  最近 {last.ToLocalTime():yyyy-MM-dd HH:mm}" : "");
    }

    private static string Duration(long seconds) => seconds >= 3600 ? $"{seconds / 3600} 小时 {seconds / 60 % 60} 分钟"
        : seconds >= 60 ? $"{seconds / 60} 分钟" : $"{seconds} 秒";

    private void RenderStatistics()
    {
        var played = scan.Games.Select(game => (Game: game, Record: settings.PlayRecordFor(game.Folder)))
            .Where(item => item.Record.Launches > 0).OrderByDescending(item => item.Record.LastPlayed).ToArray();
        var total = played.Sum(item => item.Record.Seconds +
            (long)(playSessions.GetValueOrDefault(item.Game.Folder)?.Elapsed.TotalSeconds ?? 0));
        detail.Children.Add(Card(Group(Label("游戏库概览", 22, bold: true),
            Label($"总时长 {Duration(total)}  ·  玩过 {played.Length} 款  ·  启动 {played.Sum(item => item.Record.Launches)} 次", 15))));
        var list = Group(Label("最近游玩", 19, bold: true));
        if (played.Length == 0) list.Children.Add(Label("从 Aokaro 启动游戏后，这里会显示游玩记录。", 14, muted: true));
        foreach (var entry in played)
            list.Children.Add(Group(Label(DisplayTitle(entry.Game), 16, bold: true), Label(PlaySummary(entry.Game), 13, muted: true)));
        detail.Children.Add(Card(list));
    }

    private async Task TrackPlay(Game game, Process process)
    {
        using (process) await TrackPlayUntil(game, token => process.WaitForExitAsync(token));
    }

    private async Task TrackPlayUntil(Game game, Func<CancellationToken, Task> waitForExit)
    {
        var clock = Stopwatch.StartNew();
        playSessions[game.Folder] = clock;
        homePlaybackChanged?.Invoke();
        try { await waitForExit(metadataLifetime.Token); }
        catch (OperationCanceledException) when (metadataLifetime.IsCancellationRequested) { }
        catch (InvalidOperationException) { }
        finally
        {
            if (playSessions.Remove(game.Folder))
            {
                if (!closing) homePlaybackChanged?.Invoke();
                try { SavePlayedTime(game.Folder, (long)clock.Elapsed.TotalSeconds); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (!closing) Notify("无法保存游玩时间。", InfoBarSeverity.Warning);
                }
                if (!closing)
                {
                    if (currentPage == Page.Statistics) Render();
                    else UpdateGameView(game);
                }
            }
        }
    }

    private async Task TrackSteamLaunch(Game game)
    {
        pendingSteamLaunches.Add(game.Folder);
        homePlaybackChanged?.Invoke();
        var token = metadataLifetime.Token;
        try
        {
            var names = await Task.Run(() => SteamExecutableNames(game.Folder), token);
            var timer = Stopwatch.StartNew();
            while (!await Task.Run(() => SteamGameRunning(game.Folder, names), token))
            {
                if (timer.Elapsed >= TimeSpan.FromSeconds(90))
                {
                    Notify("已请求 Steam 启动，未检测到游戏进程。", InfoBarSeverity.Informational);
                    return;
                }
                await Task.Delay(750, token);
            }
            pendingSteamLaunches.Remove(game.Folder);
            try
            {
                settings = Settings.Update(latest => latest.UpdatePlayRecord(game.Folder,
                    record => record with { Launches = record.Launches + 1, LastPlayed = DateTimeOffset.UtcNow }));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Notify("无法保存 Steam 游戏的启动记录。", InfoBarSeverity.Warning);
            }
            var tracking = TrackPlayUntil(game, async cancellation =>
            {
                int missing = 0;
                while (missing < 2)
                {
                    await Task.Delay(750, cancellation).ConfigureAwait(false);
                    missing = await Task.Run(() => SteamGameRunning(game.Folder, names), cancellation).ConfigureAwait(false)
                        ? 0 : missing + 1;
                }
            });
            UpdateGameView(game);
            await tracking;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (pendingSteamLaunches.Remove(game.Folder) && !closing) homePlaybackChanged?.Invoke();
        }
    }

    private static HashSet<string> SteamExecutableNames(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions
            {
                RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            }).Take(512).Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private static bool SteamGameRunning(string folder, HashSet<string> executableNames)
    {
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (executableNames.Count > 0 && !executableNames.Contains(process.ProcessName)) continue;
                    if (process.MainModule?.FileName is { } path && GameSource.Within(path, folder)) return true;
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
            return false;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private void SavePlayedTime(string folder, long seconds) =>
        settings = Settings.Update(latest => latest.UpdatePlayRecord(folder, record =>
            record with { Seconds = record.Seconds + seconds }));

    private void EndPlayTracking()
    {
        closing = true;
        foreach (var session in playSessions)
        {
            try { SavePlayedTime(session.Key, (long)session.Value.Elapsed.TotalSeconds); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        playSessions.Clear();
        metadataLifetime.Cancel();
    }
}
