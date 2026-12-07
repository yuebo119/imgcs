using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

/// <summary>
/// 错误语义六条规则（FR-10 / ADR-032 §4）：能力边界与数据损坏必须可区分。
/// 逐条给出公开入口的代表性输入；更细的格式内部用例见各格式测试。
/// </summary>
[Trait("Category", "Robustness")]
public class ErrorSemanticsTests
{
    [Fact]
    public void EmptyInput_IsTruncated()
    {
        Assert.False(ImageCodec.TryDecode([], out _, out _, out var error));
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void UnknownMagic_IsInvalidSignature()
    {
        Assert.False(ImageCodec.TryDecode([0x00, 0x01, 0x02, 0x03], out _, out _, out var error));
        Assert.Equal(DecodeError.InvalidSignature, error);
    }

    [Fact]
    public void TruncatedPng_IsTruncated()
    {
        var png = PngTestWriter.Build16BitGray(4, 1, [0, 1, 2, 3]);
        Assert.False(ImageCodec.TryDecode(png.AsSpan(0, png.Length - 10), out _, out _, out var error));
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void TwelveBitJpeg_IsUnsupportedFeature()
    {
        var jpeg = JpegFixtures.Encode(16, 16);
        var sof = FindMarker(jpeg, 0xC0, 0xC1, 0xC2);
        Assert.True(sof > 0, "未找到 SOF 标记");
        jpeg[sof + 4] = 12; // 精度字节

        Assert.False(ImageCodec.TryReadInfo(jpeg, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void MultiPageTiffThroughSinglePageEntry_IsUnsupportedFeature()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 8, 3);
        var rgb = new byte[8 * 8 * 3];
        for (var i = 0; i < 8 * 8; i++)
        {
            rgb[i * 3] = rgba[i * 4];
            rgb[i * 3 + 1] = rgba[i * 4 + 1];
            rgb[i * 3 + 2] = rgba[i * 4 + 2];
        }

        var tiff = MultiPageTiffWriter.Write([(rgb, 8, 8), (rgb, 8, 8)]);
        Assert.False(ImageCodec.TryDecode(tiff, out _, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void AnimatedWebpPixelEntry_IsUnsupportedFeature()
    {
        // 合法 ANMF 容器：信息入口成功，像素入口明确报能力边界（不是 InvalidData）。
        var frame = Solid(20, 10);
        var webp = BuildAnimatedWebp(frame);
        Assert.True(ImageCodec.TryReadAnimationInfo(webp, out var info, out var infoError), infoError.ToString());
        Assert.Equal(2, info.FrameCount);
        Assert.False(ImageCodec.TryDecode(webp, out _, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    private static byte[] Solid(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = 200;
            rgba[i * 4 + 1] = 30;
            rgba[i * 4 + 2] = 30;
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }

    /// <summary>两帧动画 WebP：用本库无损帧编码产出一个 VP8L 子块，手工封装 VP8X/ANIM/ANMF。</summary>
    private static byte[] BuildAnimatedWebp(byte[] rgba)
    {
        const int width = 20;
        const int height = 10;
        var frameBuffer = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, frameBuffer, out var frameWritten, out var error), error.ToString());

        var vp8lStart = -1;
        var vp8lLength = 0;
        for (var p = 12; p + 8 <= frameWritten;)
        {
            var chunkSize = BitConverter.ToInt32(frameBuffer, p + 4);
            if (frameBuffer.AsSpan(p, 4).SequenceEqual("VP8L"u8))
            {
                vp8lStart = p;
                vp8lLength = chunkSize;
                break;
            }

            p += 8 + chunkSize + (chunkSize & 1);
        }

        Assert.True(vp8lStart > 0);
        var chunk = frameBuffer.AsSpan(vp8lStart, 8 + vp8lLength).ToArray();

        using var body = new MemoryStream();
        WriteChunk(body, "VP8X"u8, [0x02, 0, 0, 0, width - 1, 0, 0, height - 1, 0, 0]);
        WriteChunk(body, "ANIM"u8, [0, 0, 0, 0, 0, 0]);
        var anmf = new byte[16 + chunk.Length];
        anmf[6] = (byte)(width - 1);
        anmf[9] = (byte)(height - 1);
        anmf[12] = 10; // duration
        anmf[15] = 0x02;
        chunk.CopyTo(anmf, 16);
        WriteChunk(body, "ANMF"u8, anmf);
        WriteChunk(body, "ANMF"u8, anmf);

        var bodyBytes = body.ToArray();
        using var output = new MemoryStream();
        output.Write("RIFF"u8);
        Span<byte> size = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(4 + bodyBytes.Length));
        output.Write(size);
        output.Write("WEBP"u8);
        output.Write(bodyBytes);
        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> fourCc, byte[] payload)
    {
        stream.Write(fourCc);
        Span<byte> size = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)payload.Length);
        stream.Write(size);
        stream.Write(payload);
        if ((payload.Length & 1) != 0) stream.WriteByte(0);
    }

    private static int FindMarker(byte[] jpeg, params byte[] markers)
    {
        for (var i = 2; i + 1 < jpeg.Length; i++)
        {
            if (jpeg[i] != 0xFF) continue;
            foreach (var marker in markers)
            {
                if (jpeg[i + 1] == marker) return i;
            }
        }

        return -1;
    }
}
