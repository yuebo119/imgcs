// 能力表与门面行为的一致性（ADR-022 决策 1）。
// 表是唯一事实源；本文件拦截「表声明了但入口不支持」与「入口支持但表未声明」两类漂移。
using ImgCs.Core.Capabilities;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Capability")]
public class CapabilityTableTests
{
    private const int Width = 16;
    private const int Height = 16;

    private static readonly ImageFormat[] Formats =
        Enum.GetValues<ImageFormat>().Where(format => format != ImageFormat.Unknown).ToArray();

    [Fact]
    public void Table_CoversEveryFormatInEnumOrder()
    {
        Assert.Equal(13, Formats.Length);
        var entries = CodecCapabilityTable.Entries;
        Assert.Equal(Formats.Length + 1, entries.Length);
        Assert.Equal(ImageFormat.Unknown, entries[0].Format);
        Assert.Equal(DecodeCapability.None, entries[0].Decode);
        Assert.Equal(EncodeCapability.None, entries[0].Encode);

        for (var i = 0; i < Formats.Length; i++)
        {
            Assert.Equal(Formats[i], entries[i + 1].Format);
            Assert.True(entries[i + 1].Decode.HasFlag(DecodeCapability.Info), $"{Formats[i]} 未声明 Info");
        }
    }

    [Fact]
    public void GeneralDecode_MatchesRgba8Bit()
    {
        foreach (var format in Formats)
        {
            // ANI 只解首帧、EXR 只走浮点入口，见下方独立断言。
            // ICO/CUR 的容器解码需要 IconFrame 构造流，行为由 IconTests 覆盖。
            if (format is ImageFormat.Ani or ImageFormat.Exr or ImageFormat.Ico or ImageFormat.Cur)
            {
                continue;
            }

            var stream = EncodeSample(format);
            var supported = CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Rgba8);
            var target = new byte[Width * Height * 4];

            var decoded = ImageCodec.TryDecodeInto(stream, target, Width * 4, out _, out var error);
            Assert.Equal(supported, decoded);
            if (!supported)
            {
                Assert.Equal(DecodeError.UnsupportedFeature, error);
            }
        }

        // EXR 只声明浮点入口，通用 RGBA8 路径必须显式拒绝。
        Assert.False(CodecCapabilityTable.SupportsDecode(ImageFormat.Exr, DecodeCapability.Rgba8));
        var exr = EncodeFloatSample(ImageFormat.Exr);
        Assert.False(ImageCodec.TryDecodeInto(exr, new byte[Width * Height * 4], Width * 4, out _, out var exrError));
        Assert.Equal(DecodeError.UnsupportedFeature, exrError);
    }

    [Fact]
    public void FloatEntry_MatchesFloat32Bit()
    {
        foreach (var format in new[] { ImageFormat.Tiff, ImageFormat.Exr })
        {
            Assert.True(CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Float32), $"{format} 未声明 Float32");
            var stream = EncodeFloatSample(format);
            Assert.True(ImageCodec.TryDecodeFloat(stream, out var pixels, out var info, out var error), $"{format}: {error}");
            Assert.Equal(Width, info.Width);
            Assert.Equal(Height, info.Height);
            Assert.Equal(Width * Height * 4, pixels.Length);
        }

        // 其余格式不声明 Float32：浮点入口必须拒绝，而不是按整数解码。
        var qoi = EncodeSample(ImageFormat.Qoi);
        Assert.False(ImageCodec.TryDecodeFloat(qoi, out _, out _, out var qoiError));
        Assert.Equal(DecodeError.UnsupportedFeature, qoiError);
    }

    [Fact]
    public void FloatDecode_SharesLimitsWithByteDomain()
    {
        // float 域与 byte 域共用同一套输入与尺寸上限（ADR-022 决策 2）。
        var tiff = EncodeFloatSample(ImageFormat.Tiff);
        var strict = new DecodeOptions { MaxEdge = 8 }; // 样本是 16x16

        Assert.False(ImageCodec.TryDecodeFloat(tiff, out _, out _, out var floatError, strict));
        Assert.Equal(DecodeError.DimensionTooLarge, floatError);

        var target = new float[Width * Height * 4];
        Assert.False(ImageCodec.TryDecodeFloatInto(tiff, target, Width * 4, out _, out var intoError, strict));
        Assert.Equal(DecodeError.DimensionTooLarge, intoError);

        // 目标容量按 float 个数校验。
        Assert.False(ImageCodec.TryDecodeFloatInto(tiff, new float[Width * 4], Width * 4, out _, out var smallError));
        Assert.Equal(DecodeError.DestinationTooSmall, smallError);
    }

    [Fact]
    public void OptionScopes_MatchDocumentedMatrix()
    {
        // 方向对 JPEG、PNG、TIFF 与 WebP 生效（ADR-036）；缩放只对 JPEG 生效（format-scope 2.1 与 FR-D-13/16）。
        foreach (var format in Formats)
        {
            Assert.Equal(
                format is ImageFormat.Jpeg or ImageFormat.Png or ImageFormat.Tiff or ImageFormat.Webp,
                CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Orientation));
            Assert.Equal(format == ImageFormat.Jpeg, CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Scale));
            Assert.Equal(format == ImageFormat.Png, CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Window));
            Assert.Equal(format == ImageFormat.Tiff, CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Pages));
            Assert.Equal(
                format is ImageFormat.Png or ImageFormat.Jpeg or ImageFormat.Tiff or ImageFormat.Webp,
                CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Metadata));
            Assert.Equal(
                format is ImageFormat.Gif or ImageFormat.Png or ImageFormat.Webp,
                CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Frames));

            // 本轮没有格式声明 Depth16：16 位源请求 16 位布局由门面显式拒绝（ADR-022 决策 3）。
            Assert.False(CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Depth16));
        }
    }

    [Fact]
    public void EncodeBits_MatchFacadeEntryPoints()
    {
        foreach (var format in Formats)
        {
            var expectedRgba8 = format is not (ImageFormat.Exr or ImageFormat.Ani);
            Assert.Equal(expectedRgba8, CodecCapabilityTable.SupportsEncode(format, EncodeCapability.Rgba8));

            Assert.Equal(
                format is ImageFormat.Tiff or ImageFormat.Exr,
                CodecCapabilityTable.SupportsEncode(format, EncodeCapability.Float32));
            Assert.Equal(
                format is ImageFormat.Gif or ImageFormat.Ico or ImageFormat.Cur or ImageFormat.Png or ImageFormat.Webp,
                CodecCapabilityTable.SupportsEncode(format, EncodeCapability.Frames));
            Assert.Equal(format == ImageFormat.Tiff, CodecCapabilityTable.SupportsEncode(format, EncodeCapability.Tiles));
            // ADR-026（2026-12-06 裁决）：WebP 有损编码公开并声明 Lossy；其余格式无有损编码。
            Assert.Equal(format == ImageFormat.Webp, CodecCapabilityTable.SupportsEncode(format, EncodeCapability.Lossy));
            // ADR-035（IR-02）：元数据写回只声明在 JPEG、PNG 与 WebP 的编码侧。
            Assert.Equal(
                format is ImageFormat.Jpeg or ImageFormat.Png or ImageFormat.Webp,
                CodecCapabilityTable.SupportsEncode(format, EncodeCapability.Metadata));
        }
    }

    private static byte[] EncodeSample(ImageFormat format)
    {
        var rgba = new byte[Width * Height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = 40;
            rgba[i + 1] = 80;
            rgba[i + 2] = 120;
            rgba[i + 3] = 255;
        }

        var buffer = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, format)];
        var written = 0;
        var ok = format switch
        {
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(rgba, Width, Height, Width * 4, BmpEncodeOptions.Default, buffer, out written, out _),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(rgba, Width, Height, Width * 4, TgaEncodeOptions.Default, buffer, out written, out _),
            ImageFormat.Pbm => ImageCodec.TryEncodePbm(rgba, Width, Height, Width * 4, PbmEncodeOptions.Default, buffer, out written, out _),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(rgba, Width, Height, Width * 4, buffer, out written, out _),
            ImageFormat.Gif => ImageCodec.TryEncodeGif(rgba, Width, Height, Width * 4, GifEncodeOptions.Default, buffer, out written, out _),
            ImageFormat.Png => ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, PngEncodeOptions.Default, buffer, out written, out _),
            ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, JpegEncodeOptions.Default, buffer, out written, out _),
            ImageFormat.Tiff => ImageCodec.TryEncodeTiff(rgba, Width, Height, Width * 4, TiffEncodeOptions.Default, buffer, out written, out _),
            ImageFormat.Webp => ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, buffer, out written, out _),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "该格式没有 8 位编码样本"),
        };

        Assert.True(ok, $"{format} 编码失败");
        return buffer.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeFloatSample(ImageFormat format)
    {
        var rgba = new float[Width * Height * 4];
        for (var i = 0; i < rgba.Length; i++)
        {
            rgba[i] = (i % 4) switch
            {
                0 => 0.25f,
                1 => 0.5f,
                2 => 0.75f,
                _ => 1.0f,
            };
        }

        var buffer = new byte[ImageCodec.GetMaxEncodedSizeFloat(Width, Height, format)];
        int written;
        var ok = format switch
        {
            ImageFormat.Tiff => ImageCodec.TryEncodeFloat(rgba, Width, Height, Width * 4, TiffFloatEncodeOptions.Default, buffer, out written, out _),
            ImageFormat.Exr => ImageCodec.TryEncodeFloat(rgba, Width, Height, Width * 4, ExrEncodeOptions.Default, buffer, out written, out _),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "该格式没有浮点编码样本"),
        };

        Assert.True(ok, $"{format} 浮点编码失败");
        return buffer.AsSpan(0, written).ToArray();
    }
}
