// Copyright (c) 2026 Noyshi

using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Aokaro;

internal static class EmbeddedAssets
{
    internal static BitmapImage Image(string name, int decodeWidth = 0)
    {
        using var source = Open("Images", name);
        using var stream = source.AsRandomAccessStream();
        var image = new BitmapImage { DecodePixelWidth = decodeWidth };
        image.SetSource(stream);
        return image;
    }

    internal static async Task<ImageSource> LogoAsync(double size)
    {
        using var source = Open("Images", "Aokaro.svg");
        using var stream = source.AsRandomAccessStream();
        var logo = new SvgImageSource { RasterizePixelWidth = size, RasterizePixelHeight = size };
        if (await logo.SetSourceAsync(stream) == SvgImageSourceLoadStatus.Success) return logo;

        using var png = Open("Images", "Aokaro.png");
        using var fallback = png.AsRandomAccessStream();
        var image = new BitmapImage { DecodePixelWidth = (int)size, DecodePixelType = DecodePixelType.Logical };
        await image.SetSourceAsync(fallback);
        return image;
    }

    internal static Stream Open(string group, string name) =>
        typeof(EmbeddedAssets).Assembly.GetManifestResourceStream($"Aokaro.{group}.{name}")
            ?? throw new FileNotFoundException($"缺少内置资源 {name}。");

    // The .NET Windows apphost uses 32512 for the ApplicationIcon group.
    internal static nint LoadAppIcon() => LoadIconW(GetModuleHandleW(0), 32512);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetModuleHandleW(nint name);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadIconW(nint module, nint name);
}
