// Copyright (c) 2026 Noyshi

using System.Globalization;

namespace Aokaro;

internal enum LibrarySort { Name, Recent, Added, Publisher }
internal enum LibraryViewKind { All, Favorites, Recent, Completed }

internal sealed record LibraryCardOrder(Game Game, string Title, string? Publisher, LibraryEntry? Entry,
    PlayRecord Play, bool Playing)
{
    internal bool InView(LibraryViewKind view) => view switch
    {
        LibraryViewKind.Favorites => Entry?.Favorite == true,
        LibraryViewKind.Recent => Entry?.HiddenFromRecent != true && (Playing || Play.Launches > 0 || Play.LastPlayed is not null),
        LibraryViewKind.Completed => Entry?.Completed == true,
        _ => true,
    };

    internal static IReadOnlyList<Game> Sort(IEnumerable<LibraryCardOrder> games, LibrarySort sort)
    {
        var titles = StringComparer.Create(CultureInfo.GetCultureInfo("zh-CN"), ignoreCase: true);
        var ordered = sort switch
        {
            LibrarySort.Recent => games.OrderByDescending(item => item.Playing).ThenByDescending(item => item.Play.LastPlayed),
            LibrarySort.Added => games.OrderByDescending(item => item.Entry?.AddedAt),
            LibrarySort.Publisher => games.OrderBy(item => string.IsNullOrWhiteSpace(item.Publisher))
                .ThenBy(item => item.Publisher?.Trim(), titles),
            _ => games.OrderBy(item => item.Title, titles),
        };
        return ordered.ThenBy(item => item.Title, titles).ThenBy(item => item.Game.Folder, StringComparer.OrdinalIgnoreCase)
            .Select(item => item.Game).ToArray();
    }
}
