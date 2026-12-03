// Copyright (c) 2026 Noyshi

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aokaro;

internal static partial class Metadata
{
    internal sealed record Entry(GameMetadata Data, string[] Aliases);
    internal const string KunSource = "鲲 Galgame";
    private static readonly string[] LegacySources = ["稻荷GAL", KunSource];
    internal const string SteamSource = "Steam";
    internal static readonly string[] Sources = [YmSource, VnSource, CnSource, .. LegacySources, SteamSource, TouchGalSource];
    internal static int AvailableProviderCount => Sources.Length - (TouchGalConfigured ? 0 : 1);
    private const string Inari = "https://inarigal.com";
    private const string Kun = "https://www.kungal.com";
    private static readonly Regex LinkedGame = new("""href\s*=\s*["'](?<url>(?:https://[^/"']+)?/(?:detail|galgame)/[0-9]+)/?["']""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex JsonLd = new("""<script\b[^>]*\btype=["']application/ld\+json["'][^>]*>(?<json>.*?)</script>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    internal static string[] OrderedProviders(Settings settings) =>
        (settings.MetadataProviderOrder ?? []).Concat(Sources).Where(Sources.Contains).Distinct().ToArray();

    internal static string[] EnabledProviders(Settings settings)
    {
        var enabled = settings.EnabledMetadataSources;
        bool enableNewSteam = settings.MetadataProviderOrder is null &&
            Sources.Where(source => source is not (SteamSource or TouchGalSource)).All(source => enabled?.Contains(source) == true);
        return OrderedProviders(settings).Where(source => (source != TouchGalSource || TouchGalConfigured) &&
            (enabled is null || enabled.Contains(source) || source == SteamSource && enableNewSteam)).ToArray();
    }

    internal static async Task<GameMetadata?> Find(Game game, string[] order, CancellationToken cancellation,
        IProgress<MetadataProgress>? progress = null, bool mix = false)
    {
        var titles = Titles(game);
        var enabled = order.Where(source => Sources.Contains(source) && (source != TouchGalSource || TouchGalConfigured))
            .Distinct().ToArray();
        Task<Entry?> Lookup(string source, string[] terms) => TryProvider(token => source switch
        {
            YmSource => FindYm(terms, token),
            VnSource => FindVn(terms, token),
            CnSource => FindCn(terms, token),
            SteamSource => FindSteam(game.SteamAppId, terms, token),
            TouchGalSource => FindTouchGal(terms, token),
            _ => FindLegacy(game, source, terms, token),
        }, cancellation);

        var entries = new List<Entry>();
        if (mix && enabled.Length == AvailableProviderCount)
        {
            progress?.Report(new($"正在检索 {enabled.Length} 个来源", 0, 0));
            entries.AddRange((await Task.WhenAll(enabled.Select(source => Lookup(source, titles))).ConfigureAwait(false)).OfType<Entry>());
        }
        else
        {
            foreach (var source in enabled)
            {
                progress?.Report(new("正在检索 " + source, 0, 0));
                if (await Lookup(source, titles).ConfigureAwait(false) is not { } hit) continue;
                entries.Add(hit);
                break;
            }
        }
        if (entries.Count == 0) return null;

        var primary = entries[0];
        var confirmedTitles = new[] { primary.Data.ChineseTitle ?? "", primary.Data.Title }
            .Concat(primary.Aliases).Where(title => Normalize(title).Length > 1 && title.Length <= 100)
            .DistinctBy(Normalize).Take(3).ToArray();
        bool hasPortrait = entries.Any(entry => entry.Data.PortraitCover ||
            entry.Data.CoverAlternatives.Any(cover => cover.Portrait));
        var missing = enabled.Where(source => (source != SteamSource || game.SteamAppId is not null) &&
            (source != VnSource || !hasPortrait) &&
            !entries.Any(entry => entry.Data.Source == source)).ToArray();
        if (missing.Length > 0 && confirmedTitles.Length > 0)
        {
            progress?.Report(new("按已确认的作品名补查元数据", 0, 0));
            entries.AddRange((await Task.WhenAll(missing.Select(source => Lookup(source, confirmedTitles)))
                .ConfigureAwait(false)).OfType<Entry>());
        }
        return Combine(entries.ToArray());
    }

    private static async Task<Entry?> TryProvider(Func<CancellationToken, Task<Entry?>> lookup, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try { return await lookup(deadline.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or FormatException or InvalidOperationException ||
            error is OperationCanceledException && !cancellation.IsCancellationRequested) { return null; }
    }

    private static async Task<Entry?> FindLegacy(Game game, string source, string[] titles, CancellationToken cancellation)
    {
        if (source == KunSource && Library.MetadataId(game, source) is { } id &&
            await TryProvider(token => KunEntry(id, token), cancellation).ConfigureAwait(false) is { } known)
            return known;
        var terms = titles.Concat(titles.Select(title => title.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(words => words.Length >= 4 && words[0].Length >= 4).Select(words => words[0])).DistinctBy(Normalize);
        var inspected = new Dictionary<Uri, Entry?>();
        foreach (var term in terms)
        {
            var links = await Search(source, term, titles, cancellation).ConfigureAwait(false);
            var newLinks = links.Where(uri => !inspected.ContainsKey(uri)).ToArray();
            var entries = await Task.WhenAll(newLinks.Select(uri =>
                TryProvider(token => GetEntry(uri, token), cancellation))).ConfigureAwait(false);
            for (int index = 0; index < newLinks.Length; index++)
                inspected[newLinks[index]] = entries[index];
            var matches = inspected.Values.OfType<Entry>().Where(entry =>
                titles.Any(title => Matches(title, entry.Aliases.Prepend(entry.Data.Title)))).Take(2).ToArray();
            if (matches.Length == 1) return matches[0];
            if (matches.Length > 1) return null;
        }
        return null;
    }

    internal static Task<GameMetadata> FromSourceId(string source, string id, CancellationToken cancellation)
    {
        if (source == TouchGalSource)
        {
            if (!TouchGalId(id.Trim())) throw new IOException("请输入 TouchGal 的 8 位作品编号。");
            return FromPage(TouchGalSite + "/" + id.Trim(), cancellation);
        }
        if (!Regex.IsMatch(id.Trim(), @"^[0-9]{1,19}$") || !ulong.TryParse(id.Trim(), out ulong number) || number == 0)
            throw new IOException("请输入作品编号，只填数字。");
        var url = source switch
        {
            YmSource => YmHost + "/GA",
            VnSource => "https://vndb.org/v",
            CnSource => CnHost + "/entries/index/",
            SteamSource => "https://store.steampowered.com/app/",
            KunSource => Kun + "/galgame/",
            _ when source == LegacySources[0] => Inari + "/detail/",
            _ => throw new IOException("请选择有效的元数据来源。"),
        };
        return FromPage(url + number.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellation);
    }

    internal static async Task<GameMetadata> FromPage(string text, CancellationToken cancellation)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || !IsHttps(uri))
            throw new IOException("请输入受支持的作品详情链接。");
        var path = uri.AbsolutePath.TrimEnd('/');
        if (uri.Host is "www.touchgal.ink" or "touchgal.ink" && path.Length == 9 && TouchGalId(path[1..]))
            return (await TouchGalDetails(path[1..], cancellation).ConfigureAwait(false))?.Data
                ?? throw new IOException("TouchGal 未找到该作品。");
        if (uri.Host == "store.steampowered.com" && Regex.Match(path, @"^/app/(\d+)(?:/[^/]+)?$") is { Success: true } steam)
            return (await SteamDetails(steam.Groups[1].Value, [], cancellation).ConfigureAwait(false))?.Data
                ?? throw new IOException("Steam 商店未返回元数据。");
        if ((uri.Host is "www.ymgal.games" or "ymgal.games") && Regex.Match(path, @"^/ga(\d+)$", RegexOptions.IgnoreCase) is { Success: true } ym)
            return (await YmDetails(ym.Groups[1].Value, cancellation).ConfigureAwait(false))?.Data
                ?? throw new IOException("月幕未返回元数据。");
        if (uri.Host == "vndb.org" && Regex.IsMatch(path, @"^/v\d+$"))
            return (await FindVn([], cancellation, path[1..]).ConfigureAwait(false))?.Data
                ?? throw new IOException("VNDB 未返回元数据。");
        if ((uri.Host is "www.cngal.org" or "cngal.org") && Regex.Match(path, @"^/entries/index/(\d+)$", RegexOptions.IgnoreCase) is { Success: true } cn)
            return (await CnDetails(cn.Groups[1].Value, cancellation).ConfigureAwait(false))?.Data
                ?? throw new IOException("CnGal 未返回元数据。");
        if (SourceIndex(uri) < 0) throw new IOException("请输入受支持的作品详情链接。");
        Entry? entry;
        try { entry = await GetEntry(uri, cancellation).ConfigureAwait(false); }
        catch (HttpRequestException error) when (SourceIndex(uri) == 0 &&
            error.StatusCode == HttpStatusCode.Forbidden &&
            Library.RelatedMetadataId(LegacySources[0], path.Split('/').Last(), KunSource) is { } equivalent)
        {
            entry = await KunEntry(equivalent, cancellation).ConfigureAwait(false);
        }
        return entry is null ? throw new IOException("来源未返回该编号的可读元数据。")
            : entry.Data;
    }

    private static async Task<Uri[]> Search(string source, string query, string[] titles, CancellationToken cancellation)
    {
        var keyword = Uri.EscapeDataString(query);
        if (source == KunSource)
        {
            return await SearchKun(keyword, titles, cancellation).ConfigureAwait(false);
        }
        var page = await DownloadText(new Uri(Inari + "/?search=" + keyword), cancellation).ConfigureAwait(false);
        return LinkedGame.Matches(page).Select(match => new Uri(new Uri(Inari), match.Groups["url"].Value))
            .Where(uri => SourceIndex(uri) == 0).Distinct().Take(8).ToArray();
    }

    private static async Task<Uri[]> SearchKun(string keyword, string[] titles, CancellationToken cancellation)
    {
        // Match the public work catalogue. Artwork is filtered independently in KunEntry.
        var result = await KunRequest("/api/v1/search/works?q=" + keyword + "&limit=8&include_nsfw=true", cancellation).ConfigureAwait(false);
        var items = Array(Item(result, "items")).ToArray();
        var exact = items.Where(item => titles.Any(title => Matches(title, KunNames(item)))).ToArray();
        return (exact.Length == 0 ? items : exact).Select(item => Text(item, "id"))
            .Where(id => Regex.IsMatch(id, @"^\d+$")).Distinct().Select(id => new Uri($"{Kun}/galgame/{id}")).ToArray();
    }

    private static async Task<Entry?> GetEntry(Uri uri, CancellationToken cancellation)
    {
        var index = SourceIndex(uri);
        if (index < 0) return null;
        if (index == 1) return await KunEntry(uri.AbsolutePath.TrimEnd('/').Split('/').Last(), cancellation).ConfigureAwait(false);
        try
        {
            if (await InariEntry(uri.AbsolutePath.TrimEnd('/').Split('/').Last(), cancellation).ConfigureAwait(false) is { } inari)
                return inari;
        }
        catch (Exception error) when (error is JsonException || error is HttpRequestException { StatusCode: not HttpStatusCode.Forbidden } ||
            error is OperationCanceledException && !cancellation.IsCancellationRequested) { }
        uri = new Uri(uri.GetLeftPart(UriPartial.Path));
        var html = await DownloadText(uri, cancellation).ConfigureAwait(false);
        foreach (Match match in JsonLd.Matches(html))
        {
            try
            {
                using var json = JsonDocument.Parse(match.Groups["json"].Value);
                var data = json.RootElement;
                var name = Text(data, "name");
                if (Text(data, "@type") != "VideoGame" || name.Length == 0) continue;
                return NewEntry(uri, index, name, Text(data, "description"), Text(data, "image"),
                    Values(Item(data, "alternateName")), InariCharacters(html));
            }
            catch (JsonException) { }
        }
        return null;
    }

    private static Entry NewEntry(Uri uri, int index, string name, string details, string image,
        string[] aliases, CharacterMetadata[] characters)
    {
        var title = new[] { name }.Concat(aliases).FirstOrDefault(value =>
            value.Any(ch => ch is >= '\u3400' and <= '\u9fff') &&
            !value.Any(ch => ch is >= '\u3040' and <= '\u30ff')) ?? name;
        return new Entry(new GameMetadata(Simplify(title), Simplify(details), LegacySources[index], uri.AbsoluteUri,
            image.Length == 0 ? null : image, characters), aliases.Append(name).ToArray());
    }

    private static CharacterMetadata[] InariCharacters(string html)
    {
        var sections = Regex.Split(html, """<div class="character-avatar">""");
        return sections.Skip(1).Take(5).Select(raw =>
        {
            var section = raw[..Math.Min(raw.Length, 5600)];
            string Field(string pattern) => WebUtility.HtmlDecode(Regex.Replace(
                Regex.Match(section, pattern, RegexOptions.Singleline).Groups[1].Value, "<[^>]*>", "")).Trim();
            var name = Field("""<p class="character-translated-name">(.*?)</p>""");
            if (name.Length == 0) name = Field("<h4>(.*?)</h4>");
            var image = Field("<img\\b[^>]*\\bsrc=\"([^\"]+)\"");
            var details = Field("""<p class="character-description">(.*?)</p>""");
            return new CharacterMetadata(Simplify(name), Simplify(details), image.Length == 0 ? null : image);
        }).Where(character => character.Name.Length > 0).ToArray();
    }

    private static int SourceIndex(Uri uri)
    {
        if (!IsHttps(uri)) return -1;
        var path = uri.AbsolutePath.TrimEnd('/');
        return uri.Host switch
        {
            "inarigal.com" when Regex.IsMatch(path, @"^/detail/\d+$") => 0,
            "www.kungal.com" or "kungal.com" when Regex.IsMatch(path, @"^/galgame/\d+$") => 1,
            _ => -1,
        };
    }

    private static async Task<string> DownloadText(Uri uri, CancellationToken cancellation) =>
        Encoding.UTF8.GetString(await Download(uri, 4 << 20, cancellation).ConfigureAwait(false));
    private static JsonElement Item(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) ? item : default;
    private static string Text(JsonElement value, string key) => Item(value, key) is { ValueKind: JsonValueKind.String } item
        ? item.GetString() ?? "" : "";
    private static IEnumerable<JsonElement> Array(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    private static string[] Values(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? [value.GetString() ?? ""] : Array(value).Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString() ?? "").ToArray();
}
