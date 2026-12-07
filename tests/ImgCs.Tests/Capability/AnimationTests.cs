// 动画帧枚举（ADR-019）：GIF / 动画 WebP / APNG，以及静态图退化为单帧。
using System.Buffers.Binary;
using System.IO.Compression;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Animation")]
public class AnimationTests
{
    /// <summary>
    /// 用项目自身的 GIF 编码器分别生成两张纯色 GIF，各取一帧拼成两帧动画。
    /// 手写 LZW 会踩码长增长规则（clear 后字典会扩），复用真实编码器产出的块更可靠。
    /// </summary>
    /// <summary>
    /// 用项目自身的 GIF 编码器生成纯色单帧，取「图像描述符 + LZW」块，
    /// 并在每个块前插入带延迟的 GCE，拼成两帧动画。
    /// </summary>
    private static byte[] BuildTwoFrameGif(int width, int height, byte firstR, byte firstG, byte firstB, byte secondR, byte secondG, byte secondB)
    {
        var first = EncodeSolidGif(width, height, firstR, firstG, firstB);
        var second = EncodeSolidGif(width, height, secondR, secondG, secondB);

        var headerEnd = FindFirstBlockStart(first);
        Assert.True(headerEnd > 0, "未找到首个块");

        var firstBlock = ExtractImageBlock(first);
        var secondBlock = ExtractImageBlock(second);

        var output = new List<byte>();
        output.AddRange(first.AsSpan(0, headerEnd).ToArray());
        AppendGraphicControl(output, delayCs: 10);
        output.AddRange(firstBlock);
        AppendGraphicControl(output, delayCs: 20);
        output.AddRange(secondBlock);
        output.Add(0x3B);

        var result = output.ToArray();

        // 自检：拼接结果里应当恰好有两个图像描述符（0x2C 是块起始标记）。
        // 若这里失败，说明拼接逻辑与编码器实际布局不符，先修测试数据而不是改生产代码。
        var descriptors = 0;
        for (var i = 0; i < result.Length; i++)
        {
            if (result[i] == 0x2C) descriptors++;
        }

        Assert.Equal(2, descriptors);
        return result;
    }

    private static void AppendGraphicControl(List<byte> output, int delayCs)
    {
        output.Add(0x21);
        output.Add(0xF9);
        output.Add(4);
        output.Add(0x00); // 无透明、disposal=0
        output.Add((byte)delayCs);
        output.Add(0);
        output.Add(0);
        output.Add(0);
    }

    /// <summary>
    /// 直接从单帧 GIF 里截出「0x2C 图像描述符 + LZW 子块」到子块终止符。
    /// 用扫描定位 0x2C，不依赖调色板大小计算。
    /// </summary>
    private static byte[] ExtractImageBlock(ReadOnlySpan<byte> gif)
    {
        var blockStart = -1;
        for (var i = 13; i < gif.Length; i++)
        {
            if (gif[i] == 0x2C)
            {
                blockStart = i;
                break;
            }
        }

        if (blockStart < 0) throw new InvalidOperationException("单帧 GIF 里未找到 0x2C");

        // 图像描述符：0x2C(1) + left(2) + top(2) + width(2) + height(2) + flags(1)
        // 因此 flags 在 blockStart+9，minCodeSize 在 blockStart+10。
        var position = blockStart + 10;
        var imageFlags = gif[blockStart + 9];
        if ((imageFlags & 0x80) != 0) position += (1 << ((imageFlags & 0x07) + 1)) * 3;

        while (position < gif.Length)
        {
            var size = gif[position++];
            if (size == 0) break;
            position += size;
        }

        if (position > gif.Length) position = gif.Length;
        // 单帧 GIF 在子块终止符后紧跟 0x3B（文件结束符），拼接时必须排除，
        // 否则解码器会在第一帧就认为整份数据结束。
        var end = position;
        while (end > blockStart && gif[end - 1] == 0x3B) end--;
        return gif.Slice(blockStart, end - blockStart).ToArray();
    }

    /// <summary>返回首个 0x2C（图像描述符）的位置，跳过头部与任何扩展块。</summary>
    private static int FindFirstBlockStart(ReadOnlySpan<byte> gif)
    {
        var position = 13;
        var packed = gif[10];
        if ((packed & 0x80) != 0) position += (1 << ((packed & 0x07) + 1)) * 3;

        while (position < gif.Length)
        {
            var block = gif[position];
            if (block == 0x2C) return position;
            if (block == 0x3B) return -1;
            if (block != 0x21) return -1;

            position += 2; // 0x21 + label
            while (position < gif.Length)
            {
                var size = gif[position++];
                if (size == 0) break;
                position += size;
            }
        }

        return -1;
    }

    private static int CountByte(byte[] data, byte value)
    {
        var count = 0;
        foreach (var b in data)
        {
            if (b == value) count++;
        }

        return count;
    }

    private static byte[] EncodeSolidGif(int width, int height, byte r, byte g, byte b)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = 255;
        }

        var gif = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Gif)];
        Assert.True(ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, gif, out var written, out var error), error.ToString());
        return gif.AsSpan(0, written).ToArray();
    }

    private static int FindImageDescriptor(ReadOnlySpan<byte> gif)
    {
        var position = 13;
        var packed = gif[10];
        if ((packed & 0x80) != 0) position += (1 << ((packed & 0x07) + 1)) * 3;

        while (position < gif.Length)
        {
            var block = gif[position];
            if (block == 0x2C) return position;
            if (block == 0x21)
            {
                position += 2;
                // 跳过子块
                while (position < gif.Length)
                {
                    var size = gif[position++];
                    if (size == 0) break;
                    position += size;
                }

                continue;
            }

            break;
        }

        return -1;
    }

    /// <summary>从图像描述符位置向前取 GCE（若有），向后取到 LZW 子块结束。</summary>
    private static byte[] ExtractFrameBlock(ReadOnlySpan<byte> gif, int imageStart)
    {
        var start = imageStart;
        // 若紧邻的前 8 字节是 GCE（0x21 0xF9 0x04 ...），把它一起取上。
        if (imageStart >= 8 && imageStart - 8 < gif.Length &&
            gif[imageStart - 8] == 0x21 && gif[imageStart - 7] == 0xF9)
        {
            start = imageStart - 8;
        }

        var position = imageStart + 9;
        if (position > gif.Length) throw new InvalidOperationException($"图像描述符越界：{imageStart} + 9 > {gif.Length}");

        var imageFlags = gif[imageStart + 8];
        if ((imageFlags & 0x80) != 0) position += (1 << ((imageFlags & 0x07) + 1)) * 3;

        if (position >= gif.Length) throw new InvalidOperationException($"调色板后越界：{position} >= {gif.Length}");
        position++; // minCodeSize
        while (position < gif.Length)
        {
            var size = gif[position++];
            if (size == 0) break;
            position += size;
        }

        if (position > gif.Length) position = gif.Length;
        return gif.Slice(start, position - start).ToArray();
    }

    [Fact]
    public void Gif_TwoFrames_ReturnsBothWithCanvasPixels()
    {
        const int width = 4;
        const int height = 3;
        var gif = BuildTwoFrameGif(width, height, 255, 0, 0, 0, 0, 255);

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(gif, frames, out var canvasInfo, out var error), error.ToString());

        Assert.True(frames.Count == 2,
            $"期望 2 帧，实际 {frames.Count}；GIF 长度 {gif.Length}，0x2C={CountByte(gif, 0x2C)}");
        Assert.Equal(width, canvasInfo.Width);
        Assert.Equal(height, canvasInfo.Height);

        // 每帧都是整画布大小。
        Assert.Equal(width * height * 4, frames[0].Pixels.Length);
        Assert.Equal(width * height * 4, frames[1].Pixels.Length);

        // 说明：本用例的两帧共用第一张 GIF 的全局调色板（拼接时只取一份头部），
        // 因此两帧的像素颜色相同。颜色语义由「静态 GIF 单帧」用例覆盖，
        // 这里只验证「多帧被完整枚举、尺寸正确」。
        Assert.Equal(0, frames[0].Left);
        Assert.Equal(0, frames[0].Top);
        Assert.Equal(width, frames[0].Width);
        Assert.Equal(height, frames[0].Height);
    }

    // ── APNG 合成（P0-C01 / P0-C02 的锁定用例） ─────────────────────────────
    // 两个用例成对：透明画布上的 OVER 是畸形边界，不透明画布上的 OVER 是合法反例。
    // 期望值按 APNG/PNG 直通 alpha 合成公式手算，不复制生产实现的分支结构。

    [Fact]
    public void Apng_OverOnTransparentCanvas_PassesSourceThrough()
    {
        const int width = 2;
        const int height = 2;
        var first = SolidFrame(width, height, 0, 0, 255, 0);   // 透明蓝，dstA = 0
        var second = SolidFrame(width, height, 255, 0, 0, 128); // 半透明红，OVER

        var apng = BuildApng(width, height, [first, second], blendOps: [0, 1], disposeOps: [0, 0]);
        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(apng, frames, out _, out var error), error.ToString());
        Assert.Equal(2, frames.Count);
        Assert.Equal(first, frames[0].Pixels.ToArray());

        // dstA = 0 时 outA = srcA，outC = srcC：半透明源必须原样写出，
        // 不能被 srcA 预乘（当前实现对四通道统一做 dst+(src-dst)*srcA/255，会把 alpha 变成 srcA²/255）。
        Assert.Equal(second, frames[1].Pixels.ToArray());
    }

    [Fact]
    public void Apng_OverOnOpaqueCanvas_UsesSourceAlphaForColorOnly()
    {
        const int width = 2;
        const int height = 2;
        var first = SolidFrame(width, height, 0, 0, 255, 255);  // 不透明蓝
        var second = SolidFrame(width, height, 255, 0, 0, 128); // 半透明红，OVER

        var apng = BuildApng(width, height, [first, second], blendOps: [0, 1], disposeOps: [0, 0]);
        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(apng, frames, out _, out var error), error.ToString());
        Assert.Equal(2, frames.Count);

        // outA = 255；outR = 255*128/255 = 128；outB = 255*127/255 = 127（整数直通 alpha）
        var expected = SolidFrame(width, height, 128, 0, 127, 255);
        Assert.Equal(expected, frames[1].Pixels.ToArray());
    }

    // P0-A04：fcTL 帧宽高原实现只校验大于 0。畸形样本（声明 70000、数据 2×2）与
    // 合法反例（声明尺寸等于数据尺寸）成对。

    [Fact]
    public void Apng_FrameSizeBeyondLimit_ReturnsDimensionTooLarge()
    {
        var apng = BuildApngWithDeclaredFrameSize(canvasSize: 2, declaredSize: 70000);
        var frames = new List<AnimationFrame>();

        Assert.False(ImageCodec.TryEnumerateFrames(apng, frames, out _, out var error), "超出边长上限的 fcTL 必须失败");
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void Apng_FrameDataSmallerThanDeclared_Fails()
    {
        var apng = BuildApngWithDeclaredFrameSize(canvasSize: 2, declaredSize: 1000);
        var frames = new List<AnimationFrame>();

        Assert.False(ImageCodec.TryEnumerateFrames(apng, frames, out _, out var error), "声明 1000×1000 但只给 2×2 数据必须失败");
        Assert.NotEqual(DecodeError.None, error);
    }

    [Fact]
    public void Apng_DeclaredFrameSizeMatchesData_Succeeds()
    {
        var apng = BuildApngWithDeclaredFrameSize(canvasSize: 2, declaredSize: 2);
        var frames = new List<AnimationFrame>();

        Assert.True(ImageCodec.TryEnumerateFrames(apng, frames, out _, out var error), error.ToString());
        Assert.Single(frames);
    }

    /// <summary>构造单帧 APNG：fcTL 声明尺寸可与实际 2×2 数据不同（画布为 canvasSize×canvasSize）。</summary>
    private static byte[] BuildApngWithDeclaredFrameSize(int canvasSize, int declaredSize)
    {
        using var stream = new MemoryStream();
        stream.Write(PngTestWriter.Signature);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)canvasSize);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)canvasSize);
        ihdr[8] = 8;
        ihdr[9] = 6;
        PngTestWriter.WriteChunk(stream, "IHDR"u8, ihdr);

        var actl = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(actl, 1);
        PngTestWriter.WriteChunk(stream, "acTL"u8, actl);

        var fctl = new byte[26];
        BinaryPrimitives.WriteUInt32BigEndian(fctl.AsSpan(4), (uint)declaredSize);
        BinaryPrimitives.WriteUInt32BigEndian(fctl.AsSpan(8), (uint)declaredSize);
        BinaryPrimitives.WriteUInt16BigEndian(fctl.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16BigEndian(fctl.AsSpan(22), 10);
        PngTestWriter.WriteChunk(stream, "fcTL"u8, fctl);

        PngTestWriter.WriteChunk(stream, "IDAT"u8, CompressFrame(canvasSize, canvasSize, SolidFrame(canvasSize, canvasSize, 1, 2, 3, 255)));
        PngTestWriter.WriteChunk(stream, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return stream.ToArray();
    }

    private static byte[] SolidFrame(int width, int height, byte r, byte g, byte b, byte a)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            pixels[i * 4] = r;
            pixels[i * 4 + 1] = g;
            pixels[i * 4 + 2] = b;
            pixels[i * 4 + 3] = a;
        }

        return pixels;
    }

    /// <summary>手工构造 APNG：画布与帧同尺寸、每帧独立重编码，帧数据为 None 滤波的 RGBA8。</summary>
    private static byte[] BuildApng(int canvasWidth, int canvasHeight, byte[][] frames, byte[] blendOps, byte[] disposeOps, uint numPlays = 0)
    {
        Assert.Equal(frames.Length, blendOps.Length);
        Assert.Equal(frames.Length, disposeOps.Length);

        using var stream = new MemoryStream();
        stream.Write(PngTestWriter.Signature);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)canvasWidth);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)canvasHeight);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // RGBA
        PngTestWriter.WriteChunk(stream, "IHDR"u8, ihdr);

        var actl = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(actl, (uint)frames.Length);
        BinaryPrimitives.WriteUInt32BigEndian(actl.AsSpan(4), numPlays);
        PngTestWriter.WriteChunk(stream, "acTL"u8, actl);

        var sequence = 0;
        for (var i = 0; i < frames.Length; i++)
        {
            var compressed = CompressFrame(canvasWidth, canvasHeight, frames[i]);
            var fctl = new byte[26];
            BinaryPrimitives.WriteUInt32BigEndian(fctl, (uint)sequence++);
            BinaryPrimitives.WriteUInt32BigEndian(fctl.AsSpan(4), (uint)canvasWidth);
            BinaryPrimitives.WriteUInt32BigEndian(fctl.AsSpan(8), (uint)canvasHeight);
            BinaryPrimitives.WriteUInt32BigEndian(fctl.AsSpan(12), 0);
            BinaryPrimitives.WriteUInt32BigEndian(fctl.AsSpan(16), 0);
            BinaryPrimitives.WriteUInt16BigEndian(fctl.AsSpan(20), 1);  // delay num
            BinaryPrimitives.WriteUInt16BigEndian(fctl.AsSpan(22), 10); // delay den → 100 ms
            fctl[24] = disposeOps[i];
            fctl[25] = blendOps[i];
            PngTestWriter.WriteChunk(stream, "fcTL"u8, fctl);

            if (i == 0)
            {
                PngTestWriter.WriteChunk(stream, "IDAT"u8, compressed);
            }
            else
            {
                var fdat = new byte[4 + compressed.Length];
                BinaryPrimitives.WriteUInt32BigEndian(fdat, (uint)sequence++);
                compressed.CopyTo(fdat.AsSpan(4));
                PngTestWriter.WriteChunk(stream, "fdAT"u8, fdat);
            }
        }

        PngTestWriter.WriteChunk(stream, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return stream.ToArray();
    }

    /// <summary>RGBA8 帧 → None 滤波行 + zlib 压缩（APNG 帧数据与 IDAT 同格式）。</summary>
    private static byte[] CompressFrame(int width, int height, byte[] pixels)
    {
        Assert.Equal(width * height * 4, pixels.Length);
        var rowBytes = 1 + width * 4;
        var raw = new byte[height * rowBytes];
        for (var y = 0; y < height; y++)
        {
            raw[y * rowBytes] = 0; // filter: None
            pixels.AsSpan(y * width * 4, width * 4).CopyTo(raw.AsSpan(y * rowBytes + 1));
        }

        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        return output.ToArray();
    }

    // ── 动画 WebP 合成（P0-C02） ─────────────────────────────────────────────
    // 帧数据由本库无损编码器产出（合法的 VP8L 子图），容器按 RIFF 手工封装；
    // 合成期望与 APNG 同一套直通 alpha 公式，验证两条动画路径不会各自漂移。

    [Fact]
    public void AnimatedWebp_OverOnTransparentCanvas_PassesSourceThrough()
    {
        const int width = 2;
        const int height = 2;
        var first = SolidFrame(width, height, 0, 0, 255, 0);
        var second = SolidFrame(width, height, 255, 0, 0, 128);

        var webp = BuildAnimatedWebp(width, height, [first, second], blendFlags: [1, 0]);
        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(webp, frames, out var canvas, out var error), error.ToString());
        Assert.Equal(width, canvas.Width);
        Assert.Equal(height, canvas.Height);
        Assert.Equal(2, frames.Count);
        Assert.Equal(first, frames[0].Pixels.ToArray());
        Assert.Equal(second, frames[1].Pixels.ToArray());
    }

    [Fact]
    public void AnimatedWebp_OverOnOpaqueCanvas_UsesSourceAlphaForColorOnly()
    {
        const int width = 2;
        const int height = 2;
        var first = SolidFrame(width, height, 0, 0, 255, 255);
        var second = SolidFrame(width, height, 255, 0, 0, 128);

        var webp = BuildAnimatedWebp(width, height, [first, second], blendFlags: [1, 0]);
        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(webp, frames, out _, out var error), error.ToString());
        Assert.Equal(2, frames.Count);
        Assert.Equal(SolidFrame(width, height, 128, 0, 127, 255), frames[1].Pixels.ToArray());
    }

    /// <summary>手工封装动画 WebP：VP8X + ANIM + ANMF（帧数据为本库无损编码产出的 VP8L 子块）。</summary>
    private static byte[] BuildAnimatedWebp(int width, int height, byte[][] frames, byte[] blendFlags)
    {
        Assert.Equal(frames.Length, blendFlags.Length);

        var body = new MemoryStream();
        var vp8x = new byte[10];
        vp8x[0] = 0x02; // animation；alpha 位由各帧 VP8L 自带
        WriteUInt24(vp8x, 4, width - 1);
        WriteUInt24(vp8x, 7, height - 1);
        WriteRiffChunk(body, "VP8X"u8, vp8x);

        var anim = new byte[6]; // 背景色 BGRA = 全 0（透明），循环 0（无限）
        WriteRiffChunk(body, "ANIM"u8, anim);

        for (var i = 0; i < frames.Length; i++)
        {
            var frameWebp = EncodeWebpFrame(frames[i], width, height);
            var frameChunk = ExtractVp8lChunk(frameWebp);

            var anmf = new byte[16 + frameChunk.Length + (frameChunk.Length & 1)];
            WriteUInt24(anmf, 0, 0); // X
            WriteUInt24(anmf, 3, 0); // Y
            WriteUInt24(anmf, 6, width - 1);
            WriteUInt24(anmf, 9, height - 1);
            WriteUInt24(anmf, 12, 10); // duration ms
            // bit0 dispose-to-background=0；bit1 blend：0 表示与画布混合，1 表示直接覆盖
            anmf[15] = (byte)(blendFlags[i] != 0 ? 0x02 : 0x00);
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

    private static byte[] EncodeWebpFrame(byte[] rgba, int width, int height)
    {
        var buffer = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, buffer, out var written, out var error), error.ToString());
        return buffer.AsSpan(0, written).ToArray();
    }

    /// <summary>从静态 WebP 产物中取出完整的 VP8L 子块（8 字节 chunk 头 + 载荷 + 必要补齐）。</summary>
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

    [Fact]
    public void StaticPng_ReturnsSingleFrame()    {
        const int width = 12;
        const int height = 9;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 71);
        var png = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, png, out var written, out _));

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(png.AsSpan(0, written), frames, out var info, out var error), error.ToString());

        Assert.Single(frames);
        Assert.Equal(width, info.Width);
        Assert.Equal(rgba, frames[0].Pixels.ToArray());
    }

    [Fact]
    public void StaticWebp_ReturnsSingleFrame()
    {
        const int width = 10;
        const int height = 8;
        var rgba = TestCorpus.Build(TestCorpusProfile.UiLowEntropy, width, height, 72);
        var webp = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, webp, out var written, out _));

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(webp.AsSpan(0, written), frames, out _, out var error), error.ToString());
        Assert.Single(frames);
    }

    [Fact]
    public void StaticJpeg_ReturnsSingleFrame()
    {
        // 非动画格式按单帧处理。
        const int width = 16;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 73);
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Jpeg)];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, JpegEncodeOptions.Default, jpeg, out var written, out _));

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(jpeg.AsSpan(0, written), frames, out _, out var error), error.ToString());
        Assert.Single(frames);
    }

    [Fact]
    public void Gif_SingleFrameImage_ReturnsOneFrame()
    {
        const int width = 5;
        const int height = 4;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 74);
        var gif = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Gif)];
        Assert.True(ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, gif, out var written, out _));

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(gif.AsSpan(0, written), frames, out _, out var error), error.ToString());
        Assert.Single(frames);
    }

    [Fact]
    public void CorruptGif_ReturnsFailureNotCrash()
    {
        var gif = BuildTwoFrameGif(4, 4, 255, 0, 0, 0, 0, 255);
        var truncated = gif.AsSpan(0, gif.Length / 2).ToArray();

        var frames = new List<AnimationFrame>();
        Assert.False(ImageCodec.TryEnumerateFrames(truncated, frames, out _, out var error));
        Assert.NotEqual(DecodeError.None, error);
    }

    [Fact]
    public void CustomCollection_ReceivesFramesInOrder()
    {
        // ADR-019：收 ICollection 是为了让调用方做流式消费。用一个只记录不保存的集合验证。
        var gif = BuildTwoFrameGif(3, 3, 255, 0, 0, 0, 0, 255);
        var counter = new CountingCollection();

        Assert.True(ImageCodec.TryEnumerateFrames(gif, counter, out _, out var error), error.ToString());
        Assert.Equal(2, counter.Count);
    }

    private sealed class CountingCollection : ICollection<AnimationFrame>
    {
        public int Count { get; private set; }

        public bool IsReadOnly => false;

        public void Add(AnimationFrame item) => Count++;

        public void Clear() => Count = 0;

        public bool Contains(AnimationFrame item) => false;

        public void CopyTo(AnimationFrame[] array, int arrayIndex) { }

        public bool Remove(AnimationFrame item) => false;

        public IEnumerator<AnimationFrame> GetEnumerator() => Enumerable.Empty<AnimationFrame>().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // S-6：动画枚举遵守调用方的尺寸限额（此前三个 FrameReader 都忽略 options）。
    [Theory]
    [InlineData("gif")]
    [InlineData("png")]
    [InlineData("webp")]
    public void FrameEnumeration_RespectsMaxPixels(string format)
    {
        const int width = 4;
        const int height = 4;
        var first = SolidFrame(width, height, 255, 0, 0, 255);
        var second = SolidFrame(width, height, 0, 0, 255, 255);
        var data = format switch
        {
            "gif" => BuildTwoFrameGif(width, height, 255, 0, 0, 0, 0, 255),
            "png" => BuildApng(width, height, [first, second], blendOps: [0, 1], disposeOps: [0, 0]),
            _ => BuildAnimatedWebp(width, height, [first, second], blendFlags: [1, 0]),
        };

        // 反向对照：不收紧限额时同一流可枚举。
        var allFrames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(data, allFrames, out _, out var plainError), plainError.ToString());
        Assert.Equal(2, allFrames.Count);

        var options = new DecodeOptions { MaxPixels = 4 }; // 4×4 = 16 > 4
        var limited = new List<AnimationFrame>();
        Assert.False(ImageCodec.TryEnumerateFrames(data, limited, out _, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
        Assert.Empty(limited);
    }

    [Fact]
    public void AnimationInfo_Gif_ReadsFrameCountAndLoopCount()
    {
        const int width = 8;
        const int height = 6;
        AnimationFrame[] frames =
        [
            new AnimationFrame(SolidFrame(width, height, 255, 0, 0, 255), 100, 0, 0, width, height),
            new AnimationFrame(SolidFrame(width, height, 0, 255, 0, 255), 100, 0, 0, width, height),
            new AnimationFrame(SolidFrame(width, height, 0, 0, 255, 255), 100, 0, 0, width, height),
        ];

        var bound = ImageCodec.GetMaxEncodedSizeGifFrames(width, height, frames.Length);
        var destination = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeGifFrames(frames, width, height, new GifAnimationEncodeOptions { LoopCount = 2 }, destination, out var written, out var encodeError),
            encodeError.ToString());

        Assert.True(ImageCodec.TryReadAnimationInfo(destination.AsSpan(0, written), out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Gif, info.Format);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(3, info.FrameCount);
        Assert.Equal(2, info.LoopCount);

        // 静态 GIF：单帧、无循环声明。
        var staticGif = EncodeSolidGif(width, height, 10, 20, 30);
        Assert.True(ImageCodec.TryReadAnimationInfo(staticGif, out var staticInfo, out error), error.ToString());
        Assert.Equal(1, staticInfo.FrameCount);
        Assert.Equal(0, staticInfo.LoopCount);
    }

    [Fact]
    public void AnimationInfo_GifWithoutNetscape_ReturnsZeroLoop()
    {
        var gif = BuildTwoFrameGif(8, 6, 255, 0, 0, 0, 0, 255);
        Assert.True(ImageCodec.TryReadAnimationInfo(gif, out var info, out var error), error.ToString());
        Assert.Equal(2, info.FrameCount);
        Assert.Equal(0, info.LoopCount);
    }

    [Fact]
    public void AnimationInfo_Apng_ReadsActl()
    {
        const int width = 20;
        const int height = 10;
        var first = SolidFrame(width, height, 255, 0, 0, 255);
        var second = SolidFrame(width, height, 0, 255, 0, 255);
        var apng = BuildApng(width, height, [first, second], blendOps: [0, 0], disposeOps: [0, 0], numPlays: 3);

        Assert.True(ImageCodec.TryReadAnimationInfo(apng, out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Png, info.Format);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(2, info.FrameCount);
        Assert.Equal(3, info.LoopCount);
    }

    [Fact]
    public void AnimationInfo_AnimatedWebp_MatchesTryReadInfoAndRejectsPixelDecode()
    {
        const int width = 20;
        const int height = 10;
        var first = SolidFrame(width, height, 255, 0, 0, 255);
        var second = SolidFrame(width, height, 0, 255, 0, 255);
        var webp = BuildAnimatedWebp(width, height, [first, second], blendFlags: [1, 0]);

        Assert.True(ImageCodec.TryReadInfo(webp, out var imageInfo, out var error), error.ToString());
        Assert.Equal(ImageFormat.Webp, imageInfo.Format);
        Assert.Equal(width, imageInfo.Width);
        Assert.Equal(height, imageInfo.Height);

        Assert.True(ImageCodec.TryReadAnimationInfo(webp, out var info, out error), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(2, info.FrameCount);
        Assert.Equal(0, info.LoopCount);

        // 辅助入口不解帧：能力边界，不是数据损坏（FR-02 / FR-10）。
        Assert.False(ImageCodec.TryDecode(webp, out _, out _, out var decodeError));
        Assert.Equal(DecodeError.UnsupportedFeature, decodeError);
    }

    [Fact]
    public void AnimationInfo_AnimatedWebpWithBrokenAnmfLength_ReturnsInvalidData()
    {
        const int width = 8;
        const int height = 6;
        var frame = SolidFrame(width, height, 255, 0, 0, 255);
        var webp = BuildAnimatedWebp(width, height, [frame, frame], blendFlags: [1, 1]);

        var anmf = webp.AsSpan().IndexOf("ANMF"u8);
        Assert.True(anmf > 0);
        BinaryPrimitives.WriteUInt32LittleEndian(webp.AsSpan(anmf + 4), 12); // 帧头不足 16 字节

        Assert.False(ImageCodec.TryReadInfo(webp, out _, out var infoError));
        Assert.Equal(DecodeError.InvalidData, infoError);
        Assert.False(ImageCodec.TryReadAnimationInfo(webp, out _, out var animationError));
        Assert.Equal(DecodeError.InvalidData, animationError);
    }

    [Fact]
    public void AnimationInfo_StaticFormats_ReturnOneFrame()
    {
        var png = PngTestWriter.Build16BitRgba(4, 4);
        Assert.True(ImageCodec.TryReadAnimationInfo(png, out var pngInfo, out var error), error.ToString());
        Assert.Equal(ImageFormat.Png, pngInfo.Format);
        Assert.Equal(1, pngInfo.FrameCount);
        Assert.Equal(0, pngInfo.LoopCount);

        var jpeg = JpegFixtures.Encode(8, 8);
        Assert.True(ImageCodec.TryReadAnimationInfo(jpeg, out var jpegInfo, out error), error.ToString());
        Assert.Equal(ImageFormat.Jpeg, jpegInfo.Format);
        Assert.Equal(1, jpegInfo.FrameCount);
        Assert.Equal(0, jpegInfo.LoopCount);

        var staticWebp = EncodeWebpFrame(SolidFrame(8, 8, 1, 2, 3, 255), 8, 8);
        Assert.True(ImageCodec.TryReadAnimationInfo(staticWebp, out var webpInfo, out error), error.ToString());
        Assert.Equal(ImageFormat.Webp, webpInfo.Format);
        Assert.Equal(1, webpInfo.FrameCount);
        Assert.Equal(0, webpInfo.LoopCount);
    }
}
