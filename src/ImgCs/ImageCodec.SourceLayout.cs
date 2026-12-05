using System.Buffers;
using ImgCs.Core.Pixels;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 编码入口的源布局归一化（ADR-027 裁决 2）：<see cref="PixelFormat.Rgba32"/> 直通（零拷贝），
    /// <see cref="PixelFormat.Bgra32"/> 经池中转一次，其余布局一律拒绝，不按 4 字节静默解释。
    /// 返回值是 ref struct，调用方用 <c>using</c> 保证池块归还。
    /// </summary>
    private static SourceView NormalizeSource(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        PixelFormat sourceFormat)
    {
        if (sourceFormat == PixelFormat.Rgba32) return new SourceView(rgba, rented: null, ok: true);
        if (sourceFormat != PixelFormat.Bgra32) return new SourceView(default, rented: null, ok: false);
        if (width <= 0 || height <= 0 || sourceStride < width * 4
            || rgba.Length < ((long)sourceStride * (height - 1)) + (width * 4L))
        {
            return new SourceView(default, rented: null, ok: false);
        }

        var bytes = (int)((long)sourceStride * height);
        var rented = ArrayPool<byte>.Shared.Rent(bytes);
        var view = rented.AsSpan(0, bytes);
        // BGRA 与 RGBA 互为逆变换（只交换 R/B），同一内核双向可用；stride 保持不变。
        PixelOps.RgbaToBgra(rgba, sourceStride, view, sourceStride, width, height);
        return new SourceView(view, rented, ok: true);
    }

    private readonly ref struct SourceView
    {
        private readonly byte[]? _rented;

        internal SourceView(ReadOnlySpan<byte> pixels, byte[]? rented, bool ok)
        {
            Pixels = pixels;
            _rented = rented;
            Ok = ok;
        }

        internal ReadOnlySpan<byte> Pixels { get; }

        internal bool Ok { get; }

        public void Dispose()
        {
            if (_rented is not null) ArrayPool<byte>.Shared.Return(_rented);
        }
    }
}
