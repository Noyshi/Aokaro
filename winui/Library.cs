// Copyright (c) 2026 Noyshi

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aokaro;

internal sealed record Game(string Title, string Engine, string Folder, IReadOnlyList<SaveLocation> Locations)
{
    internal string? SteamAppId { get; init; }
    internal string? EngineTitle { get; init; }
    internal string? LocalCompany { get; init; }
}
internal sealed record ScanResult(IReadOnlyList<Game> Games, int Unmatched, int Unreadable)
{
    internal int RemovedInstallations { get; init; }
}
internal sealed record Rule(string Title, string Engine, LocationRule[] Locations);
internal sealed record LocationRule(string Path, string Label, string[] Pattern, string Evidence, string? Source, bool Skip);
internal enum SaveState { Missing, Empty, Available, Review, Unreadable }

internal sealed record SaveLocation(string Path, string Label, string Evidence, string[] Patterns, bool Review = false)
{
    internal SaveState State { get; private set; }
    internal string[] Files { get; private set; } = [];
    internal bool CanOpen => State is SaveState.Empty or SaveState.Available or SaveState.Review;
    internal bool CanBackup => State == SaveState.Available;

    internal SaveLocation Inspect()
    {
        Files = [];
        try
        {
            Files = Entries();
            State = Review ? SaveState.Review : Files.Length == 0 ? SaveState.Empty : SaveState.Available;
        }
        catch (DirectoryNotFoundException) { State = SaveState.Missing; }
        catch (FileNotFoundException) { State = SaveState.Missing; }
        catch (IOException) { State = SaveState.Unreadable; }
        catch (UnauthorizedAccessException) { State = SaveState.Unreadable; }
        return this;
    }

    internal string[] Entries()
    {
        if ((File.GetAttributes(Path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("存档目录是链接。请选择实际目录。");
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
            RecurseSubdirectories = Patterns.Length == 0,
        };
        return Directory.EnumerateFiles(Path, "*", options)
            .Where(file => Patterns.Length == 0 || Patterns.Any(pattern =>
                FileSystemName.MatchesSimpleExpression(pattern, System.IO.Path.GetFileName(file), ignoreCase: true)))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

internal static class Library
{
    private static readonly StringComparer Compare = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex Utility = new(@"^(unins|install|setup|vc_?redist|unitycrash|crashpad|configure|dxsetup)", RegexOptions.IgnoreCase);
    private static readonly Regex SaveFolder = new(@"^(savedata|savsdata|save|userdata)(?:[_-]?[a-z]{2,4})?$", RegexOptions.IgnoreCase);
    private static readonly Regex ChineseFolder = new(@"(?:[_-](?:ch[snt]|zh|cn)|datachs)$", RegexOptions.IgnoreCase);
    private static readonly string[] Patches = ["备份", "补丁", "全CG", "免DVD", "修改器"];
    private static readonly string[] GenericFiles = ["*.sav", "*.save", "*.dat", "*.dat.bak", "*.json", "*.ini", "*.cfg", "*.xml", "*.db", "*.sqlite", "*.rpgsave", "*.rmmzsave", "*.ksd", "*.cfu"];
    private static readonly string[] KiriFiles = ["*.ksd", "*.cfu", "*.bmp", "data_continue.jpg", "savecheck"];
    private static readonly string[] ArtemisFiles = ["save*.dat", "system.dat", "save*.png"];
    private static readonly IReadOnlyDictionary<string, Rule> Catalog = LoadCatalog();

    private static readonly Guid LocalId = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
    private static readonly Guid RoamingId = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");
    private static readonly Guid DocumentsId = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
    private static readonly Guid SavedGamesId = new("4C5C32FF-BB9D-43B0-BF3C-0119BE49E143");

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, nint token, out nint path);

    private static string Profile(Guid id, Environment.SpecialFolder folder)
    {
        const uint NoPackageRedirection = 0x00010000;
        if (SHGetKnownFolderPath(in id, NoPackageRedirection, 0, out var allocated) >= 0 && allocated != 0)
        {
            try { return Marshal.PtrToStringUni(allocated)!; }
            finally { Marshal.FreeCoTaskMem(allocated); }
        }
        return Environment.GetFolderPath(folder);
    }

    private static string Local => Profile(LocalId, Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Profile(RoamingId, Environment.SpecialFolder.ApplicationData);
    private static string Documents => Profile(DocumentsId, Environment.SpecialFolder.MyDocuments);
    private static string LocalLow => Path.Combine(Path.GetDirectoryName(Local) ?? Local, "LocalLow");
    private static string SavedGames
    {
        get
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var path = Profile(SavedGamesId, Environment.SpecialFolder.UserProfile);
            return string.Equals(path, profile, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(profile, "Saved Games") : path;
        }
    }

    private static Dictionary<string, Rule> LoadCatalog()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Aokaro.catalog.json")!;
        var values = JsonSerializer.Deserialize<Rule[]>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        return values.ToDictionary(rule => rule.Title, Compare);
    }

    internal static ScanResult ScanSource(GameSource source, IReadOnlyDictionary<string, string[]> manual, string? steamClient = null)
    {
        if (!source.Single) source = Steam.Resolve(source);
        if (source.SteamFolders.Length == 0)
        {
            var local = Scan(source.Path, manual, recursive: !source.Single, countUnmatched: !Steam.IsLibraryGamePath(source.Path));
            return Steam.IdentifyInstalls(local, source.Path, Roaming, steamClient);
        }
        var games = new Dictionary<string, Game>(Compare);
        int unmatched = 0, unreadable = 0;
        foreach (var common in source.SteamFolders)
        {
            try
            {
                var result = Steam.IdentifyInstalls(Scan(common, manual, countUnmatched: false), common, Roaming, source.SteamClient);
                foreach (var game in result.Games) games[game.Folder] = game;
                unmatched += result.Unmatched;
                unreadable += result.Unreadable;
            }
            catch (IOException) { unreadable++; }
            catch (UnauthorizedAccessException) { unreadable++; }
        }
        return new ScanResult(games.Values.ToArray(), unmatched, unreadable);
    }

    internal static (Settings, ScanResult) RefreshSaved(bool discover, string? scope = null)
    {
        var settings = Settings.Load();
        int removed = 0;
        if (discover)
        {
            var candidates = (settings.Members ?? [])
                .Where(entry => ConfirmedMissing(settings.Sources, scope, entry.Folder)).ToHashSet();
            if (candidates.Count > 0)
                settings = Settings.Update(latest =>
                {
                    foreach (var entry in latest.Members ?? [])
                    {
                        if (!candidates.Contains(entry) || !ConfirmedMissing(latest.Sources, scope, entry.Folder)) continue;
                        latest = latest.Exclude(entry.Folder);
                        removed++;
                    }
                    return latest;
                });
        }
        return (settings, Refresh(settings, discover, scope) with { RemovedInstallations = removed });
    }

    private static bool ConfirmedMissing(GameSource[] sources, string? scope, string folder)
    {
        try
        {
            // Exists also returns false on access errors. Only a missing-path error can remove a card.
            try { File.GetAttributes(folder); return false; }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }

            // Walk up only inside the selected library (the direct parent for a standalone game).
            // An offline Steam library or a broken mount must not look like an empty folder.
            var anchors = new HashSet<string>(Compare);
            foreach (var source in sources.Where(s => s.InScope(scope) && s.Covers(folder)))
            {
                if (source.Single)
                {
                    if (Path.GetDirectoryName(folder) is { } parent) anchors.Add(parent);
                }
                else if (source.SteamFolders.Length > 0) anchors.UnionWith(source.SteamFolders);
                else anchors.Add(source.Path);
            }
            for (var dir = new DirectoryInfo(folder); dir.Parent is { } parentDir; dir = parentDir)
            {
                if (!anchors.Any(anchor => GameSource.Within(parentDir.FullName, anchor))) break;
                if (Directory.Exists(parentDir.FullName))
                    return !Directory.EnumerateFileSystemEntries(parentDir.FullName, dir.Name, SearchOption.TopDirectoryOnly).Any();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    internal static ScanResult Refresh(Settings settings, bool discover, string? scope = null)
    {
        var detected = new Dictionary<string, Game>(Compare);
        int unmatched = 0, unreadable = 0;
        void Inspect(GameSource source, bool report = true)
        {
            if (source.Single && detected.TryGetValue(source.Path, out var known) &&
                (known.SteamAppId is not null || !Steam.IsLibraryGamePath(source.Path))) return;
            try
            {
                var client = source.Single ? settings.Sources.FirstOrDefault(s =>
                    s.SteamFolders.Length > 0 && s.Covers(source.Path) && Directory.Exists(Path.Combine(s.SteamClient, "userdata"))) : null;
                var result = ScanSource(source, settings.Manual, client?.SteamClient);
                if (report)
                {
                    unreadable += result.Unreadable;
                    unmatched += result.Unmatched;
                }
                foreach (var game in result.Games)
                    if (game.SteamAppId is not null || detected.GetValueOrDefault(game.Folder)?.SteamAppId is null)
                        detected[game.Folder] = game;
            }
            catch (IOException) { if (report) unreadable++; }
            catch (UnauthorizedAccessException) { if (report) unreadable++; }
        }
        if (discover)
            foreach (var source in settings.Sources.Where(s => s.InScope(scope)).OrderBy(s => s.Single))
                Inspect(source);
        foreach (var entry in settings.Members ?? [])
            Inspect(new GameSource(entry.Folder, true), !discover || scope is null ||
                settings.Sources.Any(s => s.InScope(scope) && s.Covers(entry.Folder)));
        return new ScanResult(detected.Values.OrderBy(x => x.Folder, Compare).ToArray(), unmatched, unreadable);
    }

    internal static ScanResult Scan(string root, IReadOnlyDictionary<string, string[]> manual, bool recursive = true, bool countUnmatched = true)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        var games = new List<Game>();
        int unmatched = 0, unreadable = 0;
        while (pending.TryPop(out var folder))
        {
            FileSystemInfo[] items;
            try { items = folder.GetFileSystemInfos(); }
            catch (IOException) { unreadable++; continue; }
            catch (UnauthorizedAccessException) { unreadable++; continue; }

            var directories = items.OfType<DirectoryInfo>().Where(item =>
                (item.Attributes & FileAttributes.ReparsePoint) == 0).ToArray();
            var names = items.OfType<FileInfo>().Select(item => item.Name).ToHashSet(Compare);
            var executables = names.Where(name => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !Utility.IsMatch(name)).ToArray();
            var standalone = File.Exists(Path.Combine(folder.FullName, "tyrano", "tyrano.js"));
            if (executables.Length > 0 || standalone || !recursive)
            {
                Game? game = Catalog.TryGetValue(folder.Name, out var rule)
                    ? FromRule(folder.FullName, rule)
                    : Detect(folder, directories, names, executables);
                manual.TryGetValue(folder.FullName, out var extra);
                if (game is null && countUnmatched)
                    game = Unidentified(folder, directories, executables);
                if (game is not null || extra is { Length: > 0 })
                {
                    var located = game?.Locations.ToList() ?? [];
                    foreach (var path in extra ?? [])
                        Add(located, new SaveLocation(path, "手动添加", "由你选择的存档目录。", []));
                    var found = game ?? new Game(folder.Name, "手动添加", folder.FullName, []);
                    bool inferTitle = found.EngineTitle is null && !Catalog.ContainsKey(folder.Name);
                    var (executableTitle, company) = ExecutableIdentity(folder.FullName, executables, inferTitle);
                    games.Add(found with { Locations = located,
                        EngineTitle = found.EngineTitle ?? executableTitle, LocalCompany = company });
                    continue;
                }
                if (countUnmatched && executables.Length > 0) unmatched++;
            }
            if (!recursive) continue;
            foreach (var directory in directories.Reverse())
                if (!Skip(directory.Name)) pending.Push(directory);
        }
        return new ScanResult(games.OrderBy(game => game.Folder, Compare).ToList(), unmatched, unreadable);
    }

    private static string? UsableTitle(string? value)
    {
        var title = value?.Trim().Trim('"', '\'').Trim();
        return title is { Length: >= 2 and <= 100 } && !title.Any(char.IsControl) &&
            !Regex.IsMatch(title, @"^(?:game|application|ren.?py|kirikiri|tyranoscript|nscripter|onscripter|unity|launcher)(?:\s+(?:engine|runtime|launcher|v?[\d.]+))*$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? title : null;
    }

    private static (string? Title, string? Company) ExecutableIdentity(string folder, IEnumerable<string> executables, bool inferTitle)
    {
        string? title = null;
        string? company = null;
        foreach (var executable in executables.OrderBy(name => name, Compare).Take(4))
        {
            try
            {
                var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(folder, executable));
                if (inferTitle) title ??= UsableTitle(version.ProductName);
                if (version.CompanyName?.Trim() is { Length: > 1 and <= 180 } publisher &&
                    !publisher.Any(char.IsControl) && !Compare.Equals(publisher, "Microsoft Corporation"))
                    company ??= publisher;
                if ((!inferTitle || title is not null) && company is not null) break;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        }
        return (title, company);
    }

    private static Game Escude(DirectoryInfo folder, string[] executables)
    {
        var locations = new List<SaveLocation>();
        var programs = executables.Select(Path.GetFileNameWithoutExtension).OfType<string>().ToArray();
        var root = Path.Combine(Documents, "ESCUDE");
        if (programs.Length > 0 && Directory.Exists(root))
        {
            try
            {
                foreach (var save in new DirectoryInfo(root).EnumerateDirectories())
                {
                    if (!programs.Any(program => SimilarProgram(program, save.Name))) continue;
                    Add(locations, new SaveLocation(save.FullName, "用户存档",
                        "在 Documents\\ESCUDE 中按程序名称匹配存档目录。", ["*.sys", "*.dat", "*.cfg", "*.sav"]));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return new Game(folder.Name, "Escu:de", folder.FullName, locations);
    }

    private static bool SimilarProgram(string program, string folder)
    {
        if (folder.Length < 3 || program.Length < 3) return false;
        return string.Equals(program, folder, StringComparison.OrdinalIgnoreCase) ||
            program.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ||
            folder.StartsWith(program, StringComparison.OrdinalIgnoreCase);
    }

    private static Game Ism(DirectoryInfo folder, string[] executables)
    {
        var locations = new List<SaveLocation>();
        var (title, company) = ExecutableIdentity(folder.FullName, executables, true);
        if (company is not null && SafeComponent(company))
        {
            var root = Path.Combine(Documents, company);
            if (Directory.Exists(root))
            {
                try
                {
                    foreach (var save in new DirectoryInfo(root).EnumerateDirectories())
                    {
                        if (!save.EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                            .Any(file => file.Extension.ToLowerInvariant() is ".sav" or ".dat" or ".sys" or ".tmp" or ".id"))
                            continue;
                        Add(locations, new SaveLocation(save.FullName, "用户存档",
                            "在 Documents\\" + company + " 下按存档文件定位。", ["*.sav", "*.dat", "*.sys", "*.tmp", "*.id"]));
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        return new Game(folder.Name, "ISM", folder.FullName, locations) { EngineTitle = title };
    }

    private static Game Advhd(DirectoryInfo folder, string[] executables)
    {
        var locations = new List<SaveLocation>();
        var (title, company) = ExecutableIdentity(folder.FullName, executables, true);
        var root = Path.Combine(Roaming, "WillPlus");
        if (Directory.Exists(root))
        {
            try
            {
                var candidates = new DirectoryInfo(root).EnumerateDirectories()
                    .Where(save => save.Name.Length is >= 1 and <= 120).Take(32).ToArray();
                var keys = new[] { folder.Name, title }
                    .Concat(executables.Select(Path.GetFileNameWithoutExtension))
                    .Where(value => value is { Length: >= 3 })
                    .Select(value => value!)
                    .Distinct(Compare).ToArray();
                foreach (var save in candidates)
                {
                    bool single = candidates.Length == 1;
                    if (!single && !keys.Any(key => save.Name.Contains(key, StringComparison.OrdinalIgnoreCase) ||
                        key.Contains(save.Name, StringComparison.OrdinalIgnoreCase))) continue;
                    Add(locations, new SaveLocation(save.FullName, "用户存档",
                        single ? "WillPlus 用户目录中仅有一个存档目录。" : "在 WillPlus 用户目录中按游戏名称匹配。",
                        ["*.sav", "*.dat", "*.bmp", "*.ini"], Review: true));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return new Game(folder.Name, "AdvHD", folder.FullName, locations) { EngineTitle = title };
    }

    private static bool SafeComponent(string? value)
    {
        var text = value?.Trim();
        return text is { Length: >= 1 and <= 100 } && text != "." && text != ".." &&
            text.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    private static Game Unidentified(DirectoryInfo folder, DirectoryInfo[] children, string[] executables)
    {
        var locations = new List<SaveLocation>();
        var seen = new HashSet<string>(Compare);
        void Consider(string path, string label, string evidence)
        {
            try
            {
                if (!Directory.Exists(path)) return;
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (!seen.Add(full)) return;
                Add(locations, new SaveLocation(full, label, evidence, GenericFiles, true));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        static bool LikelySave(string name) => SaveFolder.IsMatch(name) ||
            name.StartsWith("save", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("save", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("存档") || name.Contains("存檔");

        foreach (var child in children.Where(child => LikelySave(child.Name)))
            Consider(child.FullName, "游戏内存档", "目录名像存档目录，已标为待确认。");
        foreach (var container in children.Where(child =>
            new[] { "data", "game", "content", "www" }.Contains(child.Name, Compare)))
        {
            try
            {
                foreach (var child in container.EnumerateDirectories().Take(64).Where(child => LikelySave(child.Name)))
                    Consider(child.FullName, "游戏内嵌套存档", "在资源目录中发现疑似存档文件夹，已标为待确认。");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        var names = new List<string> { folder.Name };
        if (executables.Length > 0)
            names.Add(Path.GetFileNameWithoutExtension(executables.OrderBy(name => name, Compare).First()));
        foreach (var name in names.Where(name => name.Length is >= 2 and <= 80).Distinct(Compare).Take(2))
        {
            Consider(Path.Combine(SavedGames, name), "Saved Games", "与游戏同名的 Saved Games 目录，已标为待确认。");
            Consider(Path.Combine(Documents, name), "文档目录", "与游戏同名的文档目录，已标为待确认。");
        }

        var (title, company) = ExecutableIdentity(folder.FullName, executables, true);
        return new Game(folder.Name, "未识别", folder.FullName, locations)
        {
            EngineTitle = title,
            LocalCompany = company,
        };
    }

    private static bool Skip(string name) => name.StartsWith('.') || Patches.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))
        || new[] { "save", "savedata", "node_modules", "MonoBleedingEdge", "System Volume Information" }.Contains(name, Compare);

    private static Game FromRule(string folder, Rule rule)
    {
        var locations = new List<SaveLocation>();
        foreach (var loc in rule.Locations)
        {
            string path = loc.Path.StartsWith("$DOC\\", StringComparison.Ordinal) ? Path.Combine(Documents, loc.Path[5..])
                : loc.Path.StartsWith("$APP\\", StringComparison.Ordinal) ? Path.Combine(Roaming, loc.Path[5..])
                : loc.Path.StartsWith("$LOCAL\\", StringComparison.Ordinal) ? Path.Combine(Local, loc.Path[7..])
                : Path.Combine(folder, loc.Path);
            Add(locations, new SaveLocation(path, loc.Label, loc.Evidence, loc.Pattern, loc.Skip));
        }
        return new Game(rule.Title, rule.Engine, folder, locations);
    }

    private static void Add(List<SaveLocation> locations, SaveLocation location, bool requireMatches = false)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location.Path));
        if (locations.Any(item => Compare.Equals(item.Path, full))) return;
        var inspected = (location with { Path = full }).Inspect();
        if (!requireMatches || inspected.Files.Length > 0) locations.Add(inspected);
    }

    private static Game? Detect(DirectoryInfo folder, DirectoryInfo[] children, HashSet<string> names, string[] executables)
    {
        string root = folder.FullName;
        string At(string name) => Path.Combine(root, name);
        bool HasExtension(string ext) => names.Any(name => Path.GetExtension(name).Equals(ext, StringComparison.OrdinalIgnoreCase));
        var locations = new List<SaveLocation>();

        foreach (var game in new[] { At("game"), At("data"), root })
        {
            if (!Directory.Exists(game)) continue;
            var scripts = Directory.GetFiles(game, "*.rpy");
            if (scripts.Length == 0 && Directory.GetFiles(game, "*.rpyc").Length == 0 &&
                Directory.GetFiles(game, "*.rpa").Length == 0 && !(game == At("game") && Directory.Exists(At("renpy")))) continue;
            string[] patterns = ["*.save", "persistent", "persistent.bak", "navigation.json"];
            Add(locations, new SaveLocation(Path.Combine(game, "saves"), "游戏内存档", "Ren’Py 的安装目录存档。", patterns));
            var metadata = RenpyMetadata.Collect(game);
            string? engineTitle = UsableTitle(RenpyMetadata.Only(metadata, "name"));
            if (engineTitle is null)
            {
                foreach (var script in scripts.OrderByDescending(path => Compare.Equals(Path.GetFileName(path), "options.rpy")))
                {
                    engineTitle = UsableTitle(Regex.Match(Read(script),
                        """(?m)^\s*(?:define\s+|\$\s*)?config\.name\s*=\s*(?:_\(\s*)?["']([^"'\r\n]+)["']""").Groups[1].Value);
                    if (engineTitle is not null) break;
                }
            }
            bool hasSavedir = metadata.ContainsKey("savedir");
            string? savedir = RenpyMetadata.Only(metadata, "savedir");
            string? saveDirectory = RenpyMetadata.Only(metadata, "save_directory");
            if (hasSavedir)
            {
                if (savedir is not null && Path.IsPathFullyQualified(savedir))
                    Add(locations, new SaveLocation(savedir, "用户存档", "从 config.savedir 解析。", patterns));
            }
            else if (saveDirectory is not null && IsSafeRelative(saveDirectory))
            {
                string? overrideRoot = Environment.GetEnvironmentVariable("RENPY_PATH_TO_SAVES");
                if (string.IsNullOrWhiteSpace(overrideRoot))
                    overrideRoot = Key(Read(At("environment.txt")), "RENPY_PATH_TO_SAVES");
                var portable = folder;
                while (portable is not null && !Directory.Exists(Path.Combine(portable.FullName, "Ren'Py Data"))) portable = portable.Parent;
                var appData = string.IsNullOrWhiteSpace(overrideRoot)
                    ? portable is null ? Path.Combine(Roaming, "RenPy") : Path.Combine(portable.FullName, "Ren'Py Data")
                    : Path.GetFullPath(overrideRoot, root);
                Add(locations, new SaveLocation(Path.Combine(appData, saveDirectory), "用户存档", "从 config.save_directory 解析。", patterns));
            }
            return new Game(folder.Name, "Ren’Py", root, locations) { EngineTitle = engineTitle };
        }

        if (HasExtension(".xp3") && names.Any(name => IsXp3(At(name))) ||
            names.Contains("startup.tjs") && Directory.Exists(At("scenario")) ||
            executables.Any(name => Regex.IsMatch(name, @"^krkr(?:2|z(?:64)?)?\.exe$", RegexOptions.IgnoreCase)))
        {
            string? engineTitle = null;
            foreach (var exe in executables)
            {
                var config = Read(At(Path.GetFileNameWithoutExtension(exe) + ".cf"));
                engineTitle ??= UsableTitle(Key(config, "title"));
                var value = Key(config, "datapath");
                if (value.Length == 0)
                {
                    // Some builds append the configuration to the executable instead
                    // of shipping a .cf file. Load it as data so no game code runs.
                    foreach (var embedded in EngineConfig.EmbeddedOptions(At(exe)))
                    {
                        var match = Regex.Match(embedded,
                            @"(?im)^[ \t]*-?datapath[ \t]*=[ \t]*([^\r\n\x00]+)");
                        if (!match.Success) continue;
                        value = match.Groups[1].Value.Trim().Trim('"', '\'').Replace(@"\\", @"\");
                        break;
                    }
                }
                if (value.Length == 0) continue;
                value = Regex.Replace(value, @"\\x([0-9a-fA-F]{1,6})", match =>
                {
                    int code = Convert.ToInt32(match.Groups[1].Value, 16);
                    return RuneValue(code);
                }).Replace(@"\\", @"\");
                value = value.Replace("$(exepath)", root, StringComparison.OrdinalIgnoreCase)
                    .Replace("$(appdatapath)", Roaming, StringComparison.OrdinalIgnoreCase)
                    .Replace("$(vistapath)", Roaming, StringComparison.OrdinalIgnoreCase)
                    .Replace("$(personalpath)", Documents, StringComparison.OrdinalIgnoreCase)
                    .Replace("$(savedgamespath)", SavedGames, StringComparison.OrdinalIgnoreCase);
                if (!value.Contains("$(") && (Path.IsPathFullyQualified(value) || IsSafeRelative(value)))
                    Add(locations, new SaveLocation(Path.GetFullPath(value, root), "引擎配置位置",
                        "从 .cf 或可执行文件内嵌配置的 datapath 解析。", KiriFiles));
            }
            return Generic("吉里吉里 / KAG", "savedata", KiriFiles, configured: locations.Count > 0) with { EngineTitle = engineTitle };
        }

        if (names.Contains("nscript.dat") || (names.Contains("0.txt") || names.Contains("00.txt")) && (HasExtension(".nsa") || HasExtension(".sar")))
        {
            var path = root;
            string? engineTitle = null;
            foreach (var file in new[] { "0.txt", "00.txt", "nscript.dat" })
            {
                var text = Read(At(file), file == "nscript.dat");
                engineTitle ??= UsableTitle(Regex.Match(text, "(?mi)^\\s*caption\\s+\"([^\"\\r\\n]+)\"").Groups[1].Value);
                var match = Regex.Match(text, @"(?mi)^[ \t]*savedir[ \t]+""([^""]+)""");
                if (!match.Success || !IsSafeRelative(match.Groups[1].Value)) continue;
                path = Path.Combine(root, match.Groups[1].Value);
                break;
            }
            Add(locations, new SaveLocation(path, "NScripter 存档", "由 savedir 配置或引擎默认规则定位。",
                ["save*.dat", "envdata", "gloval.sav", "global.sav", "kidoku.dat", "*log.dat"]));
            return new Game(folder.Name, "NScripter / ONScripter", root, locations) { EngineTitle = engineTitle };
        }

        if (TryReadTyrano(root, out var tyrano, out var tyranoPackage))
        {
            var id = Key(tyrano, ";projectID").TrimEnd(';');
            if (IsTyranoId(id))
            {
                if (Key(tyrano, ";configSave").TrimEnd(';').Equals("file", StringComparison.OrdinalIgnoreCase))
                    Add(locations, new SaveLocation(root, "Tyrano 文件存档", "Config.tjs 指定文件存档。", [id + "_*.sav"]));
                else
                {
                    var profile = PackageName(tyranoPackage);
                    if (profile is not null)
                    {
                        var leveldb = Path.Combine(Roaming, profile, "Local Storage", "leveldb");
                        if (EngineConfig.ContainsMarker(leveldb, id))
                            Add(locations, new SaveLocation(leveldb, "Electron WebStorage",
                                "在 Chromium Local Storage 中匹配到 projectID。", []));
                    }
                }
            }
            return new Game(folder.Name, "TyranoScript", root, locations)
            {
                EngineTitle = UsableTitle(Key(tyrano, ";gameTitle").TrimEnd(';')) ??
                    UsableTitle(PackageName(tyranoPackage)),
            };
        }

        if (names.Contains("UnityPlayer.dll"))
        {
            string? engineTitle = null;
            var data = children.FirstOrDefault(child => child.Name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase));
            if (data is not null)
            {
                var lines = Read(Path.Combine(data.FullName, "app.info"))
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length >= 2 && SafeComponent(lines[0]) && SafeComponent(lines[1]))
                {
                    string company = lines[0].Trim(), product = lines[1].Trim();
                    engineTitle = UsableTitle(product);
                    var path = Path.Combine(LocalLow, company, product);
                    Add(locations, new SaveLocation(path, "Unity 用户存档",
                        "从 Unity app.info 的公司与产品名称定位。", ["*.dat", "*.sav", "*.json", "*.es3"])
                    {
                        Review = !Directory.Exists(path),
                    });
                }
            }
            return new Game(folder.Name, "Unity", root, locations) { EngineTitle = engineTitle };
        }

        var web = Directory.Exists(At("www")) ? At("www") : root;
        if (File.Exists(Path.Combine(web, "js", "rpg_core.js")))
        {
            string? engineTitle = null;
            var system = Path.Combine(web, "data", "System.json");
            if (File.Exists(system))
            {
                try
                {
                    using var document = JsonDocument.Parse(Read(system));
                    if (document.RootElement.TryGetProperty("gameTitle", out var title))
                        engineTitle = UsableTitle(title.GetString());
                }
                catch (JsonException) { }
            }
            Add(locations, new SaveLocation(Path.Combine(web, "save"), "游戏内存档",
                "RPG Maker MV/MZ 的 save 目录。",
                ["*.rpgsave", "*.rmmzsave", "global.rpgsave", "global.rmmzsave", "config.rpgsave"]));
            return new Game(folder.Name, "RPG Maker MV / MZ", root, locations) { EngineTitle = engineTitle };
        }

        if (names.Contains("game.ini") && names.Any(name => Regex.IsMatch(name, @"^rgss\d{3}e?\.dll$", RegexOptions.IgnoreCase)))
        {
            bool newer = names.Any(name => name.StartsWith("rgss3", StringComparison.OrdinalIgnoreCase));
            Add(locations, new SaveLocation(root, "游戏内存档", "RPG Maker 的安装目录存档。",
                ["Save*.rvdata2", "Save*.rxdata", "Save*.rvdata", "*.rvdata2", "*.rxdata"]));
            return new Game(folder.Name, newer ? "RPG Maker VX Ace" : "RPG Maker XP / VX", root, locations);
        }

        if (names.Contains("data.wolf") || names.Contains("wolfrpg.dll"))
        {
            Add(locations, new SaveLocation(Directory.Exists(At("SaveData")) ? At("SaveData") : At("save"),
                "游戏内存档", "Wolf RPG 的存档目录。", ["*.sav", "*.dat", "*.cfg"]));
            return new Game(folder.Name, "Wolf RPG", root, locations);
        }

        if (File.Exists(At(@"data\game.vseal")) && names.Contains("sdl3.dll"))
        {
            foreach (var exe in executables)
            {
                var path = Path.Combine(Local, "VersaEngine", Path.GetFileNameWithoutExtension(exe));
                if (Directory.Exists(path)) Add(locations, new SaveLocation(path, "用户存档", "按 VersaEngine 用户目录与程序名称定位。", ["*.vdat", "*.vpd", "*.vcfg"]));
            }
            return new Game(folder.Name, "VersaEngine", root, locations);
        }

        if (names.Contains("configure.cfg") && names.Contains("configure.exe") &&
            names.Contains("data.bin") && names.Contains("script.bin"))
            return Escude(folder, executables);

        if (names.Contains("ism.exe") && names.Contains("ism.dll")) return Ism(folder, executables);

        if (names.Contains("AdvHD.exe")) return Advhd(folder, executables);

        if (names.Contains("iarsys.dll") || names.Contains("iarsys64.dll") || HasExtension(".pfs")) return Generic("Artemis", "savedata", ArtemisFiles);
        if (names.Overlaps(["cs2.exe", "cs2conf.dll", "cs2confx.dll"])) return Generic("CatSystem2", "save", ["save*.dat"]);
        if (names.Overlaps(["siglusengine.exe", "siglusengine_chs.exe"])) return Generic("SiglusEngine", "savedata", ["*.sav", "*.ini"]);
        foreach (var content in children)
        {
            if (!File.Exists(Path.Combine(content.FullName, "data", "pack", "script.cpz")) ||
                !File.Exists(Path.Combine(content.FullName, "key.cfg")) ||
                !Read(Path.Combine(content.FullName, "initial.cfg")).TrimStart()
                    .StartsWith("[CMVS_INIT_CFG]", StringComparison.OrdinalIgnoreCase)) continue;

            Add(locations, new SaveLocation(At(content.Name + "-Save"), "游戏内存档",
                "CMVS 分离式资源目录使用相邻的同名 -Save 目录。",
                ["save*.dat", "save*.bak", "system.dat", "system.bak", "cmvs.cfg", "cmvs.cfg.bak", "*.sav"]));
        }
        if (locations.Count > 0) return new Game(folder.Name, "CMVS", root, locations);
        if (names.Overlaps(["cmvs32.exe", "cmvs64.exe"])) return Generic("CMVS", "save", ["system.dat", "system.bak", "*.sav"]);
        if (names.Contains("eagls.dll")) return Generic("EAGLS", "Save", ["*.sav"]);
        if (names.Contains("yscfg.dat")) return Generic("Yuka System", "save", ["*.sd"]);
        if (names.Contains("alicestart.ini") || names.Contains("system40.ini") && HasExtension(".ain"))
            return Generic("AliceSoft", "SaveData", ["*.asd", "*.sav", "*.vsf", "*.msk", "*.qnt"]);
        if (HasExtension(".gdb") && HasExtension(".arc")) return Generic("BGI / Ethornell", "UserData", ["*.sud"]);
        if (names.Contains("Start.exe") && names.Contains("scr.arc") && names.Contains("message.dat") &&
            names.Contains("params.dat") && Directory.Exists(At("Save")))
            return Generic("Atelier Kaguya / AdvGame Module", "Save",
                ["*.ini", "save*.dat", "save*.bmp", "qsave*.dat", "qsave*.bmp"]);
        return null;

        Game Generic(string engine, string fallback, string[] patterns, bool configured = false)
        {
            foreach (var dir in children.Where(child => SaveFolder.IsMatch(child.Name)))
            {
                // A configured datapath takes priority. Keep additional variants only with matching files.
                Add(locations, new SaveLocation(dir.FullName, ChineseFolder.IsMatch(dir.Name) ? "汉化或中文目录" : "游戏内存档",
                    "由引擎标记与存档目录命名定位。", patterns), requireMatches: configured);
            }
            if (locations.Count == 0)
                Add(locations, new SaveLocation(At(fallback), "引擎默认目录", "由引擎标记与默认存档规则定位。", patterns));
            return new Game(folder.Name, engine, root, locations);
        }
    }

    private static string RuneValue(int code) => System.Text.Rune.TryCreate(code, out var rune) ? rune.ToString() : "\uFFFD";

    private static bool TryReadTyrano(string installation, out string config, out string package)
    {
        config = "";
        package = "";
        foreach (var content in new[] { installation, Path.Combine(installation, "resources", "app") })
        {
            if (!File.Exists(Path.Combine(content, "tyrano", "tyrano.js"))) continue;
            config = Read(Path.Combine(content, "data", "system", "Config.tjs"));
            package = Read(Path.Combine(content, "package.json"));
            return true;
        }

        var path = Path.Combine(installation, "resources", "app.asar");
        if (!File.Exists(path)) return false;
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> header = stackalloc byte[16];
            file.ReadExactly(header);
            uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            uint jsonSize = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 4 || headerSize < 8 ||
                jsonSize == 0 || jsonSize > Math.Min(16 << 20, headerSize - 8)) return false;
            var json = new byte[jsonSize];
            file.ReadExactly(json);
            using var index = JsonDocument.Parse(json);
            if (!TryAsarEntry(index.RootElement, ["tyrano", "tyrano.js"], out _)) return false;
            config = ReadAsarText(file, headerSize, index.RootElement, ["data", "system", "Config.tjs"], 1 << 20) ?? "";
            package = ReadAsarText(file, headerSize, index.RootElement, ["package.json"], 64 << 10) ?? "";
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (JsonException) { return false; }
    }

    private static string? ReadAsarText(Stream file, uint headerSize, JsonElement root, string[] names, int maxLength)
    {
        if (!TryAsarEntry(root, names, out var entry) ||
            !entry.TryGetProperty("offset", out var rawOffset) || rawOffset.ValueKind != JsonValueKind.String ||
            !long.TryParse(rawOffset.GetString(), out var offset) || offset < 0 ||
            !entry.TryGetProperty("size", out var rawSize) || rawSize.ValueKind != JsonValueKind.Number ||
            !rawSize.TryGetInt32(out var length) || length is <= 0 || length > maxLength ||
            offset > file.Length - (8 + (long)headerSize) - length) return null;
        file.Position = 8 + (long)headerSize + offset;
        using var reader = new StreamReader(new MemoryStream(ReadMember(file, length)));
        return reader.ReadToEnd();
    }

    private static bool IsTyranoId(string id) => id.Length is > 0 and <= 80 && IsSafeRelative(id) &&
        id == Path.GetFileName(id) && id.IndexOfAny(['*', '?', '[', ']']) < 0;

    private static string? PackageName(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var key in new[] { "productName", "name" })
            {
                if (!document.RootElement.TryGetProperty(key, out var value) ||
                    value.ValueKind != JsonValueKind.String) continue;
                var name = value.GetString()?.Trim();
                if (string.IsNullOrEmpty(name) || name.Length > 80 || name is "." or ".." ||
                    name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                return name;
            }
        }
        catch (JsonException) { }
        return null;
    }

    private static bool TryAsarEntry(JsonElement node, string[] names, out JsonElement entry)
    {
        entry = node;
        foreach (var name in names)
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("files", out var files) ||
                files.ValueKind != JsonValueKind.Object || !files.TryGetProperty(name, out entry)) return false;
        }
        return entry.ValueKind == JsonValueKind.Object;
    }

    private static byte[] ReadMember(Stream file, int length)
    {
        var data = new byte[length];
        file.ReadExactly(data);
        return data;
    }

    private static bool IsSafeRelative(string path) => !string.IsNullOrWhiteSpace(path) &&
        !Path.IsPathRooted(path) && !path.Split('\\', '/').Contains("..") && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    private static bool IsXp3(string path)
    {
        if (!Path.GetExtension(path).Equals(".xp3", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[11];
            return stream.Read(header) == 11 && header.SequenceEqual(new byte[] { 88, 80, 51, 13, 10, 32, 10, 26, 139, 103, 1 });
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static string Key(string config, string name)
    {
        foreach (var line in config.Split('\n'))
        {
            var position = line.IndexOf('=');
            if (position > 0 && line[..position].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line[(position + 1)..].Trim().Trim('"', '\'');
        }
        return "";
    }

    private static string Read(string path, bool xor = false)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 4 * 1024 * 1024) return "";
            if (!xor) return File.ReadAllText(path);
            var data = File.ReadAllBytes(path);
            for (int i = 0; i < data.Length; i++) data[i] ^= 0x84;
            return System.Text.Encoding.UTF8.GetString(data);
        }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }
}

