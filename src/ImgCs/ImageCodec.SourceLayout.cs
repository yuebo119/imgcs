using System.Buffers;
using ImgCs.Core.Pixels;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 编码入口的源布局归一化（ADR-027 裁决 2，ADR-035 决策 2 扩展）：<see cref="PixelFormat.Rgba32"/> 直通（零拷贝），
    /// <see cref="PixelFormat.Bgra32"/>、<see cref="PixelFormat.Rgb24"/>、<see cref="PixelFormat.Bgr24"/>、<see cref="PixelFormat.Gray8"/>
    /// 经池中转一次转成 RGBA8；其余布局一律拒绝，不按 4 字节静默解释。
    /// 返回值是 ref struct，调用方用 <c>using</c> 保证池块归还；<see cref="SourceView.Stride"/> 是归一化后的行跨度。
    /// </summary>
    private static SourceView NormalizeSource(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        PixelFormat sourceFormat)
    {
        if (sourceFormat == PixelFormat.Rgba32) return new SourceView(rgba, sourceStride, rented: null, ok: true);

        var bpp = sourceFormat switch
        {
            PixelFormat.Bgra32 => 4,
            PixelFormat.Rgb24 or PixelFormat.Bgr24 => 3,
            PixelFormat.Gray8 => 1,
            _ => 0,
        };
        if (bpp == 0) return new SourceView(default, 0, rented: null, ok: false);
        if (width <= 0 || height <= 0 || sourceStride < width * bpp
            || rgba.Length < ((long)sourceStride * (height - 1)) + ((long)width * bpp))
        {
            return new SourceView(default, 0, rented: null, ok: false);
        }

        var destinationStride = width * 4;
        var bytes = (int)((long)destinationStride * height);
        var rented = ArrayPool<byte>.Shared.Rent(bytes);
        var view = rented.AsSpan(0, bytes);
        switch (sourceFormat)
        {
            case PixelFormat.Bgra32:
                // BGRA 与 RGBA 互为逆变换（只交换 R/B），同一内核双向可用。
                PixelOps.RgbaToBgra(rgba, sourceStride, view, destinationStride, width, height);
                break;
            case PixelFormat.Rgb24:
                PixelOps.Rgb24ToRgba(rgba, sourceStride, view, destinationStride, width, height, swapRedBlue: false);
                break;
            case PixelFormat.Bgr24:
                PixelOps.Rgb24ToRgba(rgba, sourceStride, view, destinationStride, width, height, swapRedBlue: true);
                break;
            case PixelFormat.Gray8:
                PixelOps.GrayToRgba(rgba, sourceStride, view, destinationStride, width, height);
                break;
        }

        return new SourceView(view, destinationStride, rented, ok: true);
    }

    private readonly ref struct SourceView
    {
        private readonly byte[]? _rented;

        internal SourceView(ReadOnlySpan<byte> pixels, int stride, byte[]? rented, bool ok)
        {
            Pixels = pixels;
            Stride = stride;
            _rented = rented;
            Ok = ok;
        }

        internal ReadOnlySpan<byte> Pixels { get; }

        /// <summary>归一化后的行跨度：Rgba32 沿用调用方 stride，其余布局为 <c>width × 4</c>。</summary>
        internal int Stride { get; }

        internal bool Ok { get; }

        public void Dispose()
        {
            if (_rented is not null) ArrayPool<byte>.Shared.Return(_rented);
        }
    }
}
