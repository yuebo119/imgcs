// 首帧/首图统一入口（ADR-036）：多页 TIFF 第 0 页、动画 WebP 首帧、静态图等价 TryDecode。
using System.Buffers.Binary;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Capability")]
public class FirstFrameTests
{
    private static byte[] SolidRgba(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = r;
            rgba[i + 1] = g;
            rgba[i + 2] = b;
            rgba[i + 3] = a;
        }

        return rgba;
    }

    private static byte[] PatternRgba(int width, int height, int seed)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                rgba[offset] = (byte)(x * 31 + seed & 0xFF);
                rgba[offset + 1] = (byte)(y * 17 + seed * 3 & 0xFF);
                rgba[offset + 2] = (byte)((x + y) * 13 + seed * 7 & 0xFF);
                rgba[offset + 3] = (byte)(x == 0 && y == 0 ? 128 : 255);
            }
        }

        return rgba;
    }

    private static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        var buffer = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, buffer, out var written, out var error), error.ToString());
        return buffer.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeWebp(byte[] rgba, int width, int height)
    {
        var buffer = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, buffer, out var written, out var error), error.ToString());
        return buffer.AsSpan(0, written).ToArray();
    }

    /// <summary>手工封装动画 WebP（VP8X + ANIM + ANMF，帧数据为本库无损编码的 VP8L 子块）。</summary>
    private static byte[] BuildAnimatedWebp(int width, int height, byte[][] frames)
    {
        var body = new MemoryStream();
        var vp8x = new byte[10];
        vp8x[0] = 0x02; // animation 标志
        WriteUInt24(vp8x, 4, width - 1);
        WriteUInt24(vp8x, 7, height - 1);
        WriteRiffChunk(body, "VP8X"u8, vp8x);
        WriteRiffChunk(body, "ANIM"u8, new byte[6]);

        foreach (var frame in frames)
        {
            var frameWebp = EncodeWebp(frame, width, height);
            var frameChunk = ExtractVp8lChunk(frameWebp);
            var anmf = new byte[16 + frameChunk.Length + (frameChunk.Length & 1)];
            WriteUInt24(anmf, 6, width - 1);
            WriteUInt24(anmf, 9, height - 1);
            WriteUInt24(anmf, 12, 10);
            anmf[15] = 0x02; // 直接覆盖画布
            frameChunk.CopyTo(anmf.AsSpan(16));
            WriteRiffChunk(body, "ANMF"u8, anmf);
        }

        var bodyBytes = body.ToArray();
        using var output = new MemoryStream();
        output.Write("RIFF"u8);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(4 + bodyBytes.Length));
        output.Write(size);
        output.Write("WEBP"u8);
        output.Write(bodyBytes);
        return output.ToArray();
    }

    private static byte[] ExtractVp8lChunk(byte[] webp)
    {
        var position = 12;
        while (position + 8 <= webp.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(position + 4));
            if (webp.AsSpan(position, 4).SequenceEqual("VP8L"u8))
            {
                var padded = (int)size + ((int)size & 1);
                return webp.AsSpan(position, 8 + padded).ToArray();
            }

            position += 8 + (int)size + ((int)size & 1);
        }

        throw new InvalidOperationException("编码产物里没有 VP8L 子块");
    }

    private static void WriteRiffChunk(Stream stream, ReadOnlySpan<byte> fourCc, byte[] payload)
    {
        stream.Write(fourCc);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)payload.Length);
        stream.Write(size);
        stream.Write(payload);
        if ((payload.Length & 1) != 0) stream.WriteByte(0);
    }

    private static void WriteUInt24(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
    }

    /// <summary>把第二个 ANMF 的子块 fourCC 改坏，使全帧枚举失败但首帧仍合法。</summary>
    private static byte[] CorruptSecondAnmf(byte[] webp)
    {
        var copy = webp.ToArray();
        var position = 12;
        var anmfCount = 0;
        while (position + 8 <= copy.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(position + 4));
            if (copy.AsSpan(position, 4).SequenceEqual("ANMF"u8))
            {
                anmfCount++;
                if (anmfCount == 2)
                {
                    var subChunk = position + 8 + 16;
                    Assert.True(copy.AsSpan(subChunk, 4).SequenceEqual("VP8L"u8), "第二帧子块不是 VP8L");
                    copy[subChunk] = (byte)'X';
                    return copy;
                }
            }

            position += 8 + (int)size + ((int)size & 1);
        }

        throw new InvalidOperationException("未找到第二个 ANMF");
    }

    [Fact]
    public void StaticPng_MatchesTryDecode()
    {
        const int width = 5;
        const int height = 3;
        var png = EncodePng(PatternRgba(width, height, 1), width, height);

        Assert.True(ImageCodec.TryDecode(png, out var expected, out var expectedInfo, out var e0), e0.ToString());
        Assert.True(ImageCodec.TryDecodeFirstFrame(png, out var actual, out var info, out var error), error.ToString());
        Assert.Equal(expectedInfo, info);
        Assert.Equal(expected, actual);

        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeFirstFrameInto(png, destination, width * 4, out var intoInfo, out var intoError), intoError.ToString());
        Assert.Equal(expectedInfo, intoInfo);
        Assert.Equal(expected, destination);
    }

    [Fact]
    public void StaticWebp_MatchesTryDecode()
    {
        const int width = 4;
        const int height = 3;
        var webp = EncodeWebp(PatternRgba(width, height, 2), width, height);

        Assert.True(ImageCodec.TryDecode(webp, out var expected, out var expectedInfo, out var e0), e0.ToString());
        Assert.True(ImageCodec.TryDecodeFirstFrame(webp, out var actual, out var info, out var error), error.ToString());
        Assert.Equal(expectedInfo, info);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void MultiPageTiff_ReturnsPageZero()
    {
        const int width = 4;
        const int height = 3;
        var page0 = SolidRgba(width, height, 200, 10, 10);
        var page1 = SolidRgba(width, height, 10, 200, 10);
        var tiff = MultiPageTiffWriter.Write([(Rgb(page0), width, height), (Rgb(page1), width, height)]);

        Assert.True(ImageCodec.TryDecodeFirstFrame(tiff, out var pixels, out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Tiff, info.Format);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        for (var i = 0; i < width * height; i++)
        {
            Assert.Equal(200, pixels[i * 4]);
            Assert.Equal(10, pixels[i * 4 + 1]);
            Assert.Equal(10, pixels[i * 4 + 2]);
            Assert.Equal(255, pixels[i * 4 + 3]);
        }

        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeFirstFrameInto(tiff, destination, width * 4, out var intoInfo, out var intoError), intoError.ToString());
        Assert.Equal(info, intoInfo);
        Assert.Equal(pixels, destination);

        // Rgb24 布局：输出 3 字节/像素，对应页 0。
        var rgbOptions = new DecodeOptions { PixelFormat = PixelFormat.Rgb24 };
        Assert.True(ImageCodec.TryDecodeFirstFrame(tiff, out var rgb, out _, out var rgbError, rgbOptions), rgbError.ToString());
        Assert.Equal(width * height * 3, rgb.Length);
        for (var i = 0; i < width * height; i++)
        {
            Assert.Equal(200, rgb[i * 3]);
            Assert.Equal(10, rgb[i * 3 + 1]);
            Assert.Equal(10, rgb[i * 3 + 2]);
        }

        // 单页入口的多页契约保持不变（ADR-027 §5）。
        Assert.False(ImageCodec.TryDecode(tiff, out _, out _, out var strictError));
        Assert.Equal(DecodeError.UnsupportedFeature, strictError);
    }

    private static byte[] Rgb(byte[] rgba)
    {
        var rgb = new byte[rgba.Length / 4 * 3];
        for (var i = 0; i < rgba.Length / 4; i++)
        {
            rgb[i * 3] = rgba[i * 4];
            rgb[i * 3 + 1] = rgba[i * 4 + 1];
            rgb[i * 3 + 2] = rgba[i * 4 + 2];
        }

        return rgb;
    }

    [Fact]
    public void ReadInfo_MultiPageTiff_ReturnsFirstPageDimensions()
    {
        var tiff = MultiPageTiffWriter.Write([(Rgb(SolidRgba(6, 4, 1, 2, 3)), 6, 4), (Rgb(SolidRgba(3, 9, 4, 5, 6)), 3, 9)]);

        Assert.True(ImageCodec.TryReadInfo(tiff, out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Tiff, info.Format);
        Assert.Equal(6, info.Width);
        Assert.Equal(4, info.Height);
        Assert.Equal(1, info.FrameCount); // 页数不走 FrameCount，多页查询走 TryReadPageCount（ADR-036 约定）
    }

    [Fact]
    public void AnimatedWebp_FirstFrame_MatchesEnumerateFrames()
    {
        const int width = 4;
        const int height = 3;
        var first = PatternRgba(width, height, 3);
        var second = SolidRgba(width, height, 9, 8, 7);
        var webp = BuildAnimatedWebp(width, height, [first, second]);

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(webp, frames, out var canvasInfo, out var f0), f0.ToString());
        Assert.Equal(2, frames.Count);
        Assert.Equal(width, canvasInfo.Width);

        Assert.True(ImageCodec.TryDecodeFirstFrame(webp, out var actual, out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Webp, info.Format);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(2, info.FrameCount);
        Assert.Equal(frames[0].Pixels.ToArray(), actual);

        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeFirstFrameInto(webp, destination, width * 4, out var intoInfo, out var intoError), intoError.ToString());
        Assert.Equal(info, intoInfo);
        Assert.Equal(actual, destination);

        // 单页/像素入口的动画 WebP 契约保持不变（ADR-032）。
        Assert.False(ImageCodec.TryDecode(webp, out _, out _, out var strictError));
        Assert.Equal(DecodeError.UnsupportedFeature, strictError);
    }

    [Fact]
    public void AnimatedWebp_SkipsMalformedLaterFrame()
    {
        const int width = 3;
        const int height = 2;
        var first = SolidRgba(width, height, 40, 50, 60);
        var second = SolidRgba(width, height, 70, 80, 90);
        var valid = BuildAnimatedWebp(width, height, [first, second]);
        var corrupted = CorruptSecondAnmf(valid);

        // 后续帧损坏：全帧枚举失败，首帧入口只解首个 ANMF 仍成功。
        var frames = new List<AnimationFrame>();
        Assert.False(ImageCodec.TryEnumerateFrames(corrupted, frames, out _, out _));

        Assert.True(ImageCodec.TryDecodeFirstFrame(corrupted, out var pixels, out var info, out var error), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(first, pixels);
    }

    [Fact]
    public void AnimatedWebp_Rgb24Layout_MatchesRgbaConversion()
    {
        const int width = 3;
        const int height = 2;
        var first = PatternRgba(width, height, 5);
        var second = SolidRgba(width, height, 1, 2, 3);
        var webp = BuildAnimatedWebp(width, height, [first, second]);

        Assert.True(ImageCodec.TryDecodeFirstFrame(webp, out var rgba, out _, out var e0), e0.ToString());
        var options = new DecodeOptions { PixelFormat = PixelFormat.Rgb24 };
        Assert.True(ImageCodec.TryDecodeFirstFrame(webp, out var rgb, out var info, out var e1, options), e1.ToString());
        Assert.Equal(width * height * 3, rgb.Length);
        for (var i = 0; i < width * height; i++)
        {
            Assert.Equal(rgba[i * 4], rgb[i * 3]);
            Assert.Equal(rgba[i * 4 + 1], rgb[i * 3 + 1]);
            Assert.Equal(rgba[i * 4 + 2], rgb[i * 3 + 2]);
        }

        var destination = new byte[width * height * 3];
        Assert.True(ImageCodec.TryDecodeFirstFrameInto(webp, destination, width * 3, out var intoInfo, out var intoError, options), intoError.ToString());
        Assert.Equal(info, intoInfo);
        Assert.Equal(rgb, destination);
    }

    [Fact]
    public void AnimatedWebp_CancelledToken_ReturnsCancelled()
    {
        const int width = 2;
        const int height = 2;
        var webp = BuildAnimatedWebp(width, height, [SolidRgba(width, height, 1, 2, 3)]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var options = new DecodeOptions { CancellationToken = cts.Token };

        Assert.False(ImageCodec.TryDecodeFirstFrame(webp, out _, out _, out var error, options));
        Assert.Equal(DecodeError.Cancelled, error);
        Assert.False(ImageCodec.TryDecodeFirstFrameInto(webp, new byte[width * height * 4], width * 4, out _, out var intoError, options));
        Assert.Equal(DecodeError.Cancelled, intoError);
    }

    [Fact]
    public void Into_TooSmall_ReturnsDestinationTooSmall()
    {
        const int width = 3;
        const int height = 2;
        var tiff = MultiPageTiffWriter.Write([(Rgb(SolidRgba(width, height, 1, 2, 3)), width, height), (Rgb(SolidRgba(width, height, 4, 5, 6)), width, height)]);
        Assert.False(ImageCodec.TryDecodeFirstFrameInto(tiff, new byte[width * 4], width * 4, out _, out var tiffError));
        Assert.Equal(DecodeError.DestinationTooSmall, tiffError);

        var webp = BuildAnimatedWebp(width, height, [SolidRgba(width, height, 1, 2, 3), SolidRgba(width, height, 4, 5, 6)]);
        Assert.False(ImageCodec.TryDecodeFirstFrameInto(webp, new byte[width * 4], width * 4, out _, out var webpError));
        Assert.Equal(DecodeError.DestinationTooSmall, webpError);
    }

    [Fact]
    public void InvalidInput_ReportsExpectedErrors()
    {
        Assert.False(ImageCodec.TryDecodeFirstFrame([], out _, out _, out var emptyError));
        Assert.Equal(DecodeError.Truncated, emptyError);

        Assert.False(ImageCodec.TryDecodeFirstFrame([1, 2, 3, 4], out _, out _, out var unknownError));
        Assert.Equal(DecodeError.InvalidSignature, unknownError);
    }
}
