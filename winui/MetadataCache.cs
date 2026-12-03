// Copyright (c) 2026 Noyshi

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Aokaro;

internal static partial class Metadata
{
    private static string LegacyDirectory => MetadataRoot("用户数据", "作品资料");
    private const string LockFile = "metadata.lock";

    private static string CacheKey(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));

    private static string Folder(Game game, bool write = false)
    {
        var key = CacheKey(game.Folder);
        var target = Path.Combine(DirectoryPath, key);
        var legacy = Path.Combine(LegacyDirectory, key);
        if (Directory.Exists(target) || !Directory.Exists(legacy)) return target;
        try
        {
            CheckCachePath(target);
            CheckCachePath(legacy);
            Directory.CreateDirectory(DirectoryPath);
            Directory.Move(legacy, target);
            return target;
        }
        catch (Exception error) when (!write && error is IOException or UnauthorizedAccessException)
        {
            return Directory.Exists(target) ? target : legacy;
        }
    }

    internal static bool IsLocked(Game game) => File.Exists(Path.Combine(Folder(game), LockFile));

    internal static void SetLocked(Game game, bool locked)
    {
        var folder = Folder(game, write: true);
        CheckCachePath(folder);
        var marker = Path.Combine(folder, LockFile);
        if (locked) File.WriteAllText(marker, "");
        else File.Delete(marker);
    }

    internal static async Task<GameMetadata?> OptimizeCachedArtwork(Game game, CancellationToken cancellation)
    {
        var work = Read(game);
        if (work is null) return null;
        var candidates = new[] { (Name: work.Cover, Artwork: true), (Name: work.Banner, Artwork: true) }
            .Concat(work.Characters.Select(character => (Name: character.Image, Artwork: false)))
            .Where(image => image.Name is not null && !image.Name.EndsWith(".webp", StringComparison.Ordinal))
            .DistinctBy(image => image.Name).ToArray();
        if (candidates.Length == 0) return null;
        var folder = Folder(game, write: true);
        CheckCachePath(folder);
        var converted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            if (ImagePath(game, candidate.Name) is not { } path) continue;
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > (12 << 20) || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var bytes = await File.ReadAllBytesAsync(path, cancellation).ConfigureAwait(false);
            int longest = ArtworkSize(candidate.Artwork, ArtworkDimensions.Portrait(bytes));
            if (await ArtworkEncoding.ToWebp(bytes, longest, cancellation).ConfigureAwait(false) is { } image)
                converted[candidate.Name!] = await WriteArtwork(folder, image, ".webp", cancellation).ConfigureAwait(false);
        }
        if (converted.Count == 0) return null;
        string? Result(string? name) => name is not null && converted.TryGetValue(name, out var image) ? image : name;
        var optimized = work with
        {
            Cover = Result(work.Cover), Banner = Result(work.Banner),
            Characters = work.Characters.Select(character => character with { Image = Result(character.Image) }).ToArray(),
        };
        var temporary = Path.Combine(folder, "metadata.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(optimized), cancellation).ConfigureAwait(false);
            File.Move(temporary, Path.Combine(folder, "metadata.json"), overwrite: true);
        }
        finally { TryDelete(temporary); }
        foreach (var original in converted.Keys) TryDelete(Path.Combine(folder, original));
        return optimized;
    }

    internal static void DeleteGame(string path)
    {
        var key = CacheKey(path);
        foreach (var root in new[] { DirectoryPath, LegacyDirectory })
            DeleteCacheFolder(Path.Combine(root, key));
    }

    internal static void DeleteAll()
    {
        foreach (var root in new[] { DirectoryPath, LegacyDirectory })
        {
            if (!Directory.Exists(root)) continue;
            CheckCachePath(root);
            foreach (var folder in Directory.EnumerateDirectories(root)
                .Where(path => Regex.IsMatch(Path.GetFileName(path), "^[0-9A-F]{64}$")))
                DeleteCacheFolder(folder);
        }
    }

    internal static int DeleteUnmatched()
    {
        int removed = 0;
        foreach (var root in new[] { DirectoryPath, LegacyDirectory })
        {
            if (!Directory.Exists(root)) continue;
            CheckCachePath(root);
            foreach (var folder in Directory.EnumerateDirectories(root).Where(path =>
                Regex.IsMatch(Path.GetFileName(path), "^[0-9A-F]{64}$") &&
                !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
            {
                if (File.Exists(Path.Combine(folder, LockFile)) || HasWork(folder)) continue;
                DeleteCacheFolder(folder);
                removed++;
            }
        }
        return removed;
    }

    private static bool HasWork(string folder)
    {
        var file = Path.Combine(folder, "metadata.json");
        try
        {
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) return true;
            var work = JsonSerializer.Deserialize<GameMetadata>(File.ReadAllText(file));
            return !string.IsNullOrWhiteSpace(work?.Title) && (!string.IsNullOrWhiteSpace(work.Source) ||
                Uri.TryCreate(work.Page, UriKind.Absolute, out var page) && IsHttps(page));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or JsonException) { return false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
    }

    private static void PruneReplacedAssets(Game game, string folder, GameMetadata snapshot)
    {
        var retained = snapshot.Characters.Select(character => character.Image)
            .Append(snapshot.Cover).Append(snapshot.Banner).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(folder))
            if (Regex.IsMatch(Path.GetFileName(path), @"^[0-9A-F]{64}\.(?:jpg|png|webp|avif)(?:\.tmp)?$") &&
                !retained.Contains(Path.GetFileName(path)))
                TryDelete(path);
        var legacy = Path.Combine(LegacyDirectory, CacheKey(game.Folder));
        if (legacy != folder && Directory.Exists(legacy))
        {
            try { DeleteCacheFolder(legacy); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void DeleteCacheFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        CheckCachePath(folder);
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(path);
            if (name is "metadata.json" or "metadata.tmp" or LockFile ||
                Regex.IsMatch(name, @"^[0-9A-F]{64}\.(?:jpg|png|webp|avif)(?:\.tmp)?$"))
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("元数据缓存包含链接，无法安全清理。");
                File.Delete(path);
            }
        }
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    private static void CheckCachePath(string path)
    {
        for (var folder = new DirectoryInfo(path); folder is not null; folder = folder.Parent)
            if (folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("元数据缓存路径包含链接。");
    }
}
