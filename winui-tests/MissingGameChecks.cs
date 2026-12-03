// Copyright (c) 2026 Noyshi

using Aokaro;

internal static class MissingGameChecks
{
    internal static void Run(string scratch, Settings defaults)
    {
        var root = Directory.CreateDirectory(Path.Combine(scratch, "刷新测试")).FullName;
        var drive = Path.Combine(scratch, "离线游戏库");
        var parent = Directory.CreateDirectory(Path.Combine(scratch, "独立来源")).FullName;
        Game Entry(string path) => new(Path.GetFileName(path), "KAG", path, []);
        var deleted = Entry(Path.Combine(root, "已删除的子目录", "游戏"));
        var present = Entry(Directory.CreateDirectory(Path.Combine(root, "保留游戏")).FullName);
        var single = Entry(Path.Combine(parent, "已删除的独立游戏"));
        var offline = Entry(Path.Combine(drive, "暂时不可访问"));
        var independent = GameSource.From(single.Folder, true);
        defaults.AddSource(GameSource.From(root, false), [deleted, present]).AddSource(independent, [single])
            .AddSource(GameSource.From(drive, false), [offline]).Save();

        var (settings, scan) = Library.RefreshSaved(true, root);
        if (scan.RemovedInstallations != 1 || scan.Unreadable != 0 || settings.Members!.Length != 3 ||
            settings.Members.Any(x => x.Folder == deleted.Folder))
            throw new InvalidOperationException("Scoped refresh must prune only the missing installation in the available root.");
        var unlisted = Entry(Path.Combine(scratch, "未挂载的Steam库", "steamapps", "common", "另一款游戏"));
        (settings with { Members = [.. settings.Members, new LibraryEntry(unlisted.Folder, unlisted.Title, unlisted.Engine)] }).Save();
        (settings, scan) = Library.RefreshSaved(true);
        if (scan.RemovedInstallations != 1 || scan.Unreadable == 0 || settings.Sources.Any(s => s.Single) ||
            !Settings.Load().Members!.Select(x => x.Folder).ToHashSet().SetEquals([present.Folder, offline.Folder, unlisted.Folder]))
            throw new InvalidOperationException("Refresh must drop missing standalone sources and retain offline or unrecognized games.");
        Directory.CreateDirectory(deleted.Folder);
        File.WriteAllText(Path.Combine(deleted.Folder, "krkr.exe"), "fixture");
        (settings, scan) = Library.RefreshSaved(true, root);
        if (scan.RemovedInstallations != 0 || !settings.Candidates(scan).Any(g => g.Folder == deleted.Folder) ||
            settings.Members!.Any(g => g.Folder == deleted.Folder))
            throw new InvalidOperationException("A reinstalled game must go through the normal add confirmation.");
        Console.WriteLine("Deleted nested and standalone games, scoped refresh, offline source, retained folders and reinstall passed.");
    }
}
