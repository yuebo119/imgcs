// README 代码块的编译样本（D-7）：与 README 中的示例逐段对应，只补上示例上下文里
// 省略的局部变量（data/rgba/width 等），调用形态保持与文档一致。
// 门禁：dotnet build tests/ImgCs.DocSamples 必须通过；README 改示例时同步本文件。
using ImgCs;
using ImgCs.Imaging;

namespace ImgCs.DocSamples;

public static class ReadmeSamples
{
    // 「解码安全上限」
    public static bool DecodeWithLimits(byte[] data, byte[] destination, int stride)
    {
        var options = new DecodeOptions
        {
            MaxInputBytes = 16 * 1024 * 1024,
            MaxEdge = 4096,
            MaxPixels = 8_000_000,
        };

        return ImageCodec.TryDecodeInto(data, destination, stride, out _, out _, options);
    }

    // 「解码输出布局」
    public static bool DecodeLayouts(byte[] data, int width, int height)
    {
        var rgb24 = new byte[width * height * 3];
        if (!ImageCodec.TryDecodeInto(data, rgb24, width * 3, out _, out _, new DecodeOptions { PixelFormat = PixelFormat.Rgb24 }))
        {
            return false;
        }

        var rgba64 = new byte[width * height * 8];
        return ImageCodec.TryDecodeInto(data, rgba64, width * 8, out _, out _, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 });
    }

    // 「元数据」与「按 EXIF 方向自动转正」
    public static bool ReadMetadataAndOrientation(byte[] data, byte[] pixels, int stride)
    {
        if (!ImageCodec.TryReadMetadata(data, out var metadata, out _))
        {
            return false;
        }

        _ = metadata.HasIccProfile;
        _ = metadata.Orientation;
        return ImageCodec.TryDecodeInto(data, pixels, stride, out _, out _, new DecodeOptions { ApplyOrientation = true });
    }

    // 「区域解码」
    public static bool DecodeRegion(byte[] data)
    {
        var region = new PixelRegion(x: 16, y: 16, width: 64, height: 64);
        var pixels = new byte[region.Width * region.Height * 4];
        return ImageCodec.TryDecodeRegion(data, region, pixels, region.Width * 4, out _, out _);
    }

    // 「编码入口」：RGBA8 与 BGRA32 源布局
    public static bool EncodePng(byte[] rgba, int width, int height, int stride)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
        var output = new byte[bound];
        return ImageCodec.TryEncodePng(rgba, width, height, stride, PngEncodeOptions.Default, output, out _, out _);
    }

    public static bool EncodePngFromBgra(byte[] bgra, int width, int height, int stride)
    {
        var output = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png)];
        return ImageCodec.TryEncodePng(
            bgra, width, height, stride, PngEncodeOptions.Default, output, out _, out _, PixelFormat.Bgra32);
    }

    // 「浮点入口（EXR 与 TIFF）」
    public static bool EncodeFloatExr(float[] pixels, int width, int height)
    {
        var product = new byte[ImageCodec.GetMaxEncodedSizeFloat(width, height, ImageFormat.Exr)];
        if (!ImageCodec.TryEncodeFloat(pixels, width, height, width * 4, ExrEncodeOptions.Default, product, out var written, out _))
        {
            return false;
        }

        return ImageCodec.TryDecodeFloat(product.AsSpan(0, written), out _, out _, out _);
    }

    // 「图像处理」：Resize 与解码后直接喂滤镜
    public static bool ResizeAndFilter(byte[] rgba, int width, int height, int newWidth, int newHeight)
    {
        var scaled = new byte[newWidth * newHeight * 4];
        if (!ImageOps.Resize(new ImageView(rgba, width, height, width * 4), scaled, newWidth, newHeight, newWidth * 4, ResizeOptions.Default, out _))
        {
            return false;
        }

        var gray = new byte[scaled.Length];
        return ImageOps.Grayscale(new ImageView(scaled, newWidth, newHeight, newWidth * 4), gray, newWidth * 4, out _);
    }

    // 「PNG 有损调色板」
    public static bool EncodePalettePng(byte[] rgba, int width, int height)
    {
        var options = new PngEncodeOptions { PaletteColors = 64, Dither = true };
        var output = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png)];
        return ImageCodec.TryEncodePng(rgba, width, height, width * 4, options, output, out _, out _);
    }

    // 「TIFF 平铺与浮点」
    public static bool EncodeTiledTiff(byte[] rgba, int width, int height)
    {
        var options = new TiffEncodeOptions { Tiling = true, TileWidth = 128, Compression = TiffCompression.Deflate };
        var product = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff)];
        return ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, options, product, out _, out _);
    }

    // 「流式解码」
    public static bool DecodeStream(Stream input)
    {
        return ImageCodec.TryDecodeStream(input, out _, out _, out _);
    }

    // 「ResizeToMode」：四个 mode 都写满目标
    public static bool ResizeToModeCrop(byte[] rgba, int width, int height, int targetWidth, int targetHeight)
    {
        var destination = new byte[targetWidth * targetHeight * 4];
        return ImageOps.ResizeToMode(
            new ImageView(rgba, width, height, width * 4),
            destination,
            targetWidth,
            targetHeight,
            targetWidth * 4,
            ResizeMode.Crop,
            ResizeOptions.Default,
            out _,
            out _,
            out _);
    }
}
