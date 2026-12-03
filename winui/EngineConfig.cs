// Copyright (c) 2026 Noyshi

using System.Runtime.InteropServices;
using System.Text;

namespace Aokaro;

internal static class EngineConfig
{
    private const uint LoadAsDataFile = 0x00000002;
    private const uint LoadAsImageResource = 0x00000020;
    private const int MaxResourceBytes = 65536;
    private const int MaxResources = 64;
    private const int MaxStorageFileBytes = 16 * 1024 * 1024;
    private const int MaxStorageFiles = 64;
    private const int BufferSize = 64 * 1024;

    private delegate bool ResourceNameCallback(nint module, nint type, nint name, nint parameter);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(nint module);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumResourceNamesW(nint module, nint type, ResourceNameCallback callback, nint parameter);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint FindResourceW(nint module, nint name, nint type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SizeofResource(nint module, nint resource);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LoadResource(nint module, nint resource);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LockResource(nint resource);

    internal static IReadOnlyList<string> EmbeddedOptions(string path)
    {
        var options = new List<string>();
        nint module;
        try
        {
            module = LoadLibraryExW(path, 0, LoadAsDataFile | LoadAsImageResource);
            if (module == 0) return options;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return options;
        }

        try
        {
            // RT_TEXT and RT_RCDATA hold the text configuration some KiriKiri builds
            // append to the executable instead of writing a .cf file.
            foreach (var type in new[] { 1, 10 })
            {
                ResourceNameCallback callback = (handle, _, name, _) =>
                {
                    var resource = FindResourceW(handle, name, type);
                    uint size = resource == 0 ? 0 : SizeofResource(handle, resource);
                    if (size is > 0 and <= MaxResourceBytes)
                    {
                        var loaded = LoadResource(handle, resource);
                        var pointer = loaded == 0 ? 0 : LockResource(loaded);
                        if (pointer != 0)
                        {
                            var data = new byte[size];
                            Marshal.Copy(pointer, data, 0, data.Length);
                            var text = Decode(data);
                            if (!string.IsNullOrWhiteSpace(text)) options.Add(text);
                        }
                    }
                    return options.Count < MaxResources;
                };
                EnumResourceNamesW(module, type, callback, 0);
                GC.KeepAlive(callback);
                if (options.Count >= MaxResources) break;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        finally
        {
            FreeLibrary(module);
        }
        return options;
    }

    internal static bool ContainsMarker(string directory, string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80) return false;
        try
        {
            if (!Directory.Exists(directory) ||
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
            var markers = new[]
            {
                Encoding.UTF8.GetBytes(id + "_tyrano_"),
                Encoding.Unicode.GetBytes(id + "_tyrano_"),
            };
            int files = 0;
            foreach (var path in Directory.EnumerateFiles(directory)
                         .Where(file => Path.GetExtension(file).Equals(".log", StringComparison.OrdinalIgnoreCase) ||
                                        Path.GetExtension(file).Equals(".ldb", StringComparison.OrdinalIgnoreCase))
                         .Order(StringComparer.OrdinalIgnoreCase))
            {
                if (++files > MaxStorageFiles) break;
                try
                {
                    var info = new FileInfo(path);
                    if (info.Length is <= 0 or > MaxStorageFileBytes ||
                        (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.SequentialScan);
                    foreach (var marker in markers)
                    {
                        stream.Position = 0;
                        if (Contains(stream, marker)) return true;
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    private static bool Contains(Stream stream, byte[] marker)
    {
        if (marker.Length == 0) return true;
        var buffer = new byte[BufferSize + marker.Length];
        int carried = 0;
        while (true)
        {
            int read;
            try { read = stream.Read(buffer, carried, BufferSize); }
            catch (IOException) { return false; }
            if (read <= 0) return false;
            int total = carried + read;
            if (buffer.AsSpan(0, total).IndexOf(marker) >= 0) return true;
            carried = Math.Min(marker.Length - 1, total);
            buffer.AsSpan(total - carried, carried).CopyTo(buffer);
        }
    }

    private static string Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data[2..]);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data[2..]);
        int zeros = 0;
        for (int index = 1; index < data.Length; index += 2)
            if (data[index] == 0) zeros++;
        return zeros > data.Length / 6
            ? Encoding.Unicode.GetString(data)
            : Encoding.UTF8.GetString(data);
    }
}
