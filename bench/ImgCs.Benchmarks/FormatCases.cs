// 全格式基准用例：本库与对照实现（黑盒公开 API）同一语料、同轮采集（ADR-004）。
using ImgCs;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;

namespace ImgCs.Benchmarks;

/// <summary>本库解码用例：直写预分配的调用方缓冲。</summary>
internal sealed class OurDecodeCase : IBenchCase
{
    private readonly byte[] _encoded;
    private readonly byte[] _destination;
    private readonly int _stride;

    public OurDecodeCase(string caseName, byte[] encoded, int width, int height)
    {
        CaseName = caseName;
        _encoded = encoded;
        _stride = width * 4;
        _destination = new byte[_stride * height];
    }

    public string CaseName { get; }

    public byte[] Run()
    {
        if (!ImageCodec.TryDecodeInto(_encoded, _destination, _stride, out _, out var error, DecodeOptions.Default))
        {
            throw new InvalidOperationException($"decode failed: {error}");
        }

        return _destination;
    }
}

/// <summary>对照解码用例：使用其公开 API 解码到新缓冲。</summary>
internal sealed class ReferenceDecodeCase : IBenchCase
{
    private readonly byte[] _encoded;

    public ReferenceDecodeCase(string caseName, byte[] encoded)
    {
        CaseName = caseName;
        _encoded = encoded;
    }

    public string CaseName { get; }

    public byte[] Run()
    {
        using var image = Image.Load<Rgba32>(new MemoryStream(_encoded));
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }
}

/// <summary>本库编码用例。</summary>
internal sealed class OurEncodeCase : IBenchCase
{
    private readonly byte[] _rgba;
    private readonly int _width;
    private readonly int _height;
    private readonly ImageFormat _format;
    private readonly JpegEncodeOptions _jpegOptions;
    private readonly TiffEncodeOptions _tiffOptions;
    private readonly TgaEncodeOptions _tgaOptions;
    private readonly byte[] _destination;

    public OurEncodeCase(string caseName, byte[] rgba, int width, int height, ImageFormat format,
        JpegEncodeOptions jpegOptions = default, TiffEncodeOptions tiffOptions = default, TgaEncodeOptions tgaOptions = default)
    {
        CaseName = caseName;
        _rgba = rgba;
        _width = width;
        _height = height;
        _format = format;
        _jpegOptions = jpegOptions;
        _tiffOptions = tiffOptions;
        _tgaOptions = tgaOptions;
        var bound = ImageCodec.GetMaxEncodedSize(width, height, format);
        _destination = new byte[Math.Max(bound, 1024)];
    }

    public string CaseName { get; }

    private byte[]? _product;

    public byte[] Run()
    {
        if (!TryEncode(_rgba, _width, _height, _width * 4, _destination, out var written, out var error))
        {
            if (error == EncodeError.DestinationTooSmall)
            {
                var bigger = new byte[written + (written / 4) + 1024];
                if (!TryEncode(_rgba, _width, _height, _width * 4, bigger, out written, out error))
                {
                    throw new InvalidOperationException($"encode failed: {error}");
                }

                return bigger;
            }

            throw new InvalidOperationException($"encode failed: {error}");
        }

        // 产物切片在预热轮建立，后续轮直接复用，避免把拷贝计入计时
        if (_product is null || _product.Length != written) _product = _destination.AsSpan(0, written).ToArray();
        return _product;
    }

    private bool TryEncode(byte[] rgba, int width, int height, int stride, byte[] destination,
        out int written, out EncodeError error)
    {
        return _format switch
        {
            ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(rgba, width, height, stride, _jpegOptions, destination, out written, out error),
            ImageFormat.Png => ImageCodec.TryEncodePng(rgba, width, height, stride, PngEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Gif => ImageCodec.TryEncodeGif(rgba, width, height, stride, GifEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(rgba, width, height, stride, BmpEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Tiff => ImageCodec.TryEncodeTiff(rgba, width, height, stride, _tiffOptions, destination, out written, out error),
            ImageFormat.Webp => ImageCodec.TryEncodeWebp(rgba, width, height, stride, destination, out written, out error),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(rgba, width, height, stride, destination, out written, out error),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(rgba, width, height, stride, _tgaOptions, destination, out written, out error),
            ImageFormat.Pbm => ImageCodec.TryEncodePbm(rgba, width, height, stride, PbmEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(_format)),
        };
    }
}

/// <summary>对照编码用例。</summary>
internal sealed class ReferenceEncodeCase : IBenchCase
{
    private readonly byte[] _rgba;
    private readonly int _width;
    private readonly int _height;
    private readonly IImageEncoder _encoder;

    public ReferenceEncodeCase(string caseName, byte[] rgba, int width, int height, IImageEncoder encoder)
    {
        CaseName = caseName;
        _rgba = rgba;
        _width = width;
        _height = height;
        _encoder = encoder;
    }

    public string CaseName { get; }

    public byte[] Run()
    {
        using var image = Image.LoadPixelData<Rgba32>(_rgba, _width, _height);
        using var stream = new MemoryStream();
        image.Save(stream, _encoder);
        return stream.ToArray();
    }
}

/// <summary>Sdcb 第三实现解码用例（MATRIX_IMPLS=3 三侧同批采集；不支持格式在构造侧由调用方跳过）。</summary>
internal sealed class SdcbDecodeCase : IBenchCase
{
    private readonly byte[] _encoded;

    public SdcbDecodeCase(string caseName, byte[] encoded)
    {
        CaseName = caseName;
        _encoded = encoded;
    }

    public string CaseName { get; }

    public byte[] Run()
    {
        using var decoded = Sdcb.SimdCodecs.ImageCodecs.Decode(_encoded, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        // 只测耗时：产物对拍走本库与 ImageSharp 侧，Sdcb 侧返回空
        return Array.Empty<byte>();
    }
}

/// <summary>Sdcb 第三实现编码用例（耗时口径；产物不做对拍）。</summary>
internal sealed class SdcbEncodeCase : IBenchCase
{
    private readonly byte[] _rgba;
    private readonly int _width;
    private readonly int _height;
    private readonly int _stride;
    private readonly Sdcb.SimdCodecs.Abstractions.ImageFormat _format;
    private readonly Sdcb.SimdCodecs.Abstractions.EncodeOptions? _options;

    public SdcbEncodeCase(string caseName, byte[] rgba, int width, int height,
        Sdcb.SimdCodecs.Abstractions.ImageFormat format, Sdcb.SimdCodecs.Abstractions.EncodeOptions? options)
    {
        CaseName = caseName;
        _rgba = rgba;
        _width = width;
        _height = height;
        _stride = width * 4;
        _format = format;
        _options = options;
    }

    public string CaseName { get; }

    public byte[] Run()
    {
        using var stream = new MemoryStream();
        Sdcb.SimdCodecs.ImageCodecs.Encode(_rgba, _width, _height, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32,
            _format, stream, _stride, _options, metadata: null, cancellationToken: default);
        return stream.ToArray();
    }
}

internal static class ReferenceEncoders
{
    public static IImageEncoder Jpeg(int quality) => new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = quality };

    public static IImageEncoder Png(bool interlaced) => new SixLabors.ImageSharp.Formats.Png.PngEncoder
    {
        InterlaceMethod = interlaced
            ? SixLabors.ImageSharp.Formats.Png.PngInterlaceMode.Adam7
            : SixLabors.ImageSharp.Formats.Png.PngInterlaceMode.None,
    };

    public static IImageEncoder Gif() => new SixLabors.ImageSharp.Formats.Gif.GifEncoder();

    public static IImageEncoder Bmp() => new SixLabors.ImageSharp.Formats.Bmp.BmpEncoder();

    public static IImageEncoder Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression compression) =>
        new SixLabors.ImageSharp.Formats.Tiff.TiffEncoder { Compression = compression };

    public static IImageEncoder Tga(bool rle) => new SixLabors.ImageSharp.Formats.Tga.TgaEncoder
    {
        BitsPerPixel = SixLabors.ImageSharp.Formats.Tga.TgaBitsPerPixel.Pixel24,
        Compression = rle
            ? SixLabors.ImageSharp.Formats.Tga.TgaCompression.RunLength
            : SixLabors.ImageSharp.Formats.Tga.TgaCompression.None,
    };

    public static IImageEncoder Qoi() => new SixLabors.ImageSharp.Formats.Qoi.QoiEncoder();

    /// <summary>PBM 位图二进制形态（P4，1 位），与基线 PBM 键流形态（1 位 P4）一致（未决 13 处置）。</summary>
    public static IImageEncoder Pbm() => new SixLabors.ImageSharp.Formats.Pbm.PbmEncoder
    {
        ColorType = SixLabors.ImageSharp.Formats.Pbm.PbmColorType.BlackAndWhite,
        Encoding = SixLabors.ImageSharp.Formats.Pbm.PbmEncoding.Binary,
    };

    /// <summary>PBM 彩色 ASCII 形态（P3），与基线 PBM-ascii 键流形态一致。</summary>
    public static IImageEncoder PbmPlain() => new SixLabors.ImageSharp.Formats.Pbm.PbmEncoder
    {
        ColorType = SixLabors.ImageSharp.Formats.Pbm.PbmColorType.Rgb,
        Encoding = SixLabors.ImageSharp.Formats.Pbm.PbmEncoding.Plain,
    };

    /// <summary>PBM 灰度二进制形态（P5），仅编码键对照用：保持与历史批（0.27/0.43 口径）同一对照产物形态，与 dec 键的 P4 流配置解耦。</summary>
    public static IImageEncoder PbmGrayBinary() => new SixLabors.ImageSharp.Formats.Pbm.PbmEncoder
    {
        ColorType = SixLabors.ImageSharp.Formats.Pbm.PbmColorType.Grayscale,
        Encoding = SixLabors.ImageSharp.Formats.Pbm.PbmEncoding.Binary,
    };

    public static IImageEncoder Webp(bool lossless) => new SixLabors.ImageSharp.Formats.Webp.WebpEncoder
    {
        FileFormat = lossless
            ? SixLabors.ImageSharp.Formats.Webp.WebpFileFormatType.Lossless
            : SixLabors.ImageSharp.Formats.Webp.WebpFileFormatType.Lossy,
        Quality = 85,
    };

}
