// Copyright (c) 2026 Noyshi

namespace Aokaro;

internal static class LibraryOrderingChecks
{
    internal static void Run(string scratch, Settings defaults)
    {
        string root = Path.Combine(scratch, "Ordering");
        var alpha = new Game("Alpha", "fixture", Path.Combine(root, "Alpha"), []);
        var bravo = new Game("Bravo", "fixture", Path.Combine(root, "Bravo"), []);
        var charlie = new Game("Charlie", "fixture", Path.Combine(root, "Charlie"), []);
        var settings = (defaults with { Sources = [new(root, false)] }).Include([alpha, bravo, charlie]);
        var now = DateTimeOffset.UtcNow;
        settings = settings with
        {
            Members = [settings.EntryFor(alpha.Folder)! with { AddedAt = null }, settings.EntryFor(bravo.Folder)! with { AddedAt = now },
                settings.EntryFor(charlie.Folder)! with { AddedAt = now.AddDays(-1) }],
        };
        var addedAt = settings.EntryFor(bravo.Folder)!.AddedAt;
        settings = settings.Include([bravo]).ToggleGameMark(bravo.Folder, LibraryViewKind.Favorites)
            .ToggleGameMark(charlie.Folder, LibraryViewKind.Completed)
            .UpdatePlayRecord(alpha.Folder, record => record with { Launches = 1, LastPlayed = now });
        Require(settings.EntryFor(bravo.Folder)?.AddedAt == addedAt, "An overlapping import must keep the original add date.");
        LibraryCardOrder Row(Game game, string? publisher, bool playing = false) =>
            new(game, game.Title, publisher, settings.EntryFor(game.Folder), settings.PlayRecordFor(game.Folder), playing);
        LibraryCardOrder[] rows = [Row(charlie, "A Publisher", playing: true), Row(bravo, "B Publisher"), Row(alpha, null)];
        Require(LibraryCardOrder.Sort(rows, LibrarySort.Name).SequenceEqual([alpha, bravo, charlie]), "Name order is invalid.");
        Require(LibraryCardOrder.Sort(rows, LibrarySort.Publisher).SequenceEqual([charlie, bravo, alpha]), "Unknown publisher must follow known values.");
        Require(LibraryCardOrder.Sort(rows, LibrarySort.Added).SequenceEqual([bravo, charlie, alpha]), "Legacy add dates must follow recorded dates.");
        Require(LibraryCardOrder.Sort(rows, LibrarySort.Recent).SequenceEqual([charlie, alpha, bravo]), "Active games and recent records must sort first.");
        Require(rows.Where(row => row.InView(LibraryViewKind.Favorites)).Single().Game == bravo &&
            rows.Where(row => row.InView(LibraryViewKind.Completed)).Single().Game == charlie &&
            rows.Where(row => row.InView(LibraryViewKind.Recent)).Count() == 2, "Library views must use their own membership.");
        Require(settings.ToggleGameMark(bravo.Folder, LibraryViewKind.Favorites).EntryFor(bravo.Folder)?.Favorite == false,
            "A favorite can be cleared.");
        var statePath = Path.Combine(Settings.DataDirectory, "settings.json");
        string original = File.ReadAllText(statePath);
        try
        {
            settings.Save();
            var restored = Settings.Load();
            Require(restored.EntryFor(bravo.Folder)?.Favorite == true && restored.EntryFor(charlie.Folder)?.Completed == true &&
                restored.PlayRecordFor(alpha.Folder.ToUpperInvariant()).Launches == 1,
                "Marks and case-insensitive history must persist.");
            const string broken = "{ partial data";
            File.WriteAllText(statePath, broken);
            try
            {
                Settings.Update(latest => latest with { GameSort = LibrarySort.Added });
                throw new InvalidOperationException("A settings write overwrote invalid source data.");
            }
            catch (IOException) { }
            Require(File.ReadAllText(statePath) == broken, "The invalid source settings file must remain intact.");
        }
        finally { File.WriteAllText(statePath, original); }
        Console.WriteLine("Library sorting, date migration, views, marks, and protection against corrupt settings passed.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
