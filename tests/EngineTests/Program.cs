// Copyright (c) 2026 Noyshi

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Aokaro;

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException("FAIL " + label);
    Console.WriteLine("PASS " + label);
}

static void WriteLine(Stream stream, string text)
{
    stream.Write(Encoding.ASCII.GetBytes(text + "\n"));
}

static void WriteUnicode(Stream stream, string text)
{
    var bytes = Encoding.UTF8.GetBytes(text);
    stream.WriteByte((byte)'X');
    Span<byte> length = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
    stream.Write(length);
    stream.Write(bytes);
}

static void WriteInt(Stream stream, int value)
{
    stream.WriteByte((byte)'J');
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
    stream.Write(bytes);
}

static byte[] Compress(byte[] data)
{
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        zlib.Write(data);
    return output.ToArray();
}

static byte[] PickleIndex(string name, int offset, int length)
{
    using var stream = new MemoryStream();
    stream.WriteByte(0x80);
    stream.WriteByte(2);
    stream.WriteByte((byte)'}');
    stream.WriteByte((byte)'(');
    WriteUnicode(stream, name);
    stream.WriteByte((byte)']');
    stream.WriteByte((byte)'(');
    WriteInt(stream, offset);
    WriteInt(stream, length);
    stream.WriteByte(0x86);
    stream.WriteByte((byte)'e');
    stream.WriteByte((byte)'u');
    stream.WriteByte((byte)'.');
    return stream.ToArray();
}

static void WriteRpa(string path)
{
    const int key = 0x12345678;
    var script = Encoding.UTF8.GetBytes("define config.save_directory = \"ArchiveGame\"\n");
    const int dataOffset = 34;
    int indexOffset = dataOffset + script.Length;
    var index = PickleIndex("script.rpy", dataOffset ^ key, script.Length ^ key);
    var payload = Compress(index);
    using var file = File.Create(path);
    file.Write(Encoding.ASCII.GetBytes($"RPA-3.0 {indexOffset:x16} {key:x8}\n"));
    file.Write(script);
    file.Write(payload);
}

static byte[] PickleDefine(string varname, string store, string code)
{
    using var stream = new MemoryStream();
    stream.WriteByte(0x80);
    stream.WriteByte(2);
    stream.WriteByte((byte)'c');
    WriteLine(stream, "copy_reg");
    WriteLine(stream, "_reconstructor");
    stream.WriteByte((byte)'c');
    WriteLine(stream, "__main__");
    WriteLine(stream, "Define");
    stream.WriteByte((byte)'c');
    WriteLine(stream, "__builtin__");
    WriteLine(stream, "object");
    stream.WriteByte((byte)'N');
    stream.WriteByte(0x87);
    stream.WriteByte((byte)'R');
    stream.WriteByte((byte)'}');
    stream.WriteByte((byte)'(');
    WriteUnicode(stream, "varname");
    WriteUnicode(stream, varname);
    WriteUnicode(stream, "store");
    WriteUnicode(stream, store);
    WriteUnicode(stream, "code");
    WriteUnicode(stream, code);
    stream.WriteByte((byte)'u');
    stream.WriteByte((byte)'b');
    stream.WriteByte((byte)'.');
    return stream.ToArray();
}

static void WriteRpyc(string path)
{
    var payload = Compress(PickleDefine("config.save_directory", "config", "\"CompiledGame\""));
    using var file = File.Create(path);
    file.Write(Encoding.ASCII.GetBytes("RENPY RPC2"));
    Span<byte> header = stackalloc byte[12];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 22);
    BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)payload.Length);
    file.Write(header);
    file.Write(payload);
}

var root = Path.Combine(AppContext.BaseDirectory, "scratch-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var rpy = Path.Combine(root, "rpy");
    Directory.CreateDirectory(rpy);
    File.WriteAllText(Path.Combine(rpy, "script.rpy"),
        "define config.save_directory = \"SourceGame\"\ndefine config.name = _(\"Test Game\")\n");
    var source = RenpyMetadata.Collect(rpy);
    Check(RenpyMetadata.Only(source, "save_directory") == "SourceGame", "RPY save_directory");
    Check(RenpyMetadata.Only(source, "name") == "Test Game", "RPY translated name");

    var rpa = Path.Combine(root, "rpa");
    Directory.CreateDirectory(rpa);
    WriteRpa(Path.Combine(rpa, "archive.rpa"));
    Check(RenpyMetadata.Only(RenpyMetadata.Collect(rpa), "save_directory") == "ArchiveGame", "RPA metadata");

    var rpyc = Path.Combine(root, "rpyc");
    Directory.CreateDirectory(rpyc);
    WriteRpyc(Path.Combine(rpyc, "script.rpyc"));
    Check(RenpyMetadata.Only(RenpyMetadata.Collect(rpyc), "save_directory") == "CompiledGame", "RPYC metadata");

    var ambiguous = new Dictionary<string, HashSet<string?>>
    {
        ["save_directory"] = new(StringComparer.Ordinal) { "One", "Two" },
    };
    Check(RenpyMetadata.Only(ambiguous, "save_directory") is null, "ambiguous values are ignored");

    var leveldb = Path.Combine(root, "leveldb");
    Directory.CreateDirectory(leveldb);
    const string id = "MarkerGame_123";
    File.WriteAllBytes(Path.Combine(leveldb, "000001.log"), Encoding.Unicode.GetBytes(id + "_tyrano_"));
    Check(EngineConfig.ContainsMarker(leveldb, id), "UTF-16 leveldb marker");
    File.WriteAllBytes(Path.Combine(leveldb, "000001.ldb"), Encoding.UTF8.GetBytes(id + "_tyrano_"));
    Check(EngineConfig.ContainsMarker(leveldb, id), "UTF-8 leveldb marker");
    Check(!EngineConfig.ContainsMarker(leveldb, "OtherGame"), "missing leveldb marker");
}
finally
{
    Directory.Delete(root, recursive: true);
}
Console.WriteLine("All engine tests passed.");
