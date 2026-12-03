// Copyright (c) 2026 Noyshi

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aokaro;

internal static partial class Metadata
{
    internal sealed record Entry(GameMetadata Data, string[] Aliases);
    internal const string SteamSource = "Steam";
    internal static readonly string[] Sources = [YmSource, VnSource, CnSource, SteamSource, TouchGalSource];
    internal static int AvailableProviderCount => Sources.Length - (TouchGalConfigured ? 0 : 1);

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
            _ => throw new InvalidOperationException("未知的元数据来源。"),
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
        throw new IOException("请输入受支持的作品详情链接。");
    }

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
