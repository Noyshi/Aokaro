// Copyright (c) 2026 Noyshi

using System.Text.Json;

namespace Aokaro;

internal static partial class Metadata
{
    private sealed record KunCover(string Url, string Slot, int Width, int Height, bool Safe);

    private static IEnumerable<string> KunNames(JsonElement row) =>
        new[] { Text(row, "display_name"), Text(row, "latin") }
            .Concat(Values(Item(row, "aliases")))
            .Concat(Item(row, "localized") is { ValueKind: JsonValueKind.Object } localized
                ? localized.EnumerateObject().Select(property => Text(property.Value, "value")) : []);

    private static string KunLocalized(JsonElement entry) => Text(Item(Item(entry, "localized"), "zh-Hans"), "value");

    private static async Task<JsonElement> KunRequest(string path, CancellationToken cancellation)
    {
        using var first = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        first.CancelAfter(TimeSpan.FromSeconds(4));
        try { return await RequestJson(new Uri(Kun + path), first.Token).ConfigureAwait(false); }
        catch (Exception error) when ((error is HttpRequestException { StatusCode: null or System.Net.HttpStatusCode.MovedPermanently } ||
            error is OperationCanceledException) && !cancellation.IsCancellationRequested)
        {
            return await RequestJson(new Uri("https://kungal.com" + path), cancellation).ConfigureAwait(false);
        }
    }

    private static async Task<Entry?> KunEntry(string id, CancellationToken cancellation)
    {
        var work = await KunRequest("/api/v1/works/" + id, cancellation).ConfigureAwait(false);
        return ParseKunEntry(work, id);
    }

    internal static Entry? ParseKunEntry(JsonElement work, string id)
    {
        var name = Text(work, "display_name");
        if (Text(work, "id") != id || name.Length == 0) return null;
        var chinese = KunLocalized(work);
        var descriptions = Array(Item(work, "intros")).ToArray();
        string Intro(string language) => Text(descriptions.FirstOrDefault(row => Text(row, "locale") == language), "value");
        var description = Plain(FirstText(Intro("zh-Hans"), Intro("zh-Hant"), Intro("en"), Intro("ja")));
        var sourceCovers = Array(Item(work, "covers"))
            .Select(item => (Slot: Text(item, "cover_slot"), Image: Item(item, "image")))
            .Where(item => item.Slot is "main" or "pkgfront" or "dig");
        static KunCover ReadCover(string slot, JsonElement image) => new(Url(Text(image, "url")) ?? "", slot,
            ImageSide(image, "width"), ImageSide(image, "height"),
            Text(image, "sexual") is not ("explicit" or "suggestive"));
        var main = ReadCover("main", Item(work, "cover"));
        if (main.Url.Length == 0) main = ReadCover("main", Item(work, "cover_sfw"));
        var covers = sourceCovers.Select(item => ReadCover(item.Slot, item.Image))
            .Where(cover => cover.Url.Length > 0).DistinctBy(cover => cover.Url).ToArray();
        var landscape = RankKunCovers(covers.Where(cover => cover.Height > 0 && cover.Width > cover.Height))
            .Append(main).Where(cover => cover.Url.Length > 0 && cover.Height > 0 && cover.Width > cover.Height)
            .DistinctBy(cover => cover.Url).Take(4).ToArray();
        var roster = Array(Item(work, "roster")).Where(character => Text(character, "spoiler") is "" or "none")
            .OrderByDescending(character => Text(character, "character_kind") == "main").Take(6)
            .Select(character => new CharacterMetadata(Plain(FirstText(KunLocalized(character), Text(character, "display_name"))),
                "", Text(Item(character, "image"), "sexual") is "explicit" or "suggestive"
                    ? null : Url(Text(Item(character, "image"), "url"))) { OriginalName = Text(character, "display_name") })
            .Where(character => character.Name.Length > 0).ToArray();
        var data = new GameMetadata(Plain(FirstText(chinese, name)), description, KunSource, Kun + "/galgame/" + id,
            main.Url.Length > 0 ? main.Url : null, roster)
        {
            ChineseTitle = string.IsNullOrWhiteSpace(chinese) ? null : Plain(chinese),
            Publisher = CompanyName(Array(Item(work, "companies"))
                .OrderByDescending(company => Values(Item(company, "attribution_roles")).Contains("publisher"))
                .Select(company => FirstText(KunLocalized(company), Text(company, "display_name")))
                .Append(Text(Item(work, "maker"), "display_name"))),
            IsNsfw = Item(work, "is_nsfw").ValueKind == JsonValueKind.True,
            Genre = Array(Item(work, "tags")).Where(tag => Text(tag, "tag_kind") == "genre" &&
                Item(tag, "is_sexual").ValueKind != JsonValueKind.True && Text(tag, "spoiler") is "" or "none")
                .Select(tag => Plain(FirstText(KunLocalized(tag), Text(tag, "display_name"))))
                .FirstOrDefault(label => label.Length is > 0 and <= 10),
            PortraitCover = main.Width > 0 && main.Height > main.Width,
            Banner = landscape.FirstOrDefault()?.Url,
            BannerAlternatives = landscape.Skip(1).Take(3).Select(cover => cover.Url).ToArray(),
        };
        return new(data, KunNames(work).Where(value => value.Length > 0).Distinct().ToArray());
    }

    private static IOrderedEnumerable<KunCover> RankKunCovers(IEnumerable<KunCover> covers) =>
        covers.OrderByDescending(cover => cover.Safe).ThenByDescending(cover => cover.Slot == "dig")
            .ThenByDescending(cover => (long)cover.Width * cover.Height)
            .ThenByDescending(cover => cover.Slot == "main");

    private static int ImageSide(JsonElement image, string field) =>
        Item(image, field) is { ValueKind: JsonValueKind.Number } size && size.TryGetInt32(out var side) ? side : 0;
}
