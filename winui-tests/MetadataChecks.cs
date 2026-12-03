// Copyright (c) 2026 Noyshi

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkiaSharp;

namespace Aokaro;

internal static class MetadataChecks
{
    internal static async Task RunTouchGalArtworkLive(string scratch)
    {
        Require(GameSource.Within(Metadata.DirectoryPath, scratch), "Live checks require an isolated cache.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        const string image = "https://cloud.touchgaloss.com/patch/815/banner/banner.avif";
        var game = new Game("Clover Day's", "fixture", Path.Combine(scratch, "clover"), []);
        var metadata = new GameMetadata(game.Title, "", Metadata.TouchGalSource, "https://www.touchgal.ink/606b995f",
            image, []) { Banner = image };
        var cached = await Metadata.Save(game, metadata, timeout.Token);
        var file = Metadata.ImagePath(game, cached.Banner);
        Require(file is not null && file.EndsWith(".webp") && cached.Banner == cached.Cover && !cached.PortraitCover &&
            ArtworkDimensions.Portrait(await File.ReadAllBytesAsync(file, timeout.Token)) == false,
            "The official TouchGal AVIF must download once and classify as landscape.");
        Console.WriteLine($"TouchGal official AVIF converted into a {new FileInfo(file!).Length:N0}-byte landscape WebP.");
    }



    internal static async Task RunLive(string scratch, bool steamOnly)
    {
        Require(GameSource.Within(Metadata.DirectoryPath, scratch), "Live checks require an isolated cache.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        var game = new Game("ATRI -My Dear Moments-", "fixture", Path.Combine(scratch, "ATRI"), []);
        var steam = await Metadata.Find(game with { SteamAppId = "1230140" }, [Metadata.SteamSource], token);
        Require(steam is { Source: Metadata.SteamSource, Cover: not null, Description.Length: > 0 } &&
            steam.Page.EndsWith("/1230140", StringComparison.Ordinal), "Steam should resolve the confirmed AppID.");
        var searchedSteam = await Metadata.Find(game, [Metadata.SteamSource], token);
        Require(searchedSteam?.Page == steam!.Page, "Steam title search must match the same AppID.");
        var steamCache = await Metadata.Save(game, steam!, token);
        Require(Metadata.ImagePath(game, steamCache.Cover) is not null, "The Steam cover must reach the isolated cache.");
        Console.WriteLine("Live Steam AppID, exact title search and cover download passed.");
        if (steamOnly) return;
        var ym = await Metadata.FromPage("https://www.ymgal.games/GA35584", token);
        var vn = await Metadata.FromPage("https://vndb.org/v27448", token);
        var cn = await Metadata.FromPage("https://www.cngal.org/entries/index/5909", token);
        Require(ym.Title.Contains("亚托莉") && ym.Description.Length > 0 &&
            ym.Characters.Any(character => character is { Image: not null, Description.Length: > 0 }), "YMgal lacks localized details.");
        Require(vn.Cover is not null && vn.Characters.Any(character => character.Image is not null), "VNDB lacks artwork.");
        Require(cn.Title == "海蓝星之梦" && cn.Description.Length > 0, "CnGal lacks the Chinese description.");
        var found = await Metadata.Find(game, Metadata.Sources, token, mix: true)
            ?? throw new InvalidOperationException("Multi-source matching did not find ATRI.");
        Require(found.Source == "月幕Galgame" && found.Title.Contains("亚托莉"), "The verified YMgal match must take priority.");
        var fallback = await Metadata.Find(game, ["VNDB"], token, mix: true);
        Require(fallback?.Source == "VNDB", "A disabled provider must not be used for fallback or title enrichment.");
        Require(await Metadata.Find(game, [], token) is null, "Disabling all providers must prevent matching.");
        var cached = await Metadata.Save(game, found, token);
        Require(Metadata.ImagePath(game, cached.Cover) is not null &&
            cached.Characters.Any(character => Metadata.ImagePath(game, character.Image) is not null), "Public artwork did not reach the local cache.");
        Console.WriteLine("Live YMgal, VNDB, CnGal, matching and local cover/character images passed.");
    }

    internal static void Run(string scratch)
    {

        Require(Metadata.Titles(new Game("Sisters Last Day of Summer Simplified Chinese Edition", "ISM",
            Path.Combine(scratch, "Sisters"), []))[0] == "Sisters Last Day of Summer",
            "English language-edition suffixes must be stripped before search.");
        // Use the writable workspace volume. On an installation with a separate D:
        // cache, the check must never use the real shared cache.
        var data = Settings.DataDirectory;
        var defaults = Settings.Load();
        Require(Metadata.EnabledProviders(defaults).SequenceEqual(Metadata.Sources.Where(source => source != Metadata.TouchGalSource)) &&
            !defaults.MixMetadataSources,
            "Older settings must start with all sources enabled and sequential search.");
        using var touchGal = JsonDocument.Parse("""
            {"uniqueId":"606b995f","name":"Clover Day's","aliases":["幸运草的约定"],
             "introduction":"<b>公开简介</b>","bannerUrl":"https://img.touchgalstatic.org/cover.avif","type":["ADV"]}
            """);
        var touchGalEntry = Metadata.ParseTouchGalEntry(touchGal.RootElement, "606b995f")?.Data;
        Require(touchGalEntry is { Title: "幸运草的约定", Description: "公开简介", Genre: "ADV" } &&
            touchGalEntry.Page == "https://www.touchgal.ink/606b995f" &&
            Metadata.ParseTouchGalEntry(touchGal.RootElement, "mismatch") is null,
            $"TouchGal details must validate IDs and map documented fields. Received {touchGalEntry}.");
        byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 2, 88, 0, 0, 3, 132];
        Require(ArtworkDimensions.Portrait(png) == true, "Portrait sizing must use the actual PNG dimensions.");
        png[18] = 4;
        Require(ArtworkDimensions.Portrait(png) == false, "Landscape sizing must use the actual PNG dimensions.");
        var changed = defaults with { EnabledMetadataSources = ["月幕Galgame", "VNDB", "Steam"],
            MetadataProviderOrder = ["Steam", "月幕Galgame", "VNDB"], MixMetadataSources = true };
        Require(Metadata.EnabledProviders(changed).SequenceEqual(["Steam", "月幕Galgame", "VNDB"]),
            "Enabled sources must follow the saved card order.");
        var root = Metadata.DirectoryPath;
        if (!GameSource.Within(root, scratch)) return;
        var first = new Game("缓存样例", "fixture", Path.Combine(scratch, "GameA"), []);
        var second = new Game("对照样例", "fixture", Path.Combine(scratch, "GameB"), []);
        var legacy = Path.Combine(data, "用户数据", "作品资料", Key(first.Folder));
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "metadata.json"), """{"Title":"旧资料","Description":"","Source":"测试","Page":"","Characters":[]}""");
        var preserved = Path.Combine(scratch, "Backups");
        Directory.CreateDirectory(preserved);
        File.WriteAllText(Path.Combine(preserved, "save.zip"), "fixture");

        Require(Metadata.Read(first)?.Title == "旧资料" && !Directory.Exists(legacy) &&
            root.EndsWith(Path.Combine("UserData", "Metadata")), "Legacy metadata must migrate to the English cache path.");
        CheckArtworkOptimization(second, root);
        CheckCoverCommit(first, root);
        Metadata.SetLocked(first, true);
        Require(Metadata.IsLocked(first) && Metadata.Read(first)?.Title == "新封面", "The lock must persist alongside the work.");
        Metadata.SetLocked(first, false);
        Require(!Metadata.IsLocked(first), "Unlocking must keep metadata readable.");
        var other = Path.Combine(root, Key(second.Folder));
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "metadata.json"), "{}");
        File.WriteAllText(Path.Combine(other, "keep.txt"), "unrelated");
        Require(Metadata.DeleteUnmatched() == 1 && !File.Exists(Path.Combine(other, "metadata.json")) &&
            File.Exists(Path.Combine(other, "keep.txt")) && Metadata.Read(first) is not null,
            "Unmatched cleanup must preserve a valid work and unrelated files.");
        File.WriteAllText(Path.Combine(other, "metadata.json"), "{}");
        Metadata.DeleteGame(first.Folder);
        Require(Metadata.Read(first) is null && File.Exists(Path.Combine(other, "metadata.json")),
            "Deleting one game must preserve the other game's cache.");
        Metadata.DeleteAll();
        Require(!File.Exists(Path.Combine(other, "metadata.json")) && File.Exists(Path.Combine(other, "keep.txt")) &&
            File.Exists(Path.Combine(preserved, "save.zip")), "Clearing metadata must preserve unrelated files and backups.");
        Console.WriteLine("Metadata migration, lock, single deletion and cache clear passed.");
    }

    private static void CheckCoverCommit(Game game, string root)
    {
        var folder = Path.Combine(root, Key(game.Folder));
        var cover = new string('A', 64) + ".png";
        File.WriteAllBytes(Path.Combine(folder, cover), [137, 80, 78, 71, 13, 10, 26, 10]);
        var previous = new GameMetadata("旧资料", "", "测试", "", cover, []) { ArtworkVersion = 1 };
        File.WriteAllText(Path.Combine(folder, "metadata.json"), JsonSerializer.Serialize(previous));
        using var cancel = new CancellationTokenSource();
        var notified = false;
        var observer = new InlineProgress<GameMetadata>(snapshot =>
        {
            Require(snapshot.CardCover == cover && !snapshot.ArtworkComplete && Metadata.ImagePath(game, cover) is not null,
                "Cover notification must expose the local image before optional artwork is complete.");
            Require(Metadata.Read(game)?.Title == "新封面", "The cover notification must follow the cache write.");
            notified = true;
            cancel.Cancel();
        });
        var updated = previous with { Title = "新封面", Cover = null };
        try { Metadata.Save(game, updated, cancel.Token, coverReady: observer).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Require(notified && Metadata.Read(game) is { CardCover: not null, PendingArtwork: true },
            "Cancelling the remaining assets must retain the visible cover and mark the work for retry.");
        var finished = Metadata.Save(game, updated, CancellationToken.None).GetAwaiter().GetResult();
        Require(finished.ArtworkComplete && finished.CardCover == cover, "Finishing the job must retain the displayed cover.");
        var replacement = Metadata.Save(game, updated with { Title = "已替换", Page = "https://example.test/2" },
            CancellationToken.None, replace: true).GetAwaiter().GetResult();
        Require(replacement.Title == "已替换" && !File.Exists(Path.Combine(folder, cover)),
            "A committed replacement must remove the previous work's unreferenced cover.");
        File.WriteAllText(Path.Combine(folder, "metadata.json"), JsonSerializer.Serialize(finished));
    }

    private static void CheckArtworkOptimization(Game game, string root)
    {
        var folder = Path.Combine(root, Key(game.Folder));
        Directory.CreateDirectory(folder);
        var portrait = new string('B', 64) + ".png";
        using var original = new SKBitmap(1200, 1800);
        original.Erase(SKColors.CornflowerBlue);
        using var encoded = original.Encode(SKEncodedImageFormat.Png, 100);
        var oldPath = Path.Combine(folder, portrait);
        File.WriteAllBytes(oldPath, encoded.ToArray());
        var work = new GameMetadata("离线样例", "原简介", "测试", "https://example.test/1", portrait, []);
        File.WriteAllText(Path.Combine(folder, "metadata.json"), JsonSerializer.Serialize(work));
        var updated = Metadata.OptimizeCachedArtwork(game, CancellationToken.None).GetAwaiter().GetResult();
        var path = Metadata.ImagePath(game, updated?.Cover);
        Require(path is not null && path.EndsWith(".webp") && ArtworkEncoding.IsWebp(File.ReadAllBytes(path)) &&
            !File.Exists(oldPath) && Metadata.Read(game)?.Description == work.Description,
            "Local conversion must update cache references and keep metadata fields without fetching.");
        var decoded = ArtworkEncoding.ReadWebpPixels(path!, 800, CancellationToken.None).GetAwaiter().GetResult();
        Require(decoded is { Width: 533, Height: 800 }, "WebP fallback must decode a resized portrait without the system codec.");
        Require(Metadata.OptimizeCachedArtwork(game, CancellationToken.None).GetAwaiter().GetResult() is null,
            "An already converted cache must not be encoded again.");
        var cover = Metadata.ImportCustomCover(game, path!, CancellationToken.None).GetAwaiter().GetResult();
        var customPath = Metadata.ImagePath(game, cover);
        Require(customPath is not null && customPath.EndsWith(".webp") &&
            Metadata.HomeImagePath(game, work with { Cover = cover, Banner = new string('C', 64) + ".webp" }) == customPath,
            "A valid local portrait must cover the homepage when the banner is missing.");
        var edits = new GameCustomization("修订名称", "", cover);
        var settings = Settings.Load() with { Members = [new(game.Folder, game.Title, game.Engine)] };
        var launcher = Path.Combine(game.Folder, "test.exe");
        var edited = settings.CustomizeGame(game.Folder, edits, launcher);
        var roundTrip = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(edited))!;
        Require(roundTrip.CustomizationFor(game.Folder.ToLowerInvariant()) == edits &&
            roundTrip.EntryFor(game.Folder)?.Launcher == launcher, "Local edits and launcher must persist together.");
        Metadata.DeleteCustomArtwork(game.Folder, cover);
        Require(!File.Exists(customPath) && File.Exists(path), "Deleting a custom cover must preserve source artwork.");
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static string Key(string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
