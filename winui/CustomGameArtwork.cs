// Copyright (c) 2026 Noyshi

using System.Text.RegularExpressions;

namespace Aokaro;

internal static partial class Metadata
{
    private const string CustomArtworkPrefix = "custom-";
    private static string CustomArtworkFolder(string game) => Path.Combine(MetadataRoot("UserData", "CustomCovers"), CacheKey(game));

    private static string? CustomArtworkPath(string game, string key) =>
        Regex.IsMatch(key, @"\Acustom-[0-9A-F]{64}\.webp\z")
            ? Path.Combine(CustomArtworkFolder(game), key[CustomArtworkPrefix.Length..]) : null;

    internal static Task<string> ImportCustomCover(Game game, string path, CancellationToken cancellation) =>
        ImportCustomArtwork(game, path, "封面", null, cancellation);

    internal static async Task<string> ImportCustomArtwork(Game game, string path, string kind, int? longestSide,
        CancellationToken cancellation)
    {
        const int limit = 12 << 20;
        await using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > limit) throw new IOException($"{kind}图片大小需在 12 MB 以内。");
        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes, cancellation).ConfigureAwait(false);
        if (ImageExtension(bytes) is null) throw new IOException("请选择 JPEG、PNG、WebP 或 AVIF 图片。");
        int size = longestSide ?? ArtworkSize(true, ArtworkDimensions.Portrait(bytes));
        var webp = await ArtworkEncoding.ToWebp(bytes, size, cancellation).ConfigureAwait(false)
            ?? throw new IOException($"无法读取这张{kind}图片。");
        var folder = CustomArtworkFolder(game.Folder);
        CheckCachePath(folder);
        Directory.CreateDirectory(folder);
        return CustomArtworkPrefix + await WriteArtwork(folder, webp, ".webp", cancellation).ConfigureAwait(false);
    }

    internal static void DeleteCustomArtwork(string game, string key)
    {
        if (CustomArtworkPath(game, key) is not { } path) return;
        try
        {
            CheckCachePath(Path.GetDirectoryName(path)!);
            TryDelete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static void DeleteUnusedCustomArtwork(Game game, IEnumerable<string?> retained)
    {
        var keep = retained.OfType<string>().Where(key => key.StartsWith(CustomArtworkPrefix, StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folder = CustomArtworkFolder(game.Folder);
        try
        {
            CheckCachePath(folder);
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.EnumerateFiles(folder, "custom-*.webp"))
            {
                var key = CustomArtworkPrefix + Path.GetFileName(file);
                if (!keep.Contains(key)) TryDelete(file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static void DeleteAllCustomArtwork(string game)
    {
        var folder = CustomArtworkFolder(game);
        try
        {
            CheckCachePath(folder);
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.EnumerateFiles(folder, "custom-*.webp")) TryDelete(file);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
