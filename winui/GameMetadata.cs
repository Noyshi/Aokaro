// Copyright (c) 2026 Noyshi

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic;

namespace Aokaro;

internal sealed record CharacterMetadata(string Name, string Description, string? Image)
{
    [JsonIgnore] internal string? OriginalName { get; init; }
}
internal sealed record GameMetadata(string Title, string Description, string Source, string Page,
    string? Cover, CharacterMetadata[] Characters)
{
    public string? Banner { get; init; }
    public string? CoverSource { get; init; }
    public string? Publisher { get; init; }
    public string? DescriptionSource { get; init; }
    public bool PortraitCover { get; init; }
    public bool IsNsfw { get; init; }
    public string? Genre { get; init; }
    public int ClassificationVersion { get; init; }
    [JsonIgnore] internal string? ChineseTitle { get; init; }
    [JsonIgnore] internal (string Url, string Source, bool Portrait)[] CoverAlternatives { get; init; } = [];
    [JsonIgnore] internal string[] BannerAlternatives { get; init; } = [];
    public int ArtworkVersion { get; init; }
    public bool PendingArtwork { get; init; }
    internal bool ArtworkComplete => ArtworkVersion > 0 && !PendingArtwork;
    internal string? CardCover => ArtworkVersion == 0 && Source == Metadata.KunSource ? null : Cover;
}

internal sealed record MetadataProgress(string Stage, int Completed, int Total, long Bytes = 0, long? Size = null);

internal static partial class Metadata
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
    });

    internal static string DirectoryPath
        => MetadataRoot("UserData", "Metadata");

    private static string MetadataRoot(string parent, string leaf)
    {
        var data = Settings.DataDirectory;
        if (string.Equals(Path.GetPathRoot(data), @"D:\", StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(@"D:\"))
            return Path.Combine(data, parent, leaf);
        return Path.Combine(@"D:\Aokaro", parent, leaf);
    }

    internal static GameMetadata? Read(Game game)
    {
        try
        {
            var file = Path.Combine(Folder(game), "metadata.json");
            if (!File.Exists(file) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) return null;
            var work = JsonSerializer.Deserialize<GameMetadata>(File.ReadAllText(file));
            if (string.IsNullOrWhiteSpace(work?.Title)) return null;
            return work with
            {
                Source = work.Source ?? "", Page = work.Page ?? "", Description = work.Description ?? "",
                Genre = work.Genre is { Length: > 0 and <= 10 } ? work.Genre : null,
                Characters = (work.Characters ?? []).Where(character => !string.IsNullOrWhiteSpace(character?.Name))
                    .Select(character => character with { Description = character.Description ?? "" }).ToArray(),
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static string? ImagePath(Game game, string? image)
    {
        if (image is null) return null;
        if (image.StartsWith(CustomCoverPrefix, StringComparison.Ordinal))
            return CustomCoverPath(game.Folder, image) is { } custom && File.Exists(custom) ? custom : null;
        if (!Regex.IsMatch(image, @"^[0-9A-F]{64}\.(?:jpg|png|webp|avif)$")) return null;
        var path = Path.Combine(Folder(game), image);
        return File.Exists(path) ? path : null;
    }

    internal static string? HomeImagePath(Game game, GameMetadata? data) =>
        ImagePath(game, data?.Banner) ?? ImagePath(game, data?.Cover);

    internal static async Task<GameMetadata> Save(Game game, GameMetadata data, CancellationToken cancellation,
        IProgress<MetadataProgress>? progress = null, IProgress<GameMetadata>? coverReady = null, bool replace = false)
    {
        if (IsLocked(game)) throw new IOException("元数据已锁定。");
        var folder = Folder(game, write: true);
        CheckCachePath(folder);
        Directory.CreateDirectory(folder);
        var previous = replace ? null : Read(game);
        if (previous?.Page != data.Page) previous = null;
        var total = 2 + data.Characters.Length;
        var completed = 0;
        async Task<string?> Asset(string stage, string? url)
        {
            progress?.Report(new(stage, completed, total));
            var image = await SaveImage(folder, url, cancellation, (bytes, size) =>
                progress?.Report(new(stage, completed, total, bytes, size))).ConfigureAwait(false);
            completed++;
            return image;
        }
        var downloaded = new Dictionary<string, (string? File, bool? Portrait)>();
        async Task<(string? File, bool? Portrait)> Artwork(string stage, string url)
        {
            if (downloaded.TryGetValue(url, out var cached)) return cached;
            progress?.Report(new(stage, completed, total));
            bool? portrait = null;
            var file = await SaveImage(folder, url, cancellation,
                (bytes, size) => progress?.Report(new(stage, completed, total, bytes, size)),
                bytes => portrait = ArtworkDimensions.Portrait(bytes), artwork: true).ConfigureAwait(false);
            return downloaded[url] = (file, portrait);
        }

        bool preferPageCover = data.Source == KunSource && data.CoverSource is null && data.Cover is not null;
        var candidates = (data.Cover is { } primary
            ? new[] { (Url: primary, Source: data.CoverSource ?? data.Source, Portrait: data.PortraitCover) } : [])
            .Concat(data.CoverAlternatives).OrderByDescending(item => preferPageCover && item.Url == data.Cover)
            .ThenByDescending(item => item.Portrait).DistinctBy(item => item.Url).ToArray();
        (string? File, string? Source, bool? Portrait) selected = default;
        var cachedCover = previous?.Cover is { } oldCover ? ImagePath(game, oldCover) : null;
        bool? oldPortrait = cachedCover is null ? null : CachedArtworkPortrait(cachedCover);
        foreach (var candidate in candidates)
        {
            var (file, portrait) = await Artwork("下载封面", candidate.Url).ConfigureAwait(false);
            if (file is null) continue;
            if (selected.File is null || portrait == true) selected = (file, candidate.Source, portrait);
            if (portrait == true || preferPageCover && candidate.Url == data.Cover) break;
        }
        if (cachedCover is not null && (selected.File is null || !preferPageCover && oldPortrait == true && selected.Portrait != true))
            selected = (previous!.Cover, previous.CoverSource ?? previous.Source, oldPortrait);
        completed++;
        var cover = selected.File;
        var coverSource = selected.Source != data.Source ? selected.Source : null;
        bool hasBannerCandidates = data.Banner is not null || data.BannerAlternatives.Length > 0;
        var previousBanner = (data.Source != KunSource || hasBannerCandidates) &&
            previous?.Banner is { } oldBanner && ImagePath(game, oldBanner) is { } bannerPath &&
            CachedArtworkPortrait(bannerPath) == false ? oldBanner : null;
        string? PreviousCharacterImage(CharacterMetadata character) =>
            previous?.Characters.FirstOrDefault(item => item.Name == character.Name)?.Image;
        var snapshot = data with
        {
            Cover = cover, CoverSource = coverSource, Banner = previousBanner, PortraitCover = selected.Portrait == true,
            Publisher = data.Publisher ?? previous?.Publisher,
            Characters = data.Characters.Length == 0 ? previous?.Characters ?? []
                : data.Characters.Select(character => character with { Image = PreviousCharacterImage(character) }).ToArray(),
            ArtworkVersion = cover is not null ? 2 : 0,
            PendingArtwork = false,
            ClassificationVersion = 1,
        };
        if (cover is not null && coverReady is not null && !replace)
        {
            var partial = snapshot with { PendingArtwork = true };
            await Commit(partial).ConfigureAwait(false);
            coverReady.Report(partial);
        }

        string? banner = null;
        var bannerUrls = new[] { data.Banner }.OfType<string>().Concat(data.BannerAlternatives);
        if (data.Source != KunSource) bannerUrls = bannerUrls.Concat(candidates.Where(item => !item.Portrait).Select(item => item.Url));
        foreach (var url in bannerUrls.Distinct().Take(6))
        {
            var image = await Artwork("下载横版背景", url).ConfigureAwait(false);
            if (image.Portrait != false) continue;
            banner = image.File;
            break;
        }
        banner ??= previousBanner;
        if (data.Source != KunSource) banner ??= downloaded.Values.FirstOrDefault(image => image.Portrait == false).File;
        completed++;
        var characters = new List<CharacterMetadata>();
        foreach (var character in data.Characters)
        {
            var image = await Asset("下载角色图片", character.Image).ConfigureAwait(false);
            characters.Add(character with { Image = image ?? PreviousCharacterImage(character) });
        }
        snapshot = snapshot with
        {
            Banner = banner ?? snapshot.Banner,
            Characters = characters.Count > 0 ? characters.ToArray() : snapshot.Characters,
        };
        await Commit(snapshot).ConfigureAwait(false);
        var retained = snapshot.Characters.Select(item => item.Image).Append(snapshot.Cover).Append(snapshot.Banner).ToHashSet();
        foreach (var unused in downloaded.Values.Select(item => item.File).OfType<string>().Distinct().Where(name => !retained.Contains(name)))
            TryDelete(Path.Combine(folder, unused));
        if (replace)
        {
            try { PruneReplacedAssets(game, folder, snapshot); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return snapshot;

        async Task Commit(GameMetadata value)
        {
            cancellation.ThrowIfCancellationRequested();
            var temp = Path.Combine(folder, "metadata.tmp");
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(value), cancellation).ConfigureAwait(false);
            File.Move(temp, Path.Combine(folder, "metadata.json"), overwrite: true);
        }
    }

    private static bool? CachedArtworkPortrait(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[Math.Min(stream.Length, 256 * 1024)];
            return ArtworkDimensions.Portrait(header.AsSpan(0, stream.ReadAtLeast(header, header.Length, false)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static async Task<string?> SaveImage(string folder, string? url, CancellationToken cancellation,
        Action<long, long?> progress, Action<byte[]>? inspect = null, bool artwork = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsHttps(uri) ||
            uri.Host is not ("img.m.cn.cname4593.yjs-cdn.com" or "image.kungal.iloveren.link"
                or "img.kungal.com" or "www.kungal.com" or "store.ymgal.games" or "cdn.ymgal.games"
                or "cloud.touchgaloss.com" or "img.touchgalstatic.org" or "touchgal-image.moyu.moe" or "image.touchgal.moyu.moe"
                or "t.vndb.org" or "s.vndb.org" or "shared.akamai.steamstatic.com" or "shared.fastly.steamstatic.com"
                or "cdn.akamai.steamstatic.com" or "cdn.cloudflare.steamstatic.com" or "cdn.fastly.steamstatic.com")) return null;
        try
        {
            var bytes = await Download(uri, 12 << 20, cancellation, progress).ConfigureAwait(false);
            var extension = ImageExtension(bytes);
            if (extension is null) return null;
            inspect?.Invoke(bytes);
            int longestSide = ArtworkSize(artwork, ArtworkDimensions.Portrait(bytes));
            var webp = await ArtworkEncoding.ToWebp(bytes, longestSide, cancellation).ConfigureAwait(false);
            return await WriteArtwork(folder, webp ?? bytes, webp is null ? extension : ".webp", cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or IOException ||
            error is OperationCanceledException && !cancellation.IsCancellationRequested) { return null; }
    }

    private static int ArtworkSize(bool artwork, bool? portrait) => artwork ? portrait == false ? 1920 : 800 : 640;

    private static string? ImageExtension(byte[] bytes) => (bytes.Length >= 12, bytes) switch
            {
                (true, [0xff, 0xd8, 0xff, ..]) => ".jpg",
                (true, [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ..]) => ".png",
                (true, [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..]) => ".webp",
                _ when ArtworkDimensions.IsAvif(bytes) => ".avif",
                _ => null,
            };

    private static async Task<string> WriteArtwork(string folder, byte[] bytes, string extension, CancellationToken cancellation)
    {
        var name = Convert.ToHexString(SHA256.HashData(bytes)) + extension;
        var path = Path.Combine(folder, name);
        if (!File.Exists(path))
        {
            var temporary = path + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes, cancellation).ConfigureAwait(false);
                File.Move(temporary, path, overwrite: true);
            }
            finally { TryDelete(temporary); }
        }
        return name;
    }

    internal static string Simplify(string value)
    {
        try { return Strings.StrConv(value, VbStrConv.SimplifiedChinese, 2052) ?? value; }
        catch (ArgumentException) { return value; }
    }

    private static string Normalize(string text) => string.Concat(Simplify(text).Normalize(NormalizationForm.FormKC)
        .ToLowerInvariant().Where(char.IsLetterOrDigit));

    private static string CleanName(string text) => Regex.Replace(text.Replace('_', ' '),
        @"(?:[\s_-]+(?:4k|fhd|hd|汉化版|中文版|简体中文版|免安装版|(?:simplified|traditional)\s+chinese(?:\s+edition)?|chinese\s+edition|ver(?:sion)?\.?\s*\d[\d.]*))+$", "",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();

    internal static string[] Titles(Game game)
    {
        var files = new List<string>();
        try
        {
            files.AddRange(Directory.EnumerateFiles(game.Folder, "*.exe")
                .Select(Path.GetFileNameWithoutExtension).OfType<string>()
                .Where(name => !Regex.IsMatch(name, @"^(?:game|start|launcher|config|cmvs\d*|setup|unins\d*)$", RegexOptions.IgnoreCase)));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new[] { game.SteamAppId is null ? game.EngineTitle ?? game.Title : game.Title, game.Title, Path.GetFileName(game.Folder) }.Concat(files)
            .Select(CleanName).Where(name => Normalize(name).Length >= 2 && name.Length <= 100)
            .DistinctBy(Normalize).Take(3).ToArray();
    }

    private static bool IsHttps(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    private static async Task<byte[]> Download(Uri uri, int limit, CancellationToken cancellation,
        Action<long, long?>? progress = null, HttpRequestMessage? message = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        using var request = message ?? new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("Aokaro/0.4");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new IOException("元数据文件过大。");
        await using var network = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[32768];
        long reported = 0;
        int read;
        while ((read = await network.ReadAsync(chunk, deadline.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit) throw new IOException("元数据文件过大。");
            buffer.Write(chunk, 0, read);
            if (buffer.Length - reported >= 128 * 1024)
            {
                reported = buffer.Length;
                progress?.Invoke(buffer.Length, response.Content.Headers.ContentLength);
            }
        }
        progress?.Invoke(buffer.Length, response.Content.Headers.ContentLength);
        return buffer.ToArray();
    }
}
