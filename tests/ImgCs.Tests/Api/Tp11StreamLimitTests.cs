// TP11（P1-G02/P2-G05）：不可 seek 流限额前置——恰填满缓冲与 len-1 两边界。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class Tp11StreamLimitTests
{
    [Fact]
    public void NonSeekable_ExactBufferLengthWithinLimit_Succeeds()
    {
        // 输入长度恰等于初始缓冲（81920）时不得误拒：旧逻辑先扩容再判限会拒绝恰在上限结束的流。
        // 用小尺寸 PNG 填充到 81920 字节不可 seek 流，MaxInputBytes 设为恰等于长度。
        var png = BuildPngOfLength(81920);
        var options = new DecodeOptions { MaxInputBytes = png.Length };

        using var stream = new NonSeekableStream(png);
        Assert.True(ImageCodec.TryDecodeStream(stream, out var pixels, out var info, out var error, options), error.ToString());
        Assert.Equal(4, info.Width);
        Assert.NotEmpty(pixels);
    }

    [Fact]
    public void NonSeekable_LimitOneLess_Rejected()
    {
        var png = EncodeSmallPng();
        var options = new DecodeOptions { MaxInputBytes = png.Length - 1 };

        using var stream = new NonSeekableStream(png);
        Assert.False(ImageCodec.TryDecodeStream(stream, out _, out _, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    private static byte[] BuildPngOfLength(int targetLength)
    {
        // 4x4 PNG 本体远小于 81920；在 IDAT 后追加 tEXt 块垫到目标长度（解码器忽略未知块）。
        var png = EncodeSmallPng();
        var pad = targetLength - png.Length;
        if (pad <= 12) return png;
        var textPayload = pad - 12;
        var chunk = new byte[12 + textPayload];
        chunk[0] = (byte)(textPayload >> 24);
        chunk[1] = (byte)(textPayload >> 16);
        chunk[2] = (byte)(textPayload >> 8);
        chunk[3] = (byte)textPayload;
        "tEXt"u8.CopyTo(chunk.AsSpan(4));
        // 计算 tEXt 块的真实 CRC（解码器对未知块仍验 CRC，见 PngParser）。
        var crc = Crc32(chunk.AsSpan(4, 4 + textPayload));
        chunk[8 + textPayload] = (byte)(crc >> 24);
        chunk[9 + textPayload] = (byte)(crc >> 16);
        chunk[10 + textPayload] = (byte)(crc >> 8);
        chunk[11 + textPayload] = (byte)crc;
        var result = new byte[png.Length + chunk.Length];
        var iend = png.Length - 12;
        png.AsSpan(0, iend).CopyTo(result);
        chunk.CopyTo(result.AsSpan(iend));
        png.AsSpan(iend).CopyTo(result.AsSpan(iend + chunk.Length));
        return result;
    }

    private static byte[] EncodeSmallPng()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 4, 4, 7);
        var destination = new byte[ImageCodec.GetMaxEncodedSize(4, 4, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, 4, 4, 16, PngEncodeOptions.Default, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }

        return ~crc;
    }

    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = data.Length - _position;
            if (remaining <= 0) return 0;
            var n = Math.Min(count, remaining);
            data.AsSpan(_position, n).CopyTo(buffer.AsSpan(offset, n));
            _position += n;
            return n;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
