// 失败路径资源平衡（任务 O-04）：流式入口在 TryReadAll 阶段失败时也必须归还池缓冲。
// 回归对象：ImageCodec.Stream.cs 的 6 条提前 return 未归还 Rent 出的数组。
using ImgCs.Primitives.Memory;
using Xunit;

namespace ImgCs.Tests;

[Collection("BufferPool")]
[Trait("Category", "ResourceBalance")]
public class StreamResourceBalanceTests
{
    [Fact]
    public void FailedDecode_DoesNotLeakPooledBuffers()
    {
        var before = BufferPool.OutstandingRentals;

        // 1) 可 seek 流声明长度但读不满：TryReadAll 已租借整份长度后返回 Truncated。
        using (var shortRead = new ShortReadStream(declaredLength: 4096, availableBytes: 1024))
        {
            Assert.False(ImageCodec.TryDecodeStream(shortRead, out _, out _, out var error));
            Assert.Equal(DecodeError.Truncated, error);
        }

        // 2) 不可 seek 流超过 MaxInputBytes：块增长到上限后返回 DimensionTooLarge。
        using (var oversized = new EndlessStream())
        {
            var options = new DecodeOptions { MaxInputBytes = 64 * 1024 };
            Assert.False(ImageCodec.TryDecodeStream(oversized, out _, out _, out var error, options));
            Assert.Equal(DecodeError.DimensionTooLarge, error);
        }

        // 3) 读取过程抛 IOException：返回 Incomplete。
        using (var throwing = new ThrowingStream())
        {
            Assert.False(ImageCodec.TryDecodeStream(throwing, out _, out _, out var error));
            Assert.Equal(DecodeError.Incomplete, error);
        }

        Assert.Equal(before, BufferPool.OutstandingRentals);
    }

    /// <summary>可 seek 但实际可读字节少于声明长度，模拟截断输入。</summary>
    private sealed class ShortReadStream : Stream
    {
        private readonly int _declaredLength;
        private readonly int _availableBytes;
        private int _position;

        public ShortReadStream(int declaredLength, int availableBytes)
        {
            _declaredLength = declaredLength;
            _availableBytes = availableBytes;
        }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => _declaredLength;

        public override long Position
        {
            get => _position;
            set => _position = (int)value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _availableBytes - _position;
            if (remaining <= 0) return 0;
            var n = Math.Min(count, remaining);
            Array.Clear(buffer, offset, n);
            _position += n;
            return n;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>不可 seek 的无限流，用于触发 MaxInputBytes 上限。</summary>
    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Clear(buffer, offset, count);
            return count;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>读取即抛 IOException 的流。</summary>
    private sealed class ThrowingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("注入的读取失败");

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
