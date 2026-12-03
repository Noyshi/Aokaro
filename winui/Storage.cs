// Copyright (c) 2026 Noyshi

using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace Aokaro;

internal sealed record LibraryEntry(string Folder, string Title, string Engine)
{
    public string? Launcher { get; init; }
    public DateTimeOffset? AddedAt { get; init; }
    public bool Favorite { get; init; }
    public bool Completed { get; init; }
    public bool HiddenFromRecent { get; init; }
}
internal sealed record GameSource(string Path, bool Single)
{
    public string[] SteamFolders { get; init; } = [];
    internal bool InScope(string? scope) => scope is null ||
        (Single ? scope.Length == 0 : string.Equals(scope, Path, StringComparison.OrdinalIgnoreCase));
    internal string SteamClient => string.Equals(System.IO.Path.GetFileName(Path), "steamapps", StringComparison.OrdinalIgnoreCase)
        ? System.IO.Path.GetDirectoryName(Path) ?? Path : Path;
    internal bool Covers(string folder) => Single ? string.Equals(Path, folder, StringComparison.OrdinalIgnoreCase) :
        Within(folder, Path) || SteamFolders.Any(root => Within(folder, root));
    internal static bool Within(string folder, string root) => string.Equals(folder, root, StringComparison.OrdinalIgnoreCase) ||
        folder.StartsWith(System.IO.Path.EndsInDirectorySeparator(root) ? root : root + System.IO.Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    internal static GameSource From(string path, bool single) =>
        Steam.Resolve(new GameSource(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path)), single));
}

internal sealed record PlayRecord(int Launches, long Seconds, DateTimeOffset? LastPlayed);
internal sealed record GameCustomization(string? Title, string? Description, string? Cover,
    string? Banner = null, CharacterMetadata[]? Characters = null);

internal sealed record Settings(string Library, string BackupDirectory, Dictionary<string, string[]> Manual)
{
    // Older versions persisted only the scan root, so membership needs a one-time review.
    public LibraryEntry[]? Members { get; init; }
    public string[] Removed { get; init; } = [];
    public GameSource[] Sources { get; init; } = [];
    public string[]? EnabledMetadataSources { get; init; }
    public string[]? MetadataProviderOrder { get; init; }
    public bool MixMetadataSources { get; init; }
    public bool AutoMetadata { get; init; } = true;
    public LibrarySort GameSort { get; init; }
    public Dictionary<string, PlayRecord> PlayHistory { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, GameCustomization> GameCustomizations { get; init; } = new();

    internal LibraryEntry? EntryFor(string folder) => Members?.FirstOrDefault(entry =>
        entry.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase));

    internal GameCustomization? CustomizationFor(string folder) => GameCustomizations.GetValueOrDefault(folder.ToUpperInvariant());

    internal Settings CustomizeGame(string folder, GameCustomization changes, string? launcher)
    {
        var updated = SetLauncher(folder, launcher);
        var customizations = new Dictionary<string, GameCustomization>(GameCustomizations);
        string key = folder.ToUpperInvariant();
        if (changes is { Title: null, Description: null, Cover: null, Banner: null, Characters: null }) customizations.Remove(key);
        else customizations[key] = changes;
        return updated with { GameCustomizations = customizations };
    }

    internal Settings DropCustomizations(IEnumerable<string> folders)
    {
        var customizations = new Dictionary<string, GameCustomization>(GameCustomizations);
        foreach (var folder in folders) customizations.Remove(folder.ToUpperInvariant());
        return this with { GameCustomizations = customizations };
    }

    internal PlayRecord PlayRecordFor(string folder) => PlayHistory.GetValueOrDefault(folder) ?? new(0, 0, null);

    internal Settings UpdatePlayRecord(string folder, Func<PlayRecord, PlayRecord> update)
    {
        var records = new Dictionary<string, PlayRecord>(PlayHistory, StringComparer.OrdinalIgnoreCase);
        records[folder] = update(PlayRecordFor(folder));
        return this with { PlayHistory = records };
    }

    private Settings MigrateSources()
    {
        if (Sources.Length != 0) return (this with { Sources = Sources.Select(Steam.Resolve).DistinctBy(
            s => (s.Path.ToUpperInvariant(), s.Single)).ToArray() }).PruneRemovedSingles();
        if (Members is null) return this;
        var known = Members.Select(x => x.Folder).Concat(Removed).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var sources = new List<GameSource>();
        if (!string.IsNullOrEmpty(Library))
            sources.Add(GameSource.From(Library, known.Contains(Library, StringComparer.OrdinalIgnoreCase)));
        foreach (var folder in known)
            if (!sources.Any(source => source.Covers(folder))) sources.Add(GameSource.From(folder, true));
        return (this with { Sources = sources.ToArray() }).PruneRemovedSingles();
    }

    internal Game[] Candidates(ScanResult result)
    {
        var known = (Members ?? []).Select(x => x.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return result.Games.Where(game => !known.Contains(game.Folder)).ToArray();
    }

    internal Settings AddSource(GameSource source, IEnumerable<Game> chosen)
    {
        var exists = Sources.Any(s => SameSource(s, source));
        return (this with {
            Library = source.Single ? Library : source.Path,
            Sources = exists ? Sources : [.. Sources, source],
        }).Include(chosen);
    }

    private static bool SameSource(GameSource a, GameSource b) =>
        a.Single == b.Single && string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);

    internal Settings RemoveSources(IReadOnlyList<GameSource> selected)
    {
        var kept = Sources.Where(s => !selected.Any(x => SameSource(s, x))).ToArray();
        bool Keep(string folder) => kept.Any(s => s.Covers(folder));
        return this with { Sources = kept, Library = kept.LastOrDefault()?.Path ?? "",
            Members = (Members ?? []).Where(x => Keep(x.Folder)).ToArray(), Removed = Removed.Where(Keep).ToArray() };
    }

    internal Settings Include(IEnumerable<Game> chosen)
    {
        var addedAt = DateTimeOffset.UtcNow;
        var entries = chosen.Where(x => Sources.Any(s => s.Covers(x.Folder)))
            .Select(x => new LibraryEntry(x.Folder, x.Title, x.Engine) { AddedAt = addedAt }).ToArray();
        return this with {
            Members = (Members ?? []).Concat(entries).DistinctBy(x => x.Folder, StringComparer.OrdinalIgnoreCase).ToArray(),
            Removed = Removed.Except(entries.Select(x => x.Folder), StringComparer.OrdinalIgnoreCase).ToArray()
        };
    }

    internal Settings Exclude(string folder) => (this with {
        Members = (Members ?? []).Where(x => !string.Equals(x.Folder, folder, StringComparison.OrdinalIgnoreCase)).ToArray(),
        Removed = Removed.Append(folder).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
    }).PruneRemovedSingles();

    internal Settings SetLauncher(string folder, string? path)
        => UpdateEntry(folder, entry => entry with { Launcher = path });

    internal Settings ToggleGameMark(string folder, LibraryViewKind mark) => UpdateEntry(folder, entry => mark switch
    {
        LibraryViewKind.Favorites => entry with { Favorite = !entry.Favorite },
        LibraryViewKind.Completed => entry with { Completed = !entry.Completed },
        _ => throw new ArgumentOutOfRangeException(nameof(mark)),
    });

    internal Settings SetGameMark(string folder, LibraryViewKind mark, bool value) => UpdateEntry(folder, entry => mark switch
    {
        LibraryViewKind.Favorites => entry with { Favorite = value },
        LibraryViewKind.Completed => entry with { Completed = value },
        _ => throw new ArgumentOutOfRangeException(nameof(mark)),
    });

    internal Settings HideRecent(string folder) => EntryFor(folder) is null
        ? this : UpdateEntry(folder, entry => entry with { HiddenFromRecent = true });

    internal Settings ShowRecent(string folder) => EntryFor(folder) is null
        ? this : UpdateEntry(folder, entry => entry with { HiddenFromRecent = false });

    private Settings UpdateEntry(string folder, Func<LibraryEntry, LibraryEntry> update)
    {
        if (Members is null || EntryFor(folder) is null)
            throw new IOException("这款游戏已移出游戏库。");
        return this with { Members = Members.Select(entry => entry.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)
            ? update(entry) : entry).ToArray() };
    }

    private Settings PruneRemovedSingles()
    {
        if (Removed.Length == 0) return this;
        var removed = Removed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = Sources.Where(source => !source.Single || !removed.Contains(source.Path)).ToArray();
        if (kept.Length == Sources.Length) return this;
        // Membership was already updated by Exclude. An offline Steam library may no longer
        // appear in the current VDF, so re-filtering unrelated members by coverage loses cards.
        return this with { Sources = kept, Library = kept.LastOrDefault()?.Path ?? "",
            Removed = Removed.Where(folder => kept.Any(source => source.Covers(folder))).ToArray() };
    }

    internal static Settings Update(Func<Settings, Settings> change)
    {
        using var gate = new Mutex(false, @"Local\Aokaro.Settings");
        try { if (!gate.WaitOne(TimeSpan.FromSeconds(3))) throw new IOException("设置正在使用中，请重试"); }
        catch (AbandonedMutexException) { }
        try
        {
            var next = change(LoadForUpdate());
            next.Save();
            return next;
        }
        finally { gate.ReleaseMutex(); }
    }
    internal static string DataDirectory
    {
        get
        {
            if (Environment.GetEnvironmentVariable("AOKARO_DATA") is { Length: > 0 } configured)
                return Path.GetFullPath(configured);
            using var preferences = Registry.CurrentUser.OpenSubKey(@"Software\Aokaro");
            var directory = preferences?.GetValue("DataDirectory") as string
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aokaro", "Data");
            return Path.GetFullPath(directory);
        }
    }

    private static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    private static string PreviousDataDirectory()
    {
        using var previous = Registry.CurrentUser.OpenSubKey(@"Software\GalaSave");
        return Environment.GetEnvironmentVariable("GALASAVE_DATA")
            ?? previous?.GetValue("DataDirectory") as string
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GalaSave", "Data");
    }

    private static void ImportPreviousSettings(string target)
    {
        var source = Path.Combine(PreviousDataDirectory(), "settings.json");
        if (!File.Exists(source)) return;
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var temp = Path.Combine(parent, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(source, temp);
            try { File.Move(temp, target); }
            catch (IOException) when (File.Exists(target)) { }
        }
        finally { File.Delete(temp); }
    }

    private Settings RecoverPreviousBackupDirectory(string dataDirectory)
    {
        if (!Path.IsPathFullyQualified(BackupDirectory)) return this;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(BackupDirectory));
        var current = new DirectoryInfo(dataDirectory);
        var install = current.Parent;
        var sibling = install?.Name.Equals("Aokaro", StringComparison.OrdinalIgnoreCase) == true &&
            current.Name.Equals("Data", StringComparison.OrdinalIgnoreCase) && install.Parent is { } parent
            ? Path.Combine(parent.FullName, "GalaSave", "Data", "Backups") : null;
        var previous = Path.Combine(Path.GetFullPath(PreviousDataDirectory()), "Backups");
        if (!path.Equals(previous, StringComparison.OrdinalIgnoreCase) &&
            !path.Equals(sibling, StringComparison.OrdinalIgnoreCase)) return this;

        // Retain existing backups and paths on an unavailable volume.
        if (!Directory.Exists(Path.GetPathRoot(path))) return this;
        try { File.GetAttributes(path); }
        catch (FileNotFoundException) { return this with { BackupDirectory = Path.Combine(dataDirectory, "Backups") }; }
        catch (DirectoryNotFoundException) { return this with { BackupDirectory = Path.Combine(dataDirectory, "Backups") }; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return this;
    }

    internal static Settings Load()
    {
        try { return LoadForUpdate(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return Empty();
    }

    private static Settings LoadForUpdate()
    {
        var file = SettingsFile;
        if (!File.Exists(file)) ImportPreviousSettings(file);
        try
        {
            var saved = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file))
                ?? throw new IOException("设置文件内容无效，原文件已保留。");
            if (saved.Library is null || saved.BackupDirectory is null || saved.Manual is null ||
                saved.Sources is null || saved.Removed is null)
                throw new IOException("设置文件缺少必要字段，原文件已保留。");
            var manual = saved.Manual.GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key,
                    group => group.SelectMany(entry => entry.Value ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    StringComparer.OrdinalIgnoreCase);
            var history = new Dictionary<string, PlayRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in saved.PlayHistory ?? [])
            {
                if (entry.Value is not null && (!history.TryGetValue(entry.Key, out var previous) ||
                    Nullable.Compare(entry.Value.LastPlayed, previous.LastPlayed) > 0))
                    history[entry.Key] = entry.Value;
            }
            return (saved with { Manual = manual, PlayHistory = history, GameCustomizations = saved.GameCustomizations ?? [],
                Members = saved.Members?.Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Folder))
                    .DistinctBy(entry => entry.Folder, StringComparer.OrdinalIgnoreCase).ToArray() })
                .RecoverPreviousBackupDirectory(Path.GetDirectoryName(file)!).MigrateSources();
        }
        catch (FileNotFoundException) { return Empty(); }
        catch (DirectoryNotFoundException) { return Empty(); }
        catch (JsonException error) { throw new IOException("无法读取设置文件，原文件已保留。", error); }
        catch (ArgumentException error) { throw new IOException("设置文件包含无效路径，原文件已保留。", error); }
    }

    private static string? PreviousPythonBackupDirectory()
    {
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var settings = Path.Combine(local, "Aokaro", "settings.json");
            if (File.Exists(settings))
            {
                var info = new FileInfo(settings);
                if (info.Length is > 0 and <= 1 << 20 &&
                    (info.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(settings));
                    if (document.RootElement.TryGetProperty("backup_directory", out var value) &&
                        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
                    {
                        var directory = Path.GetFullPath(text);
                        if (Directory.Exists(directory)) return directory;
                    }
                }
            }
            var fallback = Path.Combine(local, "Aokaro", "Backups");
            return Directory.Exists(fallback) ? fallback : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private static Settings Empty()
    {
        var backup = PreviousPythonBackupDirectory() ?? Path.Combine(DataDirectory, "Backups");
        return new("", backup, new(StringComparer.OrdinalIgnoreCase)) { Members = [] };
    }

    internal void Save()
    {
        var stateDirectory = DataDirectory;
        Directory.CreateDirectory(stateDirectory);
        var temporary = Path.Combine(stateDirectory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, SettingsFile, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) throw new IOException("目录尚未出现。");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    internal static void OpenBackup(string path)
    {
        if (!File.Exists(path)) throw new IOException("备份文件已不存在。");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}

