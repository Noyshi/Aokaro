// Copyright (c) 2026 Noyshi

using System.Runtime.InteropServices;
using SkiaSharp;
using Windows.Graphics.Imaging;

namespace Aokaro;

internal static class ArtworkEncoding
{
    private const long MaxSourcePixels = 25_000_000;

    internal static bool IsWebp(ReadOnlySpan<byte> bytes) => bytes.Length >= 12 &&
        bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8);

    internal static async Task<byte[]?> ToWebp(byte[] bytes, int longestSide, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var encoded = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(encoded);
        if (codec is not null)
        {
            var size = codec.Info;
            if ((long)size.Width * size.Height > MaxSourcePixels) return null;
            if (IsWebp(bytes) && Math.Max(size.Width, size.Height) <= longestSide && bytes.Length <= 350_000) return bytes;
            using var original = SKBitmap.Decode(codec);
            if (original is null) return null;
            var (width, height) = TargetSize(original.Width, original.Height, longestSide);
            if (width == original.Width && height == original.Height)
            {
                var compressed = Encode(original, bytes.Length);
                return IsWebp(bytes) && (compressed is null || compressed.Length >= bytes.Length) ? bytes : compressed;
            }
            using var resized = original.Resize(new SKImageInfo(width, height, original.ColorType, original.AlphaType, original.ColorSpace),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
            return resized is null ? null : Encode(resized, bytes.Length);
        }

        if (!ArtworkDimensions.IsAvif(bytes)) return null;
        try
        {
            using var memory = new MemoryStream(bytes, writable: false);
            using var stream = memory.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellation).ConfigureAwait(false);
            if ((long)decoder.PixelWidth * decoder.PixelHeight > MaxSourcePixels) return null;
            var (width, height) = TargetSize((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight, longestSide);
            var transform = new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height };
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb)
                .AsTask(cancellation).ConfigureAwait(false);
            var buffer = pixels.DetachPixelData();
            if (buffer.Length != 4 * width * height) return null;
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            Marshal.Copy(buffer, 0, bitmap.GetPixels(), buffer.Length);
            return Encode(bitmap, bytes.Length);
        }
        catch (Exception error) when (error is COMException or ArgumentException or IOException or InvalidOperationException) { return null; }
    }

    internal static async Task<(byte[] Pixels, int Width, int Height)?> ReadWebpPixels(
        string path, int longestSide, CancellationToken cancellation)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is <= 0 or > (12 << 20)) return null;
        var bytes = await File.ReadAllBytesAsync(path, cancellation).ConfigureAwait(false);
        if (!IsWebp(bytes)) return null;
        using var encoded = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(encoded);
        if (codec is null || (long)codec.Info.Width * codec.Info.Height > MaxSourcePixels) return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var original = SKBitmap.Decode(codec, info);
        if (original is null) return null;
        var (width, height) = TargetSize(original.Width, original.Height, longestSide);
        using var resized = width == original.Width && height == original.Height ? null :
            original.Resize(new SKImageInfo(width, height, info.ColorType, info.AlphaType),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
        var bitmap = resized ?? original;
        return (bitmap.Bytes, bitmap.Width, bitmap.Height);
    }

    private static (int Width, int Height) TargetSize(int width, int height, int longestSide)
    {
        double scale = Math.Min(1d, (double)longestSide / Math.Max(width, height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    private static byte[]? Encode(SKBitmap bitmap, int inputSize)
    {
        using var pixmap = bitmap.PeekPixels();
        using var webp = SKWebpEncoder.Encode(pixmap, new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, 82));
        if (webp is not null && webp.Size > inputSize)
        {
            using var smaller = SKWebpEncoder.Encode(pixmap, new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, 72));
            if (smaller is not null && smaller.Size < webp.Size) return smaller.ToArray();
        }
        return webp?.ToArray();
    }
}
