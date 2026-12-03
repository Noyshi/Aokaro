// Copyright (c) 2026 Noyshi

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Aokaro;

internal static class RestoreChecks
{
    internal static void Run(string scratch)
    {
        var backups = Directory.CreateDirectory(Path.Combine(scratch, "迁移备份")).FullName;
        var target = Path.Combine(scratch, "新用户", "汉化 存档");
        var created = DateTimeOffset.UtcNow;
        string Archive(string name, params (string Path, string Text)[] files)
        {
            var path = Path.Combine(backups, name + ".zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var file in files)
            {
                using var stream = zip.CreateEntry(file.Path, CompressionLevel.NoCompression).Open();
                stream.Write(Encoding.UTF8.GetBytes(file.Text));
            }
            using var manifest = zip.CreateEntry("GalaSave.json").Open();
            // The 0.3.1 manifest only has these six fields.
            JsonSerializer.Serialize(manifest, new { game = "测试", engine = "测试引擎", label = "汉化版",
                source = @"Z:\old user\Save", created, files = files.Length });
            return path;
        }
        SnapshotEntry Entry(string path) => Snapshots.Find(backups).Single(item => item.Path == path);
        void Reject(string path)
        {
            try { Snapshots.Restore(Entry(path), target, backups); }
            catch (IOException) { return; }
            throw new InvalidOperationException("Restore should have failed: " + path);
        }
        var original = Entry(Archive("旧版", ("saves/system.dat", "system"), ("saves/章节/1.sav", "slot")));
        var system = Path.Combine(target, "system.dat");
        var slot = Path.Combine(target, "章节", "1.sav");
        if (Snapshots.Restore(original, target, backups) != null || File.ReadAllText(slot) != "slot")
            throw new InvalidOperationException("Restore to a new path failed.");
        var unrelated = Path.Combine(target, "2.sav");
        File.WriteAllText(unrelated, "keep");
        File.WriteAllText(system, "newer");
        File.Delete(slot);
        var safety = Snapshots.Restore(original, target, backups);
        if (safety is null || !Entry(safety).BeforeRestore || Entry(safety).Files != 1 ||
            File.ReadAllText(system) != "system" || File.ReadAllText(slot) != "slot" || File.ReadAllText(unrelated) != "keep")
            throw new InvalidOperationException("Restore did not preserve the overwritten or unrelated files.");
        Snapshots.Restore(Entry(safety), target, backups);
        if (File.ReadAllText(system) != "newer") throw new InvalidOperationException("Safety backup is not restorable.");
        using (var locked = File.Open(slot, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject(original.Path);
        if (File.ReadAllText(system) != "newer" || File.ReadAllText(slot) != "slot")
            throw new InvalidOperationException("Partial restore was not rolled back.");
        Reject(Archive("越界", ("saves/../escape", "bad")));
        Reject(Archive("重复", ("saves/system.dat", "first"), ("saves/SYSTEM.DAT", "second")));
        var broken = Archive("损坏", ("saves/system.dat", "crc-check-sentinel"));
        var bytes = File.ReadAllBytes(broken);
        var marker = bytes.AsSpan().IndexOf("crc-check-sentinel"u8);
        bytes[marker] ^= 1;
        File.WriteAllBytes(broken, bytes);
        Reject(broken);
        if (File.ReadAllText(system) != "newer" || File.Exists(Path.Combine(target, "..", "escape")))
            throw new InvalidOperationException("Invalid backup wrote to disk.");
        Console.WriteLine("Restore passed: legacy ZIP, relocated folder, nested files, safety snapshot, rollback and invalid archives.");
    }
}
