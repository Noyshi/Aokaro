// Copyright (c) 2026 Noyshi

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aokaro;

internal static partial class Metadata
{
    private const string SteamStore = "https://store.steampowered.com";

    private static async Task<Entry?> FindSteam(string? appId, string[] titles, CancellationToken token)
    {
        if (appId is not null) return await SteamDetails(appId, titles, token).ConfigureAwait(false);
        foreach (var title in titles)
        {
            var query = Uri.EscapeDataString(title);
            var uri = new Uri(SteamStore + "/api/storesearch/?l=english&cc=US&term=" + query);
            var response = await RequestJson(uri, token).ConfigureAwait(false);
            var matches = Array(Item(response, "items")).Where(row => Text(row, "type") == "app" &&
                Matches(title, [Text(row, "name")])).Take(2).ToArray();
            if (matches.Length > 1) return null;
            if (matches.Length == 1 && Id(matches[0], "id") is { Length: > 0 } id)
                return await SteamDetails(id, [title, Text(matches[0], "name")], token).ConfigureAwait(false);
        }
        return null;
    }

    private static async Task<Entry?> SteamDetails(string appId, string[] aliases, CancellationToken token)
    {
        if (!uint.TryParse(appId, out var id) || id == 0) return null;
        var uri = new Uri(SteamStore + "/api/appdetails?l=schinese&appids=" + id);
        var response = Item(await RequestJson(uri, token).ConfigureAwait(false), appId);
        if (Item(response, "success").ValueKind != JsonValueKind.True) return null;
        var data = Item(response, "data");
        if (Text(data, "type") != "game" || Id(data, "steam_appid") != appId) return null;
        var name = Plain(Text(data, "name"));
        if (name.Length == 0) return null;
        var description = Plain(FirstText(Text(data, "short_description"), Text(data, "about_the_game")));
        var header = Url(Text(data, "header_image"));
        Uri? portrait = null;
        Uri? mirror = null;
        if (header is not null && Uri.TryCreate(header, UriKind.Absolute, out var headerUri) &&
            headerUri.Host is "shared.akamai.steamstatic.com" or "shared.fastly.steamstatic.com")
        {
            mirror = new UriBuilder(headerUri) { Host = "shared.fastly.steamstatic.com" }.Uri;
            portrait = new Uri(mirror, "library_600x900.jpg");
        }
        var alternatives = new[] { header, mirror?.AbsoluteUri }.OfType<string>().Distinct()
            .Select(url => (url, SteamSource, false)).ToArray();
        var cover = portrait?.AbsoluteUri ?? header;
        return new(new GameMetadata(name, description, SteamSource, SteamStore + "/app/" + id, cover, [])
        {
            ChineseTitle = Regex.IsMatch(name, @"[\u3400-\u9fff]") ? name : null,
            Publisher = CompanyName(Values(Item(data, "publishers")).Concat(Values(Item(data, "developers")))),
            Genre = Array(Item(data, "genres")).Select(genre => Plain(Text(genre, "description")))
                .FirstOrDefault(label => label.Length is > 0 and <= 10),
            PortraitCover = portrait is not null,
            CoverAlternatives = alternatives,
            Banner = mirror is null ? header : new Uri(mirror, "library_hero.jpg").AbsoluteUri,
            BannerAlternatives = alternatives.Select(item => item.url).ToArray(),
        }, aliases.Append(name).Distinct().ToArray());
    }
}
