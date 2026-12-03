// Copyright (c) 2026 Noyshi

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aokaro;

internal sealed record SnapshotEntry(string Path, string Game, string Label, DateTimeOffset Created, int Files, bool BeforeRestore);

internal static partial class Snapshots
{
    private sealed record Manifest(string Game, string Engine, string Source, string Label, DateTimeOffset Created, int Files, bool BeforeRestore = false);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Create(Game game, SaveLocation location, string destination)
    {
        if (location.Review) throw new IOException("此位置需要确认后才能备份。");
        var source = Path.GetFullPath(location.Path);
        return Write(game.Title, game.Engine, location.Label, source, destination, location.Entries, false);
    }

    private static string Write(string title, string engine, string label, string source, string destination,
        Func<string[]> listFiles, bool beforeRestore)
    {
        destination = Path.GetFullPath(destination);
        var relativeDestination = Path.GetRelativePath(source, destination);
        if (!Path.IsPathRooted(relativeDestination) && relativeDestination.Split(Path.DirectorySeparatorChar)[0] != "..")
            throw new IOException("备份目录需要位于存档目录之外。");
        for (var parent = new DirectoryInfo(destination); parent is not null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("备份目录经过链接。请选择实际目录。");

        var files = listFiles();
        if (files.Length == 0) throw new IOException("该路径没有可备份的文件。");
        Directory.CreateDirectory(destination);
        var created = DateTimeOffset.Now;
        var suffix = RandomNumberGenerator.GetHexString(8).ToLowerInvariant();
        var tmp = Path.Combine(destination, $".aokaro-{suffix}.tmp");
        var output = Path.Combine(destination, $"{Leaf(title, 42)} - {Leaf(label, 18)} - {created:yyyyMMdd-HHmmss}-{suffix}.zip");

        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var states = files.Select(State).ToArray();
                for (int i = 0; i < files.Length; i++)
                {
                    var path = files[i];
                    var name = "saves/" + Path.GetRelativePath(source, path).Replace(Path.DirectorySeparatorChar, '/');
                    var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var entryStream = entry.Open();
                    input.CopyTo(entryStream);
                }
                if (!listFiles().SequenceEqual(files, StringComparer.OrdinalIgnoreCase) ||
                    files.Select(State).Where((state, i) => state != states[i]).Any())
                    throw new IOException("备份期间存档发生变化，请关闭游戏后重试。");

                using var metadata = archive.CreateEntry("Aokaro.json").Open();
                JsonSerializer.Serialize(metadata, new Manifest(title, engine, source, label, created, files.Length, beforeRestore), Json);
            }
            using (var archive = ZipFile.OpenRead(tmp))
                foreach (var entry in archive.Entries)
                    using (var file = entry.Open()) file.CopyTo(Stream.Null);
            File.Move(tmp, output);
            return output;
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private static (long Length, DateTime Written) State(string path)
    {
        var file = new FileInfo(path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("存档文件已变更为链接。");
        return (file.Length, file.LastWriteTimeUtc);
    }

    private static string Leaf(string value, int size)
    {
        var sanitized = string.Concat(value.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        sanitized = sanitized.Length > size ? sanitized[..size] : sanitized;
        return sanitized.Trim(' ', '.');
    }

    private static ZipArchiveEntry? FindManifest(ZipArchive archive) =>
        archive.GetEntry("Aokaro.json") ?? archive.GetEntry("GalaSave.json");

    internal static IReadOnlyList<SnapshotEntry> Find(string folder)
    {
        var entries = new List<SnapshotEntry>();
        if (!Directory.Exists(folder)) return entries;

        foreach (var path in Directory.EnumerateFiles(folder, "*.zip"))
        {
            try
            {
                using var zip = ZipFile.OpenRead(path);
                var entry = FindManifest(zip);
                if (entry is null || entry.Length > 65536) continue;
                using var file = entry.Open();
                var meta = JsonSerializer.Deserialize<Manifest>(file, Json);
                if (meta is not null)
                    entries.Add(new SnapshotEntry(path, meta.Game, string.IsNullOrWhiteSpace(meta.Label) ? "存档备份" : meta.Label,
                        meta.Created, meta.Files, meta.BeforeRestore));
            }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (JsonException) { }
            catch (UnauthorizedAccessException) { }
        }
        return entries.OrderByDescending(item => item.Created).ToList();
    }
}

