// Copyright (c) 2026 Noyshi

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Aokaro;

internal static partial class Metadata
{
    internal const string TouchGalSource = "TouchGal";
    private const string TouchGalSite = "https://www.touchgal.ink";
    private const string TouchGalApi = "https://developer.touchgal.com/api/v1/";
    private static volatile string? touchGalToken;
    private static long touchGalRetryAt;

    internal static bool TouchGalConfigured => touchGalToken is not null;
    internal static bool ValidTouchGalToken(string token) => token.Length is > 10 and <= 512 &&
        token.StartsWith("tgal_live_", StringComparison.Ordinal) &&
        token.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');

    internal static void SetTouchGalToken(string? token)
    {
        touchGalToken = token;
        Interlocked.Exchange(ref touchGalRetryAt, 0);
    }

    private static bool TouchGalId(string id) => id.Length == 8 && id.All(char.IsAsciiLetterOrDigit);

    internal static async Task VerifyTouchGalToken(string token, CancellationToken cancellation)
    {
        if (!ValidTouchGalToken(token)) throw new ArgumentException("请输入完整的 TouchGal API Token。");
        if (Text(await TouchGalRequest("me", token, cancellation).ConfigureAwait(false), "applicationStatus") != "approved")
            throw new IOException("TouchGal 尚未批准此 Token 对应的应用。");
    }

    private static async Task<JsonElement> TouchGalRequest(string resource, string token, CancellationToken cancellation)
    {
        var uri = new Uri(TouchGalApi + resource);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await RequestJson(uri, cancellation, request).ConfigureAwait(false);
        if (Item(response, "success").ValueKind != JsonValueKind.True)
            throw new IOException("TouchGal 未返回有效元数据。");
        return Item(response, "data");
    }

    private static async Task<JsonElement> TouchGalLookup(string resource, CancellationToken cancellation)
    {
        var token = touchGalToken ?? throw new IOException("请在设置中配置 TouchGal API Token。");
        if (Environment.TickCount64 < Interlocked.Read(ref touchGalRetryAt))
            throw new IOException("TouchGal 请求暂时受限，请稍后再试。");
        try { return await TouchGalRequest(resource, token, cancellation).ConfigureAwait(false); }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
        {
            if (token == touchGalToken) Interlocked.Exchange(ref touchGalRetryAt, Environment.TickCount64 + 60_000);
            throw new IOException(error.StatusCode == HttpStatusCode.Unauthorized ?
                "TouchGal Token 无效，请在设置中重新验证。" : "TouchGal 请求暂时受限，请稍后再试。", error);
        }
    }

    private static async Task<Entry?> FindTouchGal(string[] titles, CancellationToken cancellation)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var title in titles)
        {
            if (title.EnumerateRunes().Count() is < 3 or > 100) continue;
            var result = await TouchGalLookup("games/search?limit=6&allowNsfw=true&keyword=" +
                Uri.EscapeDataString(title), cancellation).ConfigureAwait(false);
            var candidates = Array(Item(result, "items")).ToArray();
            var exact = candidates.Where(row => titles.Any(term => Matches(term, [Text(row, "name")]))).ToArray();
            var ids = (exact.Length > 0 ? exact : candidates).Select(row => Text(row, "uniqueId"))
                .Where(id => TouchGalId(id) && seen.Add(id)).Take(3).ToArray();
            var entries = await Task.WhenAll(ids.Select(id => TouchGalDetails(id, cancellation))).ConfigureAwait(false);
            var matches = entries.OfType<Entry>().Where(entry => titles.Any(term => Matches(term, entry.Aliases))).ToArray();
            if (matches.Length == 1) return matches[0];
            if (matches.Length > 1) return null;
        }
        return null;
    }

    private static async Task<Entry?> TouchGalDetails(string id, CancellationToken cancellation)
    {
        if (!TouchGalId(id)) return null;
        try
        {
            return ParseTouchGalEntry(await TouchGalLookup("games/" + id + "?allowNsfw=true", cancellation)
                .ConfigureAwait(false), id);
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    internal static Entry? ParseTouchGalEntry(JsonElement data, string id)
    {
        var name = Plain(Text(data, "name"));
        if (!TouchGalId(id) || Text(data, "uniqueId") != id || name.Length == 0) return null;
        var aliases = Values(Item(data, "aliases")).Select(Plain).Prepend(name)
            .Where(value => value.Length > 0).Distinct().ToArray();
        var chinese = aliases.FirstOrDefault(value => value.Any(ch => ch is >= '\u3400' and <= '\u9fff') &&
            !value.Any(ch => ch is >= '\u3040' and <= '\u30ff'));
        var image = Url(Text(data, "bannerUrl"));
        return new(new GameMetadata(chinese ?? name, Plain(Text(data, "introduction")), TouchGalSource,
            TouchGalSite + "/" + id, image, [])
        {
            ChineseTitle = chinese,
            Publisher = CompanyName(Array(Item(data, "companies")).Select(company => Text(company, "name"))),
            Banner = image,
            Genre = Values(Item(data, "type")).Select(Plain).FirstOrDefault(label => label.Length is > 0 and <= 10),
        }, aliases);
    }
}
