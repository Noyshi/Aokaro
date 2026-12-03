// Copyright (c) 2026 Noyshi

using System.Net;
using System.Text;
using System.Text.Json;

namespace Aokaro;

internal static partial class Metadata
{
    private static async Task<Entry?> InariEntry(string id, CancellationToken token)
    {
        if (!long.TryParse(id, out long number) || number <= 0) return null;
        var endpoint = new Uri("https://api.gscsm.com.cname1541.yjs-cdn.com/api/pages/detail");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { id = number, nsfw = "0", include_hidden_intro = 0, fresh = 0 }),
                Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-nsfw-enabled", "0");
        var response = await RequestJson(endpoint, token, request).ConfigureAwait(false);
        if (Text(response, "code") == "NSFW_DISABLED") throw new HttpRequestException("稻荷 GAL 未公开此条目。", null, HttpStatusCode.Forbidden);
        var data = Item(response, "data");
        var article = Item(data, "article");
        var chinese = Text(article, "title_cn");
        var original = Text(article, "title_jp");
        var title = Plain(FirstText(chinese, original));
        if (title.Length == 0 || Id(article, "id") != id) return null;
        var characters = Array(Item(data, "characters")).Where(row => Text(row, "spoiler") is "" or "none")
            .Take(6).Select(row => new CharacterMetadata(Plain(FirstText(Text(row, "translatedName"), Text(row, "originalName"))),
                Plain(Text(row, "description")), Url(Text(row, "imagePath"))) { OriginalName = Text(row, "originalName") })
            .Where(row => row.Name.Length > 0).ToArray();
        var work = new GameMetadata(title, Plain(Text(article, "content")), LegacySources[0], Inari + "/detail/" + id,
            Url(Text(article, "cover_url")), characters)
        { ChineseTitle = chinese.Length > 0 ? Plain(chinese) : null,
            IsNsfw = Item(article, "nsfw").ValueKind == JsonValueKind.True };
        return new(work, [chinese, original]);
    }
}
