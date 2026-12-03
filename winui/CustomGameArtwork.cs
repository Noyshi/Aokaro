// Copyright (c) 2026 Noyshi

using System.Text.RegularExpressions;

namespace Aokaro;

internal static partial class Metadata
{
    private const string CustomCoverPrefix = "custom-";
    private static string CustomCoverFolder(string game) => Path.Combine(MetadataRoot("UserData", "CustomCovers"), CacheKey(game));

    private static string? CustomCoverPath(string game, string key) =>
        Regex.IsMatch(key, @"\Acustom-[0-9A-F]{64}\.webp\z")
            ? Path.Combine(CustomCoverFolder(game), key[CustomCoverPrefix.Length..]) : null;

    internal static async Task<string> ImportCustomCover(Game game, string path, CancellationToken cancellation)
    {
        const int limit = 12 << 20;
        await using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > limit) throw new IOException("封面图片大小需在 12 MB 以内。");
        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes, cancellation).ConfigureAwait(false);
        if (ImageExtension(bytes) is null) throw new IOException("请选择 JPEG、PNG、WebP 或 AVIF 图片。");
        var webp = await ArtworkEncoding.ToWebp(bytes, ArtworkSize(true, ArtworkDimensions.Portrait(bytes)), cancellation)
            .ConfigureAwait(false) ?? throw new IOException("无法读取这张封面图片。");
        var folder = CustomCoverFolder(game.Folder);
        CheckCachePath(folder);
        Directory.CreateDirectory(folder);
        return CustomCoverPrefix + await WriteArtwork(folder, webp, ".webp", cancellation).ConfigureAwait(false);
    }

    internal static void DeleteCustomCover(string game, string key)
    {
        if (CustomCoverPath(game, key) is not { } path) return;
        try
        {
            CheckCachePath(Path.GetDirectoryName(path)!);
            TryDelete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
