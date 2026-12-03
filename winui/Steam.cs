// Copyright (c) 2026 Noyshi

using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Aokaro;

internal static class Steam
{
    private static readonly StringComparer Compare = StringComparer.OrdinalIgnoreCase;

    // The local VDF/ACF files use Valve KeyValues: quoted strings and nested objects.
    private sealed class Node
    {
        internal Dictionary<string, string> Values { get; } = new(Compare);
        internal Dictionary<string, Node> Children { get; } = new(Compare);
    }

    private static readonly Regex Tokens = new("""//[^\r\n]*|"((?:\\.|[^"\\])*)"|[{}]""");
    private static Node? Read(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 8 << 20) return null;
            var stack = new Stack<Node>();
            var root = new Node();
            stack.Push(root);
            string? key = null;
            foreach (Match token in Tokens.Matches(File.ReadAllText(path)))
            {
                if (token.Value.StartsWith("//", StringComparison.Ordinal)) continue;
                if (token.Value == "{")
                {
                    if (key is null || stack.Count > 32) return null;
                    var child = new Node();
                    stack.Peek().Children[key] = child;
                    stack.Push(child);
                    key = null;
                }
                else if (token.Value == "}")
                {
                    if (key is not null || stack.Count < 2) return null;
                    stack.Pop();
                }
                else
                {
                    var value = token.Groups[1].Value.Replace(@"\\", @"\").Replace("\\\"", "\"");
                    if (key is null) key = value;
                    else { stack.Peek().Values[key] = value; key = null; }
                }
            }
            return key is null && stack.Count == 1 ? root : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal sealed record InstalledGame(string Id, string Name, string Folder);

    internal static InstalledGame[] InstalledGames()
    {
        var roots = new HashSet<string>(Compare);
        try
        {
            var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
            var candidates = new[] {
                steam,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"),
            };
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate)) continue;
                var source = GameSource.From(candidate, false);
                roots.UnionWith(source.SteamFolders);
                var apps = new DirectoryInfo(Path.Combine(candidate, "steamapps"));
                if (Directory.Exists(Path.Combine(apps.FullName, "common")))
                    roots.Add(Path.Combine(apps.FullName, "common"));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException) { }
        var games = new Dictionary<string, InstalledGame>(Compare);
        foreach (var root in roots)
        {
            var apps = new DirectoryInfo(root).Parent;
            if (apps is null || !Directory.Exists(apps.FullName)) continue;
            ReadInstalls(apps, (folder, id, name) =>
            {
                if (Directory.Exists(folder)) games[folder] = new InstalledGame(id, name, folder);
            });
        }
        return games.Values.OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static void ReadInstalls(DirectoryInfo apps, Action<string, string, string> accept)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(apps.FullName, "appmanifest_*.acf"))
            {
                var state = Read(file)?.Children.GetValueOrDefault("AppState");
                if (state is null || !state.Values.TryGetValue("appid", out var id) || !uint.TryParse(id, out _) ||
                    !Compare.Equals(Path.GetFileName(file), $"appmanifest_{id}.acf") ||
                    !state.Values.TryGetValue("installdir", out var dir) || !SafeRelative(dir) ||
                    !state.Values.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name)) continue;
                accept(Path.Combine(apps.FullName, "common", dir), id, name.Trim());
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException) { }
    }

    internal static GameSource Resolve(GameSource source)
    {
        if (source.Single) return source;
        var path = new DirectoryInfo(source.Path);
        var apps = Compare.Equals(path.Name, "steamapps") ? path :
            Compare.Equals(path.Name, "common") && Compare.Equals(path.Parent?.Name, "steamapps") ? path.Parent! :
            new DirectoryInfo(Path.Combine(path.FullName, "steamapps"));
        var common = Path.Combine(apps.FullName, "common");
        var index = Path.Combine(apps.FullName, "libraryfolders.vdf");
        if (!Directory.Exists(common) && !File.Exists(index)) return source;

        var roots = new HashSet<string>(Compare) { common };
        // An explicitly selected common directory represents only that install library.
        if (!Compare.Equals(path.FullName, common))
        {
            var folders = Read(index)?.Children.GetValueOrDefault("libraryfolders");
            if (folders is null) roots.UnionWith(source.SteamFolders);
            else
            {
                var paths = folders.Children.Values.Select(x => x.Values.GetValueOrDefault("path"))
                    .Concat(folders.Values.Where(x => uint.TryParse(x.Key, out _)).Select(x => x.Value));
                foreach (var value in paths)
                {
                    if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value) ||
                        value.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                    roots.Add(Path.GetFullPath(Path.Combine(value, "steamapps", "common")));
                }
            }
        }
        return source with { Single = false, SteamFolders = roots.ToArray() };
    }

    private static DirectoryInfo? AppsFor(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir?.Parent is not null; dir = dir.Parent)
            if (Compare.Equals(dir.Name, "common") && Compare.Equals(dir.Parent.Name, "steamapps")) return dir.Parent;
        return null;
    }

    internal static bool IsLibraryGamePath(string folder) => AppsFor(folder) is not null;

    internal static ScanResult IdentifyInstalls(ScanResult scan, string scannedFolder, string roaming, string? clientHint = null)
    {
        if (scan.Games.Count == 0 || AppsFor(scannedFolder) is not { } apps) return scan;
        try { return IdentifyInstalls(scan, apps, roaming, clientHint); }
        catch (IOException) { return scan with { Unreadable = scan.Unreadable + 1 }; }
        catch (UnauthorizedAccessException) { return scan with { Unreadable = scan.Unreadable + 1 }; }
    }

    private static ScanResult IdentifyInstalls(ScanResult scan, DirectoryInfo apps, string roaming, string? clientHint)
    {
        var installs = new Dictionary<string, (string Id, string Name)>(Compare);
        foreach (var file in Directory.EnumerateFiles(apps.FullName, "appmanifest_*.acf"))
        {
            var state = Read(file)?.Children.GetValueOrDefault("AppState");
            if (state is null || !state.Values.TryGetValue("appid", out var id) || !uint.TryParse(id, out _) ||
                !Compare.Equals(Path.GetFileName(file), $"appmanifest_{id}.acf") ||
                !state.Values.TryGetValue("installdir", out var dir) || !SafeRelative(dir) ||
                !state.Values.TryGetValue("name", out var name)) continue;
            installs[Path.Combine(apps.FullName, "common", dir)] = (id, name);
        }
        if (installs.Count == 0) return scan;
        var client = clientHint is not null && Directory.Exists(Path.Combine(clientHint, "userdata"))
            ? clientHint : apps.Parent!.FullName;
        if (!Directory.Exists(Path.Combine(client, "userdata")))
        {
            var registered = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
            if (registered is not null && GameSource.From(registered, false).SteamFolders.Contains(
                Path.Combine(apps.FullName, "common"), Compare)) client = registered;
        }
        var userData = Path.Combine(client, "userdata");
        var accounts = Directory.Exists(userData) ? Directory.GetDirectories(userData)
            .Where(x => uint.TryParse(Path.GetFileName(x), out _)).ToArray() : [];
        var games = scan.Games.Select(game =>
        {
            if (!installs.TryGetValue(game.Folder, out var install)) return game;
            var locations = game.Locations.ToList();
            foreach (var account in accounts)
                AddCloudLocations(Path.Combine(account, install.Id), install.Id, game, roaming, locations);
            return game with { Title = install.Name, Locations = locations, SteamAppId = install.Id };
        }).ToArray();
        return scan with { Games = games };
    }

    private static bool SafeRelative(string path) => path.Length > 0 && !Path.IsPathRooted(path) &&
        path.Split('\\', '/').All(part => part.Length > 0 && part != "." && part != ".." &&
            part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);

    private static void AddCloudLocations(string app, string id, Game game, string roaming, List<SaveLocation> locations)
    {
        var cache = Read(Path.Combine(app, "remotecache.vdf"))?.Children.GetValueOrDefault(id);
        if (cache is null) return;
        var matches = new Dictionary<string, List<string>>(Compare);
        foreach (var (relative, entry) in cache.Children)
        {
            var root = entry.Values.GetValueOrDefault("root");
            var basePath = root switch { "0" => Path.Combine(app, "remote"), "1" => game.Folder, "4" => roaming, _ => null };
            if (basePath is null || !SafeRelative(relative)) continue;
            var path = Path.GetFullPath(Path.Combine(basePath, relative));
            // Auto-Cloud files in a user profile must also agree with the game's own path rule.
            if (root == "4" && !game.Locations.Any(loc => path.StartsWith(
                Path.TrimEndingDirectorySeparator(loc.Path) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) continue;
            var name = Path.GetFileName(path);
            if (Compare.Equals(name, "steam_autocloud.vdf") || !File.Exists(path)) continue;
            var folder = Path.GetDirectoryName(path)!;
            if (!matches.TryGetValue(folder, out var names)) matches[folder] = names = [];
            names.Add(name);
        }
        foreach (var (folder, names) in matches)
        {
            var existing = locations.FindIndex(x => Compare.Equals(x.Path, folder));
            if (existing >= 0 && locations[existing].Review) continue;
            if (existing >= 0)
            {
                var original = locations[existing];
                if (original.Patterns.Length == 0) continue;
                locations[existing] = (original with { Patterns = original.Patterns.Concat(names).Distinct(Compare).ToArray() }).Inspect();
            }
            else
            {
                var loc = new SaveLocation(folder, "Steam 同步目录", "Steam 同步清单与本机文件匹配。", names.ToArray()).Inspect();
                if (loc.CanBackup) locations.Add(loc);
            }
        }
    }
}