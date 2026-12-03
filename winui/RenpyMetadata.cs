// Copyright (c) 2026 Noyshi

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Aokaro;

internal static class RenpyMetadata
{
    private const int MaxMetadataBytes = 16 * 1024 * 1024;
    private const int MaxFiles = 4096;
    private static readonly Regex SaveName = new(
        @"(?im)^\s*(?:(?:define|default)\s+|\$\s*)?config\.(save_directory|savedir|name)\s*=\s*(.+)$",
        RegexOptions.Compiled);
    private static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "site-packages", "$recycle.bin", "system volume information",
        "windowsapps", ".git", "savedata", "__pycache__", "saves",
    };

    internal static Dictionary<string, HashSet<string?>> Collect(string gameDirectory)
    {
        var values = new Dictionary<string, HashSet<string?>>(StringComparer.Ordinal);
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Scripts(gameDirectory))
        {
            try
            {
                var relative = Path.GetRelativePath(gameDirectory, file.FullName).Replace('\\', '/');
                var stem = Path.ChangeExtension(relative, null);
                if (stem is null || present.Contains(stem)) continue;
                var data = ReadSmall(file.FullName);
                if (data.Length == 0) continue;
                var parsed = file.Extension.Equals(".rpy", StringComparison.OrdinalIgnoreCase)
                    ? ScriptValues(Decode(data))
                    : CompiledValues(data);
                foreach (var (key, value) in parsed) Add(values, key, value);
                present.Add(stem);
            }
            catch (Exception error) when (MetadataError(error)) { }
        }

        string[] archives;
        try
        {
            archives = Directory.Exists(gameDirectory)
                ? Directory.GetFiles(gameDirectory, "*.rpa").OrderDescending(StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
        }
        catch (Exception error) when (MetadataError(error)) { archives = Array.Empty<string>(); }
        foreach (var archive in archives)
        {
            try { ReadArchive(archive, gameDirectory, present, values); }
            catch (Exception error) when (MetadataError(error)) { }
        }
        return values;
    }

    internal static string? Only(IReadOnlyDictionary<string, HashSet<string?>> values, string key)
    {
        if (!values.TryGetValue(key, out var found) || found.Count != 1) return null;
        return found.First();
    }

    private static IEnumerable<FileInfo> Scripts(string root)
    {
        var result = new List<FileInfo>();
        var pending = new Stack<DirectoryInfo>();
        if (Directory.Exists(root)) pending.Push(new DirectoryInfo(root));
        int visited = 0;
        while (pending.Count > 0 && visited++ < MaxFiles)
        {
            var directory = pending.Pop();
            try
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                foreach (var entry in directory.GetFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry is DirectoryInfo child)
                    {
                        if (!Blocked.Contains(child.Name)) pending.Push(child);
                    }
                    else if (entry.Extension.Equals(".rpy", StringComparison.OrdinalIgnoreCase) ||
                             entry.Extension.Equals(".rpyc", StringComparison.OrdinalIgnoreCase))
                        result.Add((FileInfo)entry);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        result.Sort((left, right) =>
        {
            int extension = string.Compare(left.Extension, right.Extension, StringComparison.OrdinalIgnoreCase);
            return extension != 0 ? extension : string.Compare(left.FullName, right.FullName, StringComparison.OrdinalIgnoreCase);
        });
        return result;
    }

    private static IEnumerable<(string Key, string? Value)> ScriptValues(string source)
    {
        foreach (Match match in SaveName.Matches(source))
        {
            var literal = match.Groups[2].Value.Trim();
            if (literal.StartsWith("_(", StringComparison.Ordinal) && literal.EndsWith(')'))
                literal = literal[2..^1].Trim();
            if (!TryLiteral(literal, out var value)) continue;
            yield return (match.Groups[1].Value.ToLowerInvariant(), value);
        }
    }

    private static List<(string Key, string? Value)> CompiledValues(byte[] data)
    {
        var result = new List<(string, string?)>();
        object? root;
        try { root = new PickleReader(Inflate(RpycPayload(data))).Read(); }
        catch (Exception error) when (MetadataError(error)) { return result; }

        var pending = new Stack<object?>();
        var seen = new HashSet<object?>(ReferenceEqualityComparer.Instance);
        pending.Push(root);
        int visited = 0;
        while (pending.Count > 0 && visited++ < 100_000)
        {
            var item = pending.Pop();
            if (item is null || item is string || item is byte[] || !seen.Add(item)) continue;
            if (item is PickleObject node)
            {
                ReadNode(node, result);
                pending.Push(node.State);
            }
            else if (item is List<object?> list)
            {
                foreach (var child in list) pending.Push(child);
            }
            else if (item is object?[] tuple)
            {
                foreach (var child in tuple) pending.Push(child);
            }
            else if (item is Dictionary<object, object?> dictionary)
            {
                foreach (var child in dictionary.Values) pending.Push(child);
            }
        }
        return result;
    }

    private static void ReadNode(PickleObject node, List<(string Key, string? Value)> result)
    {
        if (node.Name is not ("Define" or "Default" or "EarlyPython" or "Python")) return;
        var fields = Fields(node.State);
        var source = CodeSource(Field(fields, "code"));
        if (source is null) return;
        if (node.Name is "Define" or "Default")
        {
            var name = Field(fields, "varname") as string;
            var store = Field(fields, "store") as string;
            if (name?.StartsWith("config.", StringComparison.Ordinal) == true)
            {
                name = name[7..];
                store = "config";
            }
            if (store is not ("config" or "store.config") ||
                name is not ("save_directory" or "savedir" or "name")) return;
            if (TryLiteral(source, out var value)) result.Add((name, value));
        }
        else
        {
            result.AddRange(ScriptValues(source));
        }
    }

    private static Dictionary<object, object?> Fields(object? state)
    {
        var fields = new Dictionary<object, object?>();
        void Merge(object? value)
        {
            if (value is not Dictionary<object, object?> dictionary) return;
            foreach (var (key, item) in dictionary) fields[key] = item;
        }
        Merge(state);
        if (state is object?[] tuple)
            foreach (var part in tuple) Merge(part);
        return fields;
    }

    private static object? Field(Dictionary<object, object?> fields, string name) =>
        fields.TryGetValue(name, out var value) ? value : null;

    private static string? CodeSource(object? code)
    {
        if (code is string text) return text;
        if (code is not PickleObject expression) return null;
        if (expression.State is string source) return source;
        if (expression.State is object?[] tuple && tuple.Length > 1 && tuple[1] is string compiled) return compiled;
        if (expression.State is Dictionary<object, object?> fields && Field(fields, "source") is string field) return field;
        return null;
    }

    private static byte[] RpycPayload(byte[] data)
    {
        if (data.Length < 10 || Encoding.ASCII.GetString(data, 0, 10) != "RENPY RPC2") return data;
        byte[]? fallback = null;
        for (int position = 10; position + 12 <= data.Length && position < 130; position += 12)
        {
            uint slot = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position));
            if (slot == 0) break;
            uint start = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 8));
            if (position >= start || start > data.Length || length > data.Length - start) continue;
            var payload = data.AsSpan((int)start, (int)length).ToArray();
            if (slot == 1) return payload;
            if (slot == 2) fallback = payload;
        }
        return fallback ?? [];
    }

    private static void ReadArchive(string path, string root, HashSet<string> present,
        Dictionary<string, HashSet<string?>> values)
    {
        using var file = File.OpenRead(path);
        var header = ReadHeader(file, 64);
        var parts = header.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        long key;
        long indexOffset;
        if (parts.Length == 3 && parts[0] == "RPA-3.0")
        {
            indexOffset = Convert.ToInt64(parts[1], 16);
            key = Convert.ToInt64(parts[2], 16);
        }
        else if (parts.Length == 2 && parts[0] == "RPA-2.0")
        {
            indexOffset = Convert.ToInt64(parts[1], 16);
            key = 0;
        }
        else return;
        if (indexOffset <= 0 || indexOffset >= file.Length) return;
        file.Position = indexOffset;
        var indexBytes = ReadExactly(file, (int)Math.Min(MaxMetadataBytes, file.Length - indexOffset));
        var rootIndex = new PickleReader(Inflate(indexBytes)).Read();
        if (rootIndex is not Dictionary<object, object?> index) return;

        foreach (var (rawName, rawChunks) in index)
        {
            if (rawName is not string name || rawChunks is not List<object?> chunks) continue;
            var normalized = name.Replace('\\', '/');
            var extension = Path.GetExtension(normalized).TrimStart('.').ToLowerInvariant();
            if (extension is not ("rpy" or "rpyc")) continue;
            var stem = normalized[..^extension.Length].TrimEnd('.');
            if (present.Contains(stem)) continue;
            using var content = new MemoryStream();
            bool valid = true;
            foreach (var rawChunk in chunks)
            {
                if (rawChunk is not object?[] chunk || chunk.Length < 2) { valid = false; break; }
                long offset = AsLong(chunk[0]) ^ key;
                long length = AsLong(chunk[1]) ^ key;
                byte[] prefix = chunk.Length > 2
                    ? chunk[2] is string text ? Encoding.Latin1.GetBytes(text) : chunk[2] as byte[] ?? []
                    : [];
                if (offset <= 0 || offset >= indexOffset || length < 0 || length > indexOffset - offset ||
                    content.Length + prefix.Length + length > MaxMetadataBytes) { valid = false; break; }
                file.Position = offset;
                content.Write(prefix);
                content.Write(ReadExactly(file, (int)length));
            }
            if (!valid) continue;
            try
            {
                var module = content.ToArray();
                if (extension == "rpy")
                    foreach (var (keyName, value) in ScriptValues(Decode(module))) Add(values, keyName, value);
                else
                    foreach (var (keyName, value) in CompiledValues(module)) Add(values, keyName, value);
                present.Add(stem);
            }
            catch (Exception error) when (MetadataError(error)) { }
        }
    }

    private static long AsLong(object? value) => value switch
    {
        long number => number,
        int number => number,
        uint number => number,
        _ => throw new InvalidDataException("Invalid archive offset."),
    };

    private static string ReadHeader(Stream file, int limit)
    {
        var bytes = new List<byte>();
        while (bytes.Count < limit)
        {
            int next = file.ReadByte();
            if (next < 0 || next == '\n') break;
            bytes.Add((byte)next);
        }
        return Encoding.ASCII.GetString(bytes.ToArray()).TrimEnd('\r');
    }

    private static byte[] ReadExactly(Stream file, int length)
    {
        var data = new byte[length];
        file.ReadExactly(data);
        return data;
    }

    private static byte[] ReadSmall(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxMetadataBytes || (info.Attributes & FileAttributes.ReparsePoint) != 0) return [];
        return File.ReadAllBytes(path);
    }

    private static byte[] Inflate(byte[] data)
    {
        if (data.Length == 0) return [];
        using var input = new MemoryStream(data);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int total = 0;
        while (true)
        {
            int read = zlib.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total += read;
            if (total > MaxMetadataBytes) throw new InvalidDataException("Oversized metadata.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static string Decode(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        return new UTF8Encoding(false, false).GetString(data);
    }

    private static bool TryLiteral(string text, out string? value)
    {
        value = null;
        text = text.Trim();
        if (text == "None") return true;
        if (text.Length < 2 || text[0] is not ('"' or '\'')) return false;
        char quote = text[0];
        var builder = new StringBuilder();
        for (int index = 1; index < text.Length; index++)
        {
            char current = text[index];
            if (current == quote)
                return text[(index + 1)..].Trim().Length == 0 && (value = builder.ToString()) is not null;
            if (current != '\\') { builder.Append(current); continue; }
            if (++index >= text.Length) return false;
            char escape = text[index];
            switch (escape)
            {
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'a': builder.Append('\a'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'v': builder.Append('\v'); break;
                case '0': builder.Append('\0'); break;
                case '\\': builder.Append('\\'); break;
                case '\'': builder.Append('\''); break;
                case '"': builder.Append('"'); break;
                case 'x':
                case 'u':
                case 'U':
                    int digits = escape == 'x' ? 2 : escape == 'u' ? 4 : 8;
                    if (index + digits >= text.Length ||
                        !int.TryParse(text.AsSpan(index + 1, digits), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out int code)) return false;
                    builder.Append(char.ConvertFromUtf32(code));
                    index += digits;
                    break;
                default:
                    builder.Append('\\').Append(escape);
                    break;
            }
        }
        return false;
    }

    private static void Add(Dictionary<string, HashSet<string?>> values, string key, string? value)
    {
        if (!values.TryGetValue(key, out var set))
            values[key] = set = new HashSet<string?>(StringComparer.Ordinal);
        set.Add(value);
    }

    private static bool MetadataError(Exception error) => error is IOException or UnauthorizedAccessException or
        InvalidDataException or ArgumentException or ArgumentOutOfRangeException or FormatException or
        OverflowException or IndexOutOfRangeException or InvalidOperationException or NotSupportedException or
        DecoderFallbackException;

    private sealed class PickleObject
    {
        public string Module { get; init; } = "";
        public string Name { get; init; } = "";
        public object?[]? Args { get; init; }
        public object? State { get; set; }
    }

    private sealed class PickleReader
    {
        private static readonly object MarkSentinel = new();
        private readonly byte[] data;
        private readonly Stack<object?> stack = new();
        private readonly Dictionary<int, object?> memo = new();
        private int position;
        private int memoIndex;

        internal PickleReader(byte[] source) => data = source;

        internal object? Read()
        {
            while (position < data.Length)
            {
                byte opcode = data[position++];
                switch (opcode)
                {
                    case 0x80: position++; break;
                    case 0x95: position += 8; break;
                    case (byte)'(': stack.Push(MarkSentinel); break;
                    case (byte)'.': return Pop();
                    case (byte)'0': Pop(); break;
                    case (byte)'1': PopMark(); break;
                    case (byte)'2': stack.Push(Peek()); break;
                    case (byte)'F': stack.Push(double.Parse(ReadLine(), System.Globalization.CultureInfo.InvariantCulture)); break;
                    case (byte)'I':
                        var integer = ReadLine();
                        stack.Push(integer switch { "00" => false, "01" => true, _ => long.Parse(integer, System.Globalization.CultureInfo.InvariantCulture) });
                        break;
                    case (byte)'J': stack.Push((long)BinaryPrimitives.ReadInt32LittleEndian(Read(4))); break;
                    case (byte)'K': stack.Push((long)Read(1)[0]); break;
                    case (byte)'M': stack.Push((long)BinaryPrimitives.ReadUInt16LittleEndian(Read(2))); break;
                    case (byte)'N': stack.Push(null); break;
                    case (byte)'S': stack.Push(ParseRepr(ReadLine())); break;
                    case (byte)'T': stack.Push(Encoding.Latin1.GetString(Read(BinaryPrimitives.ReadInt32LittleEndian(Read(4))))); break;
                    case (byte)'U': stack.Push(Encoding.Latin1.GetString(Read(Read(1)[0]))); break;
                    case (byte)'V': stack.Push(ReadLine()); break;
                    case (byte)'X': stack.Push(Encoding.UTF8.GetString(Read(BinaryPrimitives.ReadInt32LittleEndian(Read(4))))); break;
                    case 0x8C: stack.Push(Encoding.UTF8.GetString(Read(Read(1)[0]))); break;
                    case 0x8D: stack.Push(Encoding.UTF8.GetString(Read((int)BinaryPrimitives.ReadInt64LittleEndian(Read(8))))); break;
                    case (byte)'B': stack.Push(Read(BinaryPrimitives.ReadInt32LittleEndian(Read(4)))); break;
                    case (byte)'C': stack.Push(Read(Read(1)[0])); break;
                    case 0x8E: stack.Push(Read((int)BinaryPrimitives.ReadInt64LittleEndian(Read(8)))); break;
                    case (byte)'G': stack.Push(BinaryPrimitives.ReadDoubleBigEndian(Read(8))); break;
                    case (byte)'l': stack.Push(PopMark().ToList()); break;
                    case (byte)']': stack.Push(new List<object?>()); break;
                    case (byte)'a': Append(Pop()); break;
                    case (byte)'e': AppendRange(PopMark()); break;
                    case (byte)'t': stack.Push(PopMark()); break;
                    case (byte)')': stack.Push(Array.Empty<object?>()); break;
                    case 0x85: stack.Push(new object?[] { Pop() }); break;
                    case 0x86: var second = Pop(); var first = Pop(); stack.Push(new[] { first, second }); break;
                    case 0x87: var third = Pop(); var second2 = Pop(); var first2 = Pop(); stack.Push(new[] { first2, second2, third }); break;
                    case (byte)'}': stack.Push(new Dictionary<object, object?>()); break;
                    case (byte)'d': stack.Push(AsDictionary(PopMark())); break;
                    case (byte)'s': SetItem(); break;
                    case (byte)'u': SetItems(PopMark()); break;
                    case (byte)'q': memo[Read(1)[0]] = Peek(); break;
                    case (byte)'r': memo[BinaryPrimitives.ReadInt32LittleEndian(Read(4))] = Peek(); break;
                    case 0x94: memo[memoIndex++] = Peek(); break;
                    case (byte)'h': stack.Push(Get(Read(1)[0])); break;
                    case (byte)'j': stack.Push(Get(BinaryPrimitives.ReadInt32LittleEndian(Read(4)))); break;
                    case (byte)'g': stack.Push(Get(int.Parse(ReadLine()))); break;
                    case (byte)'p': memo[int.Parse(ReadLine())] = Peek(); break;
                    case (byte)'c': stack.Push(new PickleObject { Module = ReadLine(), Name = ReadLine() }); break;
                    case 0x93:
                        var name = Pop() as string ?? throw new InvalidDataException("Invalid global.");
                        var module = Pop() as string ?? throw new InvalidDataException("Invalid global.");
                        stack.Push(new PickleObject { Module = module, Name = name });
                        break;
                    case (byte)'R': Reduce(); break;
                    case (byte)'b':
                        var state = Pop();
                        if (Peek() is PickleObject target) target.State = state;
                        break;
                    case (byte)'o':
                        var arguments = PopMark();
                        var type = arguments[0] as PickleObject ?? throw new InvalidDataException("Invalid object.");
                        stack.Push(new PickleObject { Module = type.Module, Name = type.Name,
                            Args = arguments[1..], State = arguments[1..] });
                        break;
                    case 0x81:
                        var newArguments = Pop() as object?[] ?? [];
                        var newType = Pop() as PickleObject ?? throw new InvalidDataException("Invalid object.");
                        stack.Push(new PickleObject { Module = newType.Module, Name = newType.Name,
                            Args = newArguments, State = newArguments });
                        break;
                    case 0x92:
                        Pop(); var extraArguments = Pop() as object?[] ?? [];
                        var extraType = Pop() as PickleObject ?? throw new InvalidDataException("Invalid object.");
                        stack.Push(new PickleObject { Module = extraType.Module, Name = extraType.Name,
                            Args = extraArguments, State = extraArguments });
                        break;
                    case (byte)'i':
                        var instanceModule = ReadLine();
                        var instanceName = ReadLine();
                        var instanceArguments = PopMark();
                        stack.Push(new PickleObject { Module = instanceModule, Name = instanceName,
                            Args = instanceArguments, State = instanceArguments });
                        break;
                    case 0x88: stack.Push(true); break;
                    case 0x89: stack.Push(false); break;
                    default: throw new InvalidDataException("Unsupported pickle opcode.");
                }
            }
            throw new InvalidDataException("Missing pickle stop opcode.");
        }

        private void Reduce()
        {
            var reduced = Pop();
            var arguments = reduced as object?[] ?? new object?[] { reduced };
            var callable = Pop() as PickleObject ?? throw new InvalidDataException("Invalid reduce.");
            if (callable.Name == "_reconstructor" && arguments.Length >= 3 &&
                arguments[0] is PickleObject original)
            {
                stack.Push(new PickleObject { Module = original.Module, Name = original.Name, State = arguments[2] });
                return;
            }
            if (callable.Module == "_codecs" && callable.Name == "encode" && arguments.Length >= 2 &&
                arguments[0] is string text && arguments[1] is string encoding &&
                encoding is "latin1" or "latin-1" or "ascii")
            {
                stack.Push(Encoding.Latin1.GetBytes(text));
                return;
            }
            if (callable.Name == "bytes" && callable.Module is "__builtin__" or "builtins")
            {
                var value = arguments.Length > 0 ? arguments[0] : null;
                stack.Push(value switch
                {
                    byte[] data => data,
                    string encoded => Encoding.Latin1.GetBytes(encoded),
                    long count when count is >= 0 and <= MaxMetadataBytes => new byte[count],
                    _ => Array.Empty<byte>(),
                });
                return;
            }
            stack.Push(new PickleObject { Module = callable.Module, Name = callable.Name, Args = arguments, State = arguments });
        }

        private Dictionary<object, object?> AsDictionary(object?[] items)
        {
            if (items.Length % 2 != 0) throw new InvalidDataException("Invalid dictionary.");
            var result = new Dictionary<object, object?>();
            for (int index = 0; index < items.Length; index += 2)
                result[items[index] ?? throw new InvalidDataException("Invalid dictionary key.")] = items[index + 1];
            return result;
        }

        private void SetItem()
        {
            var value = Pop();
            var key = Pop() ?? throw new InvalidDataException("Invalid dictionary key.");
            if (Peek() is not Dictionary<object, object?> dictionary) throw new InvalidDataException("Invalid dictionary.");
            dictionary[key] = value;
        }

        private void SetItems(object?[] items)
        {
            if (items.Length % 2 != 0 || Peek() is not Dictionary<object, object?> dictionary)
                throw new InvalidDataException("Invalid dictionary.");
            for (int index = 0; index < items.Length; index += 2)
                dictionary[items[index] ?? throw new InvalidDataException("Invalid dictionary key.")] = items[index + 1];
        }

        private void Append(object? value)
        {
            if (Peek() is not List<object?> list) throw new InvalidDataException("Invalid list.");
            list.Add(value);
        }

        private void AppendRange(object?[] items)
        {
            if (Peek() is not List<object?> list) throw new InvalidDataException("Invalid list.");
            list.AddRange(items);
        }

        private object? Get(int index) => memo.TryGetValue(index, out var value)
            ? value : throw new InvalidDataException("Invalid memo reference.");

        private object?[] PopMark()
        {
            var items = new List<object?>();
            while (stack.Count > 0 && !ReferenceEquals(stack.Peek(), MarkSentinel)) items.Add(stack.Pop());
            if (stack.Count == 0) throw new InvalidDataException("Missing mark.");
            stack.Pop();
            items.Reverse();
            return items.ToArray();
        }

        private object? Peek() => stack.Count > 0 ? stack.Peek() : throw new InvalidDataException("Empty pickle stack.");

        private object? Pop() => stack.Count > 0 ? stack.Pop() : throw new InvalidDataException("Empty pickle stack.");

        private byte[] Read(int length)
        {
            if (length < 0 || position + length > data.Length) throw new InvalidDataException("Truncated pickle.");
            var result = data.AsSpan(position, length).ToArray();
            position += length;
            return result;
        }

        private string ReadLine()
        {
            int end = Array.IndexOf(data, (byte)'\n', position);
            if (end < 0) throw new InvalidDataException("Truncated pickle line.");
            var line = Encoding.UTF8.GetString(data, position, end - position).TrimEnd('\r');
            position = end + 1;
            return line;
        }

        private static string ParseRepr(string text)
        {
            if (!TryLiteral(text, out var value) || value is null) throw new InvalidDataException("Invalid string.");
            return value;
        }
    }
}
