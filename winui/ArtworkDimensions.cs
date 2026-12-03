// Copyright (c) 2026 Noyshi

using System.Buffers.Binary;

namespace Aokaro;

internal static class ArtworkDimensions
{
    internal static bool? Portrait(ReadOnlySpan<byte> image)
    {
        if (image.Length >= 24 && image[0] == 0x89 && image[12..16].SequenceEqual("IHDR"u8))
            return Compare(BigEndian(image, 16), BigEndian(image, 20));
        if (IsAvif(image))
        {
            int limit = Math.Min(image.Length, 256 * 1024);
            for (int offset = 4; offset <= limit - 16; offset++)
            {
                if (image[offset] == (byte)'i' && image[offset..(offset + 4)].SequenceEqual("ispe"u8) &&
                    BigEndian(image, offset - 4) == 20 && BigEndian(image, offset + 4) == 0)
                    return Compare(BigEndian(image, offset + 8), BigEndian(image, offset + 12));
            }
        }
        if (image.Length >= 30 && image[..4].SequenceEqual("RIFF"u8) && image[8..12].SequenceEqual("WEBP"u8))
        {
            if (image[12..16].SequenceEqual("VP8X"u8))
                return Compare(Little24(image[24..]) + 1, Little24(image[27..]) + 1);
            if (image[12..16].SequenceEqual("VP8L"u8) && image[20] == 0x2f)
            {
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(image[21..]);
                return Compare((bits & 0x3fff) + 1, ((bits >> 14) & 0x3fff) + 1);
            }
            if (image[12..16].SequenceEqual("VP8 "u8) && image[23..26].SequenceEqual(new byte[] { 0x9d, 1, 0x2a }))
                return Compare((uint)(BinaryPrimitives.ReadUInt16LittleEndian(image[26..]) & 0x3fff),
                    (uint)(BinaryPrimitives.ReadUInt16LittleEndian(image[28..]) & 0x3fff));
        }
        if (image.Length >= 4 && image[0] == 0xff && image[1] == 0xd8)
        {
            int offset = 2;
            while (offset + 4 <= image.Length && image[offset++] == 0xff)
            {
                byte marker = image[offset];
                if (marker == 0xff) continue;
                if (marker is 0xda or 0xd9) break;
                offset++;
                int length = BinaryPrimitives.ReadUInt16BigEndian(image[offset..]);
                if (length < 2 || length > image.Length - offset) break;
                if (marker is 0xc0 or 0xc1 or 0xc2 or 0xc3 or 0xc5 or 0xc6 or 0xc7 or
                    0xc9 or 0xca or 0xcb or 0xcd or 0xce or 0xcf && length >= 8)
                    return Compare(BinaryPrimitives.ReadUInt16BigEndian(image[(offset + 5)..]),
                        BinaryPrimitives.ReadUInt16BigEndian(image[(offset + 3)..]));
                offset += length;
            }
        }
        return null;
    }

    private static uint BigEndian(ReadOnlySpan<byte> image, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(image[offset..]);

    internal static bool IsAvif(ReadOnlySpan<byte> image)
    {
        if (image.Length < 16 || !image[4..8].SequenceEqual("ftyp"u8)) return false;
        var size = BigEndian(image, 0);
        if (size < 16 || size > image.Length) return false;
        if (image[8..12].SequenceEqual("avif"u8)) return true;
        for (int offset = 16; offset <= Math.Min(size, 128) - 4; offset += 4)
            if (image[offset..(offset + 4)].SequenceEqual("avif"u8)) return true;
        return false;
    }

    private static uint Little24(ReadOnlySpan<byte> data) => (uint)(data[0] | data[1] << 8 | data[2] << 16);

    private static bool? Compare(uint width, uint height) => width == 0 || height == 0 || width == height ? null : height > width;
}
