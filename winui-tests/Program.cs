// Copyright (c) 2026 Noyshi

using Aokaro;
using System.IO.Compression;

static void Require(bool success, string message)
{
    if (!success) throw new InvalidOperationException(message);
}

var temp = Path.GetFullPath(Path.GetTempPath());
var scratch = Path.GetFullPath(Path.Combine(temp, "Aokaro-check-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(scratch);
try
{
    var profile = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
    var data = Path.Combine(scratch, "应用数据");
    Environment.SetEnvironmentVariable("AOKARO_DATA", data);
    var legacyData = Path.Combine(scratch, "旧版数据");
    Environment.SetEnvironmentVariable("GALASAVE_DATA", legacyData);
    var defaults = Settings.Load();
    if (args is ["--metadata-kun-live"])
    {
        // Removed: the Kun/Inari providers are no longer part of Aokaro.
        return;
    }
    if (args is ["--metadata-touchgal-artwork-live"])
    {
        await MetadataChecks.RunTouchGalArtworkLive(scratch);
        return;
    }
    if (args is ["--metadata-live" or "--metadata-steam-live"])
    {
        await MetadataChecks.RunLive(scratch, steamOnly: args[0] == "--metadata-steam-live");
        return;
    }
    Directory.CreateDirectory(legacyData);
    var imported = defaults with { BackupDirectory = Path.Combine(legacyData, "Backups") };
    File.WriteAllText(Path.Combine(legacyData, "settings.json"), System.Text.Json.JsonSerializer.Serialize(imported));
    Require(Settings.Load().BackupDirectory == defaults.BackupDirectory &&
        File.Exists(Path.Combine(data, "settings.json")), "A missing legacy default must use the current backup directory.");
    Directory.CreateDirectory(imported.BackupDirectory);
    Require(Settings.Load().BackupDirectory == imported.BackupDirectory &&
        File.Exists(Path.Combine(data, "settings.json")), "Previous settings must import with the original backup directory.");
    var custom = defaults with { BackupDirectory = Path.Combine(scratch, "自定义备份") };
    custom.Save();
    Require(Settings.Load().BackupDirectory == custom.BackupDirectory, "A custom backup directory must be kept even when absent.");
    var renamedData = Path.Combine(scratch, "Aokaro", "Data");
    Environment.SetEnvironmentVariable("AOKARO_DATA", renamedData);
    (defaults with { BackupDirectory = Path.Combine(scratch, "GalaSave", "Data", "Backups") }).Save();
    Require(Settings.Load().BackupDirectory == Path.Combine(renamedData, "Backups"),
        "Recover the old sibling default after the old installation has been removed.");
    Environment.SetEnvironmentVariable("AOKARO_DATA", data);
    defaults.Save();
    if (args is ["--steam", var steamPath])
    {
        var source = GameSource.From(steamPath, true);
        var found = Library.ScanSource(source, profile);
        foreach (var game in found.Games)
        {
            Console.WriteLine($"{game.Title} | {game.Engine}");
            foreach (var location in game.Locations)
                Console.WriteLine($"  {location.Label}: {location.Path} ({location.Files.Length} files)");
        }
        Console.WriteLine($"{found.Games.Count} recognized; {found.Unmatched} unmatched; {found.Unreadable} unreadable.");
        return;
    }
    Require(defaults.Library.Length == 0 && defaults.BackupDirectory == Path.Combine(data, "Backups"),
        "First launch must not assume a game library or a data drive.");

    var isFixture = args.Length == 0;
    if (isFixture)
    {
        MetadataChecks.Run(scratch);
        RestoreChecks.Run(scratch);
        MissingGameChecks.Run(scratch, defaults);
        LibraryOrderingChecks.Run(scratch, defaults);
    }
    var root = isFixture ? Path.Combine(scratch, "不同磁盘上的 游戏库") : args[0];
    if (isFixture)
    {
        var install = Path.Combine(root, "Hakoniwa Ver1.01");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "game.exe"), "scan fixture");
        foreach (var variant in new[] { "Save", "Save_chs" })
        {
            var location = Path.Combine(install, variant);
            Directory.CreateDirectory(location);
            File.WriteAllText(Path.Combine(location, "global.ini"), variant);
        }
        var kiri = Directory.CreateDirectory(Path.Combine(scratch, "自定义目录测试")).FullName;
        File.WriteAllText(Path.Combine(kiri, "krkr.exe"), "");
        File.WriteAllText(Path.Combine(kiri, "krkr.cf"), "datapath=profile");
        Directory.CreateDirectory(Path.Combine(kiri, "Save"));
        var variantPath = Directory.CreateDirectory(Path.Combine(kiri, "Save_chs")).FullName;
        File.WriteAllText(Path.Combine(variantPath, "data0.ksd"), "fixture");
        var paths = Library.Scan(kiri, profile).Games.Single().Locations;
        Require(paths.Count == 2 && paths.Single(loc => loc.Path == Path.Combine(kiri, "profile")).State == SaveState.Missing &&
            paths.Single(loc => loc.Path == variantPath).CanBackup, "Configured path and verified variant must take precedence over empty guesses.");
    }
    (defaults with { Library = root }).Save();
    Require(Settings.Load().Library == root, "The chosen library must persist.");
    var result = Library.Scan(root, profile);
    var available = result.Games.Count(game => game.Locations.Any(location => location.CanBackup));
    var multiple = result.Games.Count(game => game.Locations.Count > 1);
    var expected = isFixture ? (1, 1, 1) : (41, 32, 8);
    Require((result.Games.Count, available, multiple) == expected && result.Unmatched == 0, "Library totals differ from the expected fixture.");
    if (!isFixture)
    {
        var cafe = result.Games.Single(game => game.Title == "星光咖啡馆与死神之蝶");
        Require(cafe.Locations.All(loc => loc.CanBackup) && cafe.Locations.Select(loc => loc.Label).SequenceEqual(["原版", "汉化版"]), "Cafe Stella must show both locations.");
    }
    var title = result.Games.Single(game => game.Title == "Hakoniwa Ver1.01");
    var legacy = new Settings(root, defaults.BackupDirectory, profile);
    legacy.Save();
    Require(Settings.Load().Members is null && legacy.Candidates(result).Length == result.Games.Count,
        "Legacy scans must be reviewed before they become library members.");
    var firstRoot = GameSource.From(root, false);
    var added = Settings.Update(latest => latest.AddSource(firstRoot, [title]));
    Require(added.Members!.Single().Folder == title.Folder && !added.Candidates(result).Contains(title),
        "Only confirmed, distinct games should enter the library.");
    var launcher = Path.Combine(title.Folder, "game.exe");
    Settings.Update(latest => latest.SetLauncher(title.Folder.ToUpperInvariant(), launcher));
    var bound = Settings.Load();
    Require(bound.Members!.Single().Launcher == launcher && bound.Include([title]).Members!.Single().Launcher == launcher,
        "Launcher selection must survive reload and scans that include the existing game.");
    Require(bound.RemoveSources([firstRoot]).AddSource(firstRoot, [title]).Members!.Single().Launcher is null,
        "Removing and re-adding a source must reset the launch selection.");
    foreach (var loc in title.Locations)
    {
        var path = Snapshots.Create(title, loc, scratch);
        using var archive = ZipFile.OpenRead(path);
        Require(archive.Entries.Count == loc.Files.Length + 1, "Unexpected snapshot layout.");
        foreach (var entry in archive.Entries.Where(entry => entry.Name != "Aokaro.json"))
        {
            using var archived = entry.Open();
            using var buffer = new MemoryStream();
            archived.CopyTo(buffer);
            Require(File.ReadAllBytes(Path.Combine(loc.Path, entry.Name)).SequenceEqual(buffer.ToArray()), "Snapshot contents differ.");
        }
    }
    Require(Snapshots.Find(scratch).Select(entry => entry.Label).ToHashSet().SetEquals(["原版", "汉化版"]), "History must keep the variant label.");
    var removed = Settings.Update(latest => latest.Exclude(title.Folder));
    var restarted = Settings.Load();
    Require(restarted.Members is { Length: 0 } && Library.Refresh(restarted, discover: false).Games.Count == 0,
        "Starting the app must not restore removed games.");
    var refreshed = Library.Refresh(restarted, discover: true);
    Require(restarted.Candidates(refreshed).Count(game => game.Folder == title.Folder) == 1 &&
        Settings.Load().Members is { Length: 0 }, "Refreshing must offer the removed game once without adding it.");
    if (isFixture)
    {
        var otherRoot = removed.AddSource(GameSource.From(Directory.CreateDirectory(Path.Combine(scratch, "另一个目录")).FullName, false), []);
        Require(otherRoot.Candidates(Library.Refresh(otherRoot, true)).Single().Folder == title.Folder,
            "Refresh must still find a previously removed game outside the latest scan root.");
    }
    Require(Directory.Exists(title.Folder) && title.Locations.All(loc => loc.Entries().Length == loc.Files.Length) &&
        Snapshots.Find(scratch).Count == 2, "Removing a game must preserve the game, saves and backups.");
    Require(Settings.Update(latest => latest.Include([title, title])).Members!.Length == 1 &&
        Settings.Load().Removed.Length == 0 && Settings.Load().Members!.Single().Launcher is null,
        "Re-adding a game must clear its removal, reset its launcher and avoid duplicates.");
    Require(!Settings.Load().Candidates(refreshed).Any(x => x.Folder == title.Folder),
        "After confirmation the game must stop appearing in the add dialog.");
    if (isFixture)
    {
        var steam = GameSource.From(Path.Combine(scratch, "SteamLibrary"), false);
        var steamGame = Directory.CreateDirectory(Path.Combine(steam.Path, "steamapps", "common", "Steam 测试")).FullName;
        File.WriteAllText(Path.Combine(steamGame, "krkr.exe"), "");
        var unrelated = Directory.CreateDirectory(Path.Combine(steam.Path, "steamapps", "common", "非视觉小说")).FullName;
        File.WriteAllText(Path.Combine(unrelated, "unrelated.exe"), "");
        Require(Library.ScanSource(steam, profile) is { Unmatched: 0, Games.Count: 1 },
            "Unrelated Steam games must neither enter the library nor count as unmatched.");
        var renamed = Directory.CreateDirectory(Path.Combine(scratch, "引擎标题测试"));
        Directory.CreateDirectory(Path.Combine(renamed.FullName, "game"));
        File.WriteAllText(Path.Combine(renamed.FullName, "game.exe"), "");
        File.WriteAllText(Path.Combine(renamed.FullName, "game", "options.rpy"), "define config.name = _(\"Real Visual Novel Title\")");
        Require(Library.Scan(renamed.FullName, profile).Games.Single().EngineTitle == "Real Visual Novel Title",
            "A Ren'Py configuration title must survive the scanner independently of its folder name.");
        var ignored = Directory.CreateDirectory(Path.Combine(steam.Path, "steamapps", "downloading", "暂存")).FullName;
        File.WriteAllText(Path.Combine(ignored, "krkr.exe"), "");
        var individual = GameSource.From(Path.Combine(scratch, "自定义目录测试"), true);
        var singleGame = Library.ScanSource(individual, profile).Games.Single();
        var separateCopy = GameSource.From(title.Folder, true);
        var steamTitle = Library.ScanSource(steam, profile).Games.Single();
        var combined = Settings.Update(latest => latest.AddSource(steam, [steamTitle])
            .AddSource(individual, [singleGame]).AddSource(separateCopy, [title]));
        Require(combined.Members!.Length == 3 && Settings.Load().Sources.Length == 4,
            "Overlapping sources must persist and keep one card per installation.");
        var standalone = defaults.AddSource(individual, [singleGame]);
        standalone.Save();
        var excluded = Settings.Update(latest => latest.Exclude(singleGame.Folder.ToUpperInvariant()));
        Require(excluded.Sources.Length == 0 && excluded.Members is { Length: 0 } && excluded.Library == "" &&
            Settings.Load().Sources.Length == 0 && Library.Refresh(Settings.Load(), true).Games.Count == 0,
            "Removing the only standalone card must also remove its source now and after restart.");
        Require(Settings.Update(latest => latest.AddSource(individual, [singleGame])).Members!.Length == 1 &&
            File.Exists(Path.Combine(individual.Path, "Save_chs", "data0.ksd")), "A removed single must be safe to add again.");

        var overlap = combined.Exclude(title.Folder);
        Require(overlap.Sources.Length == 3 && !overlap.Sources.Any(s => s.Single && s.Path == separateCopy.Path) &&
            overlap.Sources.Any(s => !s.Single && s.Path == firstRoot.Path) && overlap.Sources.Any(s => s.Single && s.Path == individual.Path) &&
            !overlap.Members!.Any(m => m.Folder == title.Folder) &&
            overlap.Candidates(Library.Refresh(overlap, true, firstRoot.Path)).Any(g => g.Folder == title.Folder),
            "Card removal must drop just its single source while the parent library can still rediscover it.");

        // 0.3.6 removed the card but persisted the standalone source.
        (standalone with { Members = [], Removed = [singleGame.Folder] }).Save();
        Require(Settings.Load().Sources.Length == 0 && Settings.Load().Library == "",
            "Upgrading must clean an already removed standalone game without recreating the last source.");
        combined.Save();
        var newFolder = Directory.CreateDirectory(Path.Combine(root, "后来安装")).FullName;
        File.WriteAllText(Path.Combine(newFolder, "krkr.exe"), "");
        Require(combined.Candidates(Library.Refresh(combined, true)).Single().Folder == newFolder &&
            combined.Candidates(Library.Refresh(combined, true, steam.Path)).Length == 0,
            "All sources must discover new games, while a single library scan stays scoped.");
        Require(steam.Covers(steamTitle.Folder) && !steam.Covers(steam.Path + "2") &&
            !individual.Covers(Path.Combine(individual.Path, "sub")), "Source filters must respect directory boundaries.");
        var after = Settings.Update(latest => latest.RemoveSources([firstRoot, steam]));
        Require(after.Sources.All(s => s.Single) && after.Members!.Length == 2 &&
            !Library.Refresh(after, true).Games.Any(x => x.Folder == steamGame), "Removing both roots must retain independent additions.");
        var empty = Settings.Update(latest => latest.RemoveSources(latest.Sources));
        Require(Settings.Load().Sources.Length == 0 && empty.Members!.Length == 0 && Library.Refresh(empty, true).Games.Count == 0 &&
            Directory.Exists(steamGame) && File.Exists(Path.Combine(title.Folder, "game.exe")), "Clearing all sources must only clear library records.");
        Require(Settings.Update(latest => latest.AddSource(steam, [steamTitle])).Members!.Length == 1, "Removed libraries must support re-addition.");
        var old = new Settings(root, defaults.BackupDirectory, profile) { Members = combined.Members, Removed = [ignored] };
        old.Save();
        var migrated = Settings.Load();
        Require(migrated.Sources.Count(s => !s.Single) == 1 && migrated.Sources.Any(s => s.Single && s.Path == individual.Path) &&
            !migrated.Sources.Any(s => s.Single && s.Path == ignored), "Migration must retain confirmed singles and omit removed ones.");
        Console.WriteLine("Multi-library, Steam, individual folders, scoped discovery, overlap, bulk removal, re-add and migration passed.");
        var client = Directory.CreateDirectory(Path.Combine(scratch, "Steam 客户端")).FullName;
        var apps = Directory.CreateDirectory(Path.Combine(client, "steamapps")).FullName;
        File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"),
            "\"libraryfolders\"\n{\n\"1\" { \"path\" \"" + steam.Path.Replace("\\", "\\\\") + "\" }\n}");
        var manifest = Path.Combine(steam.Path, "steamapps", "appmanifest_123.acf");
        File.WriteAllText(manifest, "\"AppState\" { \"appid\" \"123\" \"name\" \"Steam title\" \"installdir\" \"Steam 测试\" }");
        var steamRoot = GameSource.From(client, false);
        var singleSteam = GameSource.From(steamGame, true);
        Require(singleSteam.Single && !singleSteam.Covers(steam.Path),
            "A single Steam game must not expand to its whole library.");
        var cloud = Directory.CreateDirectory(Path.Combine(client, "userdata", "789", "123", "remote")).FullName;
        File.WriteAllText(Path.Combine(cloud, "slot.ksd"), "cloud fixture");
        File.WriteAllText(Path.Combine(cloud, "unlisted.txt"), "unrelated");
        File.WriteAllText(Path.Combine(cloud, "..", "remotecache.vdf"),
            "\"123\" { \"slot.ksd\" { \"root\" \"0\" } \"../outside\" { \"root\" \"0\" } }");
        Require(!steamRoot.Single && steamRoot.Covers(steamGame), "A Steam library must resolve all registered libraries.");
        var external = Library.ScanSource(steamRoot, profile).Games.Single();
        Require(external.Title == "Steam title" && external.Folder == steamGame && external.SteamAppId == "123" &&
            external.Locations.Single(x => x.Path == cloud).Files.SequenceEqual([Path.Combine(cloud, "slot.ksd")]),
            "External installs must match the Steam manifest and only include verified cloud files.");
        var externalLibrary = defaults.AddSource(steamRoot, [external]);
        externalLibrary.Save();
        Require(Settings.Load().Members!.Single().Folder == steamGame && Settings.Load().Sources.Single().Covers(steamGame) &&
            Library.Refresh(externalLibrary, true, client).Games.Single().Title == "Steam title" &&
            Library.Refresh(Settings.Load(), false).Games.Single() is { SteamAppId: "123" } savedSteam &&
            savedSteam.Locations.Any(x => x.Path == cloud),
            "Confirmed external games must remain in the Steam scope after restart and refresh.");
    }
    Console.WriteLine($"{result.Games.Count} games / {available} available / {multiple} with multiple locations; both snapshot variants passed.");
}
finally
{
    Require(scratch.StartsWith(Path.TrimEndingDirectorySeparator(temp) + Path.DirectorySeparatorChar,
        StringComparison.OrdinalIgnoreCase) && (File.GetAttributes(scratch) & FileAttributes.ReparsePoint) == 0,
        "Unexpected test directory.");
    Directory.Delete(scratch, recursive: true);
}


