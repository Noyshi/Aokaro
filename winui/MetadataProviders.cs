// Copyright (c) 2026 Noyshi

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aokaro;

internal static partial class Metadata
{
    private const string YmSource = "月幕Galgame";
    private const string VnSource = "VNDB";
    private const string CnSource = "CnGal";
    private const string YmHost = "https://www.ymgal.games";
    private const string CnHost = "https://www.cngal.org";
    private const string CnApi = "https://api.cngal.org";
    private static readonly SemaphoreSlim YmTokenGate = new(1, 1);
    private static string? ymToken;
    private static DateTimeOffset ymExpiry;
    private static DateTimeOffset ymRetryAfter;

    private static bool Matches(string title, IEnumerable<string> names)
    {
        var key = MatchKey(title);
        return key.Length > 1 && names.Any(name => MatchKey(name) == key);
    }

    private static string MatchKey(string text) => Normalize(Regex.Replace(CleanName(text),
        @"(?<!\p{L})the(?!\p{L})", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static string FirstText(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";

    private static string? CompanyName(IEnumerable<string> values) => values.Select(Plain)
        .FirstOrDefault(value => value.Length is > 0 and <= 180);

    private static string? Url(string text) => Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && IsHttps(uri) ? uri.AbsoluteUri : null;

    private static string Id(JsonElement item, string key)
    {
        var value = Item(item, key);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0
            ? id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
    }

    private static string Plain(string text)
    {
        if (text.Length > 24000) text = text[..24000];
        text = Regex.Replace(text, @"!?\[([^\]\r\n]*)\]\([^\r\n)]*\)|<[^>]*>", "$1");
        text = Regex.Replace(text, @"\[/?(?:url|spoiler|b|i)(?:=[^\]]*)?\]", "", RegexOptions.IgnoreCase);
        return Simplify(WebUtility.HtmlDecode(text)).Trim();
    }

    private static GameMetadata Combine(Entry[] entries)
    {
        var primary = entries[0];
        var names = primary.Aliases.Append(primary.Data.Title).Select(MatchKey).Where(key => key.Length > 1).ToHashSet();
        var compatible = entries.Where(entry => entry == primary ||
            entry.Aliases.Append(entry.Data.Title).Select(MatchKey).Any(names.Contains)).Select(entry => entry.Data).ToArray();
        var preferred = primary.Data;
        var description = compatible.FirstOrDefault(item => item.Source == YmSource && item.Description.Length > 0)
            ?? compatible.FirstOrDefault(item => item.Source == CnSource && item.Description.Length > 0)
            ?? compatible.FirstOrDefault(item => item.Description.Length > 0);
        var covers = compatible.Where(item => item.Cover is not null)
            .OrderByDescending(item => item.PortraitCover).DistinctBy(item => item.Cover).ToArray();
        var cover = preferred.Source == KunSource && preferred.Cover is not null ? preferred : covers.FirstOrDefault();
        var banners = compatible.Where(item => item.Banner is not null).ToArray();
        var characters = new List<CharacterMetadata>();
        foreach (var character in compatible.SelectMany(item => item.Characters))
        {
            var index = characters.FindIndex(existing =>
                Matches(character.Name, [existing.Name, existing.OriginalName ?? ""]) ||
                Matches(character.OriginalName ?? "", [existing.Name, existing.OriginalName ?? ""]));
            if (index < 0) characters.Add(character);
            else
            {
                var existing = characters[index];
                characters[index] = existing with
                {
                    Description = FirstText(existing.Description, character.Description),
                    Image = existing.Image ?? character.Image,
                };
            }
        }
        return preferred with
        {
            Title = compatible.Select(item => item.ChineseTitle).FirstOrDefault(title => !string.IsNullOrWhiteSpace(title))
                ?? preferred.Title,
            Description = description?.Description ?? "",
            DescriptionSource = description is not null && description.Source != preferred.Source ? description.Source : null,
            Publisher = compatible.Select(item => item.Publisher).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
            Cover = cover?.Cover,
            CoverSource = cover is not null && cover.Source != preferred.Source ? cover.Source : null,
            PortraitCover = cover?.PortraitCover == true,
            CoverAlternatives = covers.Where(item => item.Cover != cover?.Cover)
                .Select(item => (Url: item.Cover!, item.Source, Portrait: item.PortraitCover))
                .Concat(covers.SelectMany(item => item.CoverAlternatives)).Where(item => item.Url != cover?.Cover)
                .OrderByDescending(item => item.Portrait).DistinctBy(item => item.Url).ToArray(),
            Banner = banners.FirstOrDefault()?.Banner,
            IsNsfw = compatible.Any(item => item.IsNsfw),
            Genre = compatible.Select(item => item.Genre).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
            BannerAlternatives = banners.Skip(1).Select(item => item.Banner!)
                .Concat(banners.SelectMany(item => item.BannerAlternatives)).Distinct().Take(4).ToArray(),
            Characters = characters.Take(8).ToArray(),
        };
    }

    private static async Task<JsonElement> RequestJson(Uri uri, CancellationToken token, HttpRequestMessage? request = null)
    {
        using var json = JsonDocument.Parse(await Download(uri, 4 << 20, token, message: request).ConfigureAwait(false));
        return json.RootElement.Clone();
    }

    private static async Task<JsonElement> YmRequest(string resource, CancellationToken token)
    {
        string access;
        await YmTokenGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (now < ymRetryAfter) return default;
            if (ymToken is null || now >= ymExpiry)
            {
                // Public client credentials published in the YMgal developer documentation.
                var endpoint = new Uri(YmHost + "/oauth/token?grant_type=client_credentials&client_id=ymgal&client_secret=luna0327&scope=public");
                var result = await RequestJson(endpoint, token).ConfigureAwait(false);
                ymToken = Text(result, "access_token");
                if (ymToken.Length == 0) return default;
                var expiry = Item(result, "expires_in");
                ymExpiry = now.AddSeconds(expiry.ValueKind == JsonValueKind.Number && expiry.TryGetInt32(out var seconds)
                    ? Math.Clamp(seconds - 60, 30, 3600) : 3300);
            }
            access = ymToken;
        }
        finally { YmTokenGate.Release(); }
        var uri = new Uri(YmHost + resource);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        request.Headers.Accept.ParseAdd("application/json;charset=utf-8");
        request.Headers.Add("version", "1");
        try
        {
            var result = await RequestJson(uri, token, request).ConfigureAwait(false);
            if (Id(result, "code") == "429") ymRetryAfter = DateTimeOffset.UtcNow.AddMinutes(1);
            return Item(result, "success").ValueKind == JsonValueKind.True ? Item(result, "data") : default;
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
        {
            if (error.StatusCode == HttpStatusCode.Unauthorized) ymExpiry = DateTimeOffset.MinValue;
            ymRetryAfter = DateTimeOffset.UtcNow.AddMinutes(1);
            return default;
        }
    }

    private static async Task<Entry?> FindYm(string[] titles, CancellationToken token)
    {
        foreach (var title in titles.Where(title => title.Length < 96))
        {
            var data = await YmRequest("/open/archive/search-game?mode=list&pageNum=1&pageSize=10&keyword=" +
                Uri.EscapeDataString(title), token).ConfigureAwait(false);
            var matches = Array(Item(data, "result")).Where(row => Matches(title, YmNames(row))).Take(2).ToArray();
            if (matches.Length > 1) return null;
            if (matches.Length == 1 && Id(matches[0], "id") is { Length: > 0 } id)
                return await YmDetails(id, token).ConfigureAwait(false);
        }
        return null;
    }

    private static IEnumerable<string> YmNames(JsonElement value) =>
        new[] { Text(value, "name"), Text(value, "chineseName") }
            .Concat(Array(Item(value, "extensionName")).Select(item => Text(item, "name")));

    private static async Task<Entry?> YmDetails(string id, CancellationToken token)
    {
        var data = await YmRequest("/open/archive?gid=" + id, token).ConfigureAwait(false);
        var game = Item(data, "game");
        var title = FirstText(Text(game, "chineseName"), Text(game, "name"));
        if (title.Length == 0) return null;
        var mapping = Item(data, "cidMapping");
        var characters = new List<CharacterMetadata>();
        if (mapping.ValueKind == JsonValueKind.Object)
        {
            var roster = mapping.EnumerateObject().Select(row => row.Value).Take(6);
            foreach (var row in roster)
            {
                var cid = Id(row, "cid");
                var details = default(JsonElement);
                if (cid.Length > 0)
                {
                    try { details = Item(await YmRequest("/open/archive?cid=" + cid, token).ConfigureAwait(false), "character"); }
                    catch (Exception error) when (error is HttpRequestException or IOException or JsonException ||
                        error is OperationCanceledException && !token.IsCancellationRequested) { }
                }
                var name = FirstText(Text(details, "chineseName"), Text(details, "name"), Text(row, "name"));
                if (name.Length > 0) characters.Add(new(Simplify(name), Plain(Text(details, "introduction")),
                    Url(FirstText(Text(details, "mainImg"), Text(row, "mainImg"))))
                    { OriginalName = FirstText(Text(details, "name"), Text(row, "name")) });
            }
        }
        var cover = Url(Text(game, "mainImg"));
        return new(new GameMetadata(Simplify(title), Plain(Text(game, "introduction")), YmSource,
            YmHost + "/GA" + id, cover, characters.ToArray())
            { ChineseTitle = FirstText(Simplify(Text(game, "chineseName"))),
                IsNsfw = Item(game, "restricted").ValueKind == JsonValueKind.True }, YmNames(game).ToArray());
    }

    private static async Task<JsonElement> VnQuery(string endpoint, object filter, string fields, CancellationToken token)
    {
        var uri = new Uri("https://api.vndb.org/kana/" + endpoint);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { filters = filter, fields, results = 12 }),
                Encoding.UTF8, "application/json"),
        };
        return Item(await RequestJson(uri, token, request).ConfigureAwait(false), "results");
    }

    private static IEnumerable<string> VnNames(JsonElement row) =>
        new[] { Text(row, "title"), Text(row, "alttitle") }.Concat(Values(Item(row, "aliases")))
            .Concat(Array(Item(row, "titles")).SelectMany(item => new[] { Text(item, "title"), Text(item, "latin") }));

    private static async Task<Entry?> FindVn(string[] titles, CancellationToken token, string? knownId = null)
    {
        foreach (var title in knownId is null ? titles : [knownId])
        {
            var rows = await VnQuery("vn", new[] { knownId is null ? "search" : "id", "=", title },
                "id,title,alttitle,aliases,titles.lang,titles.title,titles.latin,description,image.url,image.dims,developers.name", token).ConfigureAwait(false);
            var matches = Array(rows).Where(row => knownId is not null || Matches(title, VnNames(row)))
                .Take(2).ToArray();
            if (matches.Length > 1) return null;
            if (matches.Length == 0) continue;
            var game = matches[0];
            var id = Text(game, "id");
            if (!Regex.IsMatch(id, @"^v\d+$")) continue;
            var chinese = Array(Item(game, "titles")).FirstOrDefault(row => Text(row, "lang").StartsWith("zh", StringComparison.Ordinal));
            var characters = default(JsonElement);
            try
            {
                characters = await VnQuery("character", new object[] { "vn", "=", new[] { "id", "=", id } },
                    "name,original,description,image.url,vns.id,vns.role", token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException ||
                error is OperationCanceledException && !token.IsCancellationRequested) { }
            var roster = Array(characters).OrderBy(row => Array(Item(row, "vns"))
                .Any(vn => Text(vn, "id") == id && Text(vn, "role") == "main") ? 0 : 1)
                .Select(row => new CharacterMetadata(FirstText(Text(row, "original"), Text(row, "name")),
                    Plain(Text(row, "description")), Url(Text(Item(row, "image"), "url")))
                    { OriginalName = Text(row, "name") })
                .Where(row => row.Name.Length > 0).Take(6).ToArray();
            var image = Item(game, "image");
            var dims = Array(Item(image, "dims")).Select(value => value.TryGetInt32(out var n) ? n : 0).ToArray();
            return new(new GameMetadata(Simplify(FirstText(Text(chinese, "title"), Text(game, "alttitle"), Text(game, "title"))),
                Plain(Text(game, "description")), VnSource, "https://vndb.org/" + id, Url(Text(image, "url")), roster)
                { PortraitCover = dims is [var width, var height] && height > width,
                    Publisher = CompanyName(Array(Item(game, "developers")).Select(company => Text(company, "name"))),
                    ChineseTitle = Simplify(Text(chinese, "title")) }, VnNames(game).ToArray());
        }
        return null;
    }

    private static async Task<Entry?> FindCn(string[] titles, CancellationToken token)
    {
        foreach (var title in titles)
        {
            var result = await RequestJson(new Uri(CnApi + "/api/home/Search?Types=Game&Page=1&Text=" +
                Uri.EscapeDataString(title)), token).ConfigureAwait(false);
            var rows = Array(Item(Item(result, "pagedResultDto"), "data")).Select(row => Item(row, "entry"));
            var matches = rows.Where(row => Text(row, "type") == "Game" && Matches(title, [Text(row, "name")]))
                .Take(2).ToArray();
            if (matches.Length > 1) return null;
            if (matches.Length == 1 && Id(matches[0], "id") is { Length: > 0 } id)
                return await CnDetails(id, token).ConfigureAwait(false);
        }
        return null;
    }

    private static async Task<Entry?> CnDetails(string id, CancellationToken token)
    {
        var row = await RequestJson(new Uri(CnApi + "/api/entries/GetEntryView/" + id + "?renderMarkdown=false"), token).ConfigureAwait(false);
        var name = Text(row, "name");
        if (name.Length == 0 || Text(row, "type") != "Game") return null;
        var description = Plain(FirstText(Text(row, "briefIntroduction"), Text(row, "mainPage")));
        return new(new GameMetadata(Simplify(name), description, CnSource, CnHost + "/entries/index/" + id, null, [])
            { ChineseTitle = Simplify(name) },
            [name, Text(row, "anotherName"), Text(row, "uniqueName")]);
    }
}
