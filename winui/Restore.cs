// Copyright (c) 2026 Noyshi

using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aokaro;

internal static partial class Snapshots
{
    private sealed record RestoreFile(ZipArchiveEntry Entry, string Target, string Staged, string Original,
        (long Length, DateTime Written)? Previous);

    internal static string? Restore(SnapshotEntry snapshot, string target, string backupDirectory)
    {
        using var gate = new Mutex(false, @"Local\Aokaro.Restore");
        try { if (!gate.WaitOne(0)) throw new IOException("另一项还原正在进行。"); }
        catch (AbandonedMutexException) { }
        try { return RestoreFiles(snapshot, target, backupDirectory); }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            throw new IOException("备份损坏或格式不受支持。", e);
        }
        finally { gate.ReleaseMutex(); }
    }

    private static string? RestoreFiles(SnapshotEntry snapshot, string target, string backupDirectory)
    {
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        backupDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupDirectory));
        if (Path.GetDirectoryName(target) is null || Within(target, backupDirectory) || Within(backupDirectory, target))
            throw new IOException("请选择独立的游戏存档目录。");
        CheckPath(target, directory: true);
        using var zip = ZipFile.OpenRead(snapshot.Path);
        var metadata = FindManifest(zip);
        if (metadata is null || metadata.Length > 65536) throw new InvalidDataException();
        using var manifestStream = metadata.Open();
        var meta = JsonSerializer.Deserialize<Manifest>(manifestStream, Json);
        if (meta is null || meta.Game != snapshot.Game || meta.Created != snapshot.Created ||
            meta.Label != snapshot.Label || meta.Files != snapshot.Files || meta.Files <= 0 ||
            zip.Entries.Count - 1 != meta.Files) throw new InvalidDataException();

        var work = Path.Combine(target, ".aokaro-" + Guid.NewGuid().ToString("N"));
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<RestoreFile>();
        foreach (var entry in zip.Entries)
        {
            if (entry == metadata) continue;
            if (!entry.FullName.StartsWith("saves/", StringComparison.Ordinal)) throw new InvalidDataException();
            var parts = entry.FullName[6..].Split('/');
            if (parts.Any(InvalidComponent)) throw new InvalidDataException();
            string path;
            try { path = Path.GetFullPath(Path.Combine(target, Path.Combine(parts))); }
            catch (ArgumentException) { throw new InvalidDataException(); }
            if (!Within(path, target) || path.Equals(target, StringComparison.OrdinalIgnoreCase) || !paths.Add(path))
                throw new InvalidDataException();
            CheckPath(path, directory: false);
            files.Add(new(entry, path, Path.Combine(work, $"new-{files.Count}"), Path.Combine(work, $"old-{files.Count}"),
                File.Exists(path) ? State(path) : null));
        }
        foreach (var file in files)
            for (var parent = Path.GetDirectoryName(file.Target); parent != target; parent = Path.GetDirectoryName(parent!))
                if (paths.Contains(parent!)) throw new InvalidDataException();

        Directory.CreateDirectory(work);
        string? safety = null;
        var applied = new Stack<RestoreFile>();
        var keepOriginals = false;
        try
        {
            foreach (var file in files) ExtractChecked(file.Entry, file.Staged);
            var existing = files.Where(file => file.Previous.HasValue).Select(file => file.Target).ToArray();
            if (existing.Length > 0)
                safety = Write(meta.Game, meta.Engine, meta.Label, target, backupDirectory, () => existing, true);
            foreach (var file in files)
            {
                CheckPath(file.Target, directory: false);
                Directory.CreateDirectory(Path.GetDirectoryName(file.Target)!);
                if (file.Previous is { } previous)
                {
                    if (State(file.Target) != previous) throw new IOException("存档已变化，请关闭游戏后重试。");
                    File.Replace(file.Staged, file.Target, file.Original);
                }
                else File.Move(file.Staged, file.Target);
                applied.Push(file);
            }
            return safety;
        }
        catch
        {
            foreach (var file in applied)
            {
                try
                {
                    CheckPath(file.Target, directory: false);
                    if (file.Previous.HasValue) File.Move(file.Original, file.Target, overwrite: true);
                    else File.Delete(file.Target);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { keepOriginals = true; }
            }
            if (keepOriginals) throw new IOException($"还原中断，部分文件无法回退。原文件保存在 {work}");
            throw;
        }
        finally
        {
            if (!keepOriginals) Directory.Delete(work, recursive: true);
        }
    }

    private static bool Within(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool InvalidComponent(string name) =>
        name.Length == 0 || name.EndsWith('.') || name.EndsWith(' ') ||
        name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
        Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static void CheckPath(string path, bool directory)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                var attributes = File.GetAttributes(current);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    attributes.HasFlag(FileAttributes.Directory) != (directory || current != path))
                    throw new IOException($"还原路径经过链接或文件类型冲突：{current}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static void ExtractChecked(ZipArchiveEntry entry, string staged)
    {
        using var input = entry.Open();
        using var output = new FileStream(staged, FileMode.CreateNew);
        var buffer = new byte[81920];
        uint crc = uint.MaxValue;
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            if (read > entry.Length - output.Length) throw new InvalidDataException();
            for (int i = 0; i < read; i++) crc = CrcTable[(byte)(crc ^ buffer[i])] ^ (crc >> 8);
            output.Write(buffer, 0, read);
        }
        if (output.Length != entry.Length || ~crc != entry.Crc32) throw new InvalidDataException();
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint value = (uint)i;
        for (int bit = 0; bit < 8; bit++) value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xedb88320u);
        return value;
    }).ToArray();
}
