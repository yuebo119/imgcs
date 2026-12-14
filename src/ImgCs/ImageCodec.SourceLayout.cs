using ImgCs.Core.Pixels;
using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 编码入口的源布局归一化（ADR-027 裁决 2，ADR-035 决策 2 扩展）：<see cref="PixelFormat.Rgba32"/> 直通（零拷贝），
    /// <see cref="PixelFormat.Bgra32"/>、<see cref="PixelFormat.Rgb24"/>、<see cref="PixelFormat.Bgr24"/>、<see cref="PixelFormat.Gray8"/>
    /// 经池中转一次转成 RGBA8。PNG 入口额外允许 16 位布局（<paramref name="allow16Bit"/>）原样透传；
    /// 其余布局一律拒绝，不按 4 字节静默解释。
    /// 返回值是 ref struct，调用方用 <c>using</c> 保证池块归还；<see cref="SourceView.Stride"/> 是归一化后的行跨度。
    /// </summary>
    private static SourceView NormalizeSource(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        PixelFormat sourceFormat,
        bool allow16Bit = false)
    {
        if (sourceFormat == PixelFormat.Rgba32) return new SourceView(rgba, sourceStride, null, true, PixelFormat.Rgba32);

        // PNG 16 位源（ADR-035，IR-11）：不转 RGBA8，保留原布局交给编码器。
        if (allow16Bit && PixelFormatInfo.Is16Bit(sourceFormat))
        {
            var bpp16 = PixelFormatInfo.BytesPerPixel(sourceFormat);
            if (width <= 0 || height <= 0 || sourceStride < width * bpp16
                || rgba.Length < ((long)sourceStride * (height - 1)) + ((long)width * bpp16))
            {
                return new SourceView(default, 0, null, false, PixelFormat.Rgba32);
            }

            return new SourceView(rgba, sourceStride, null, true, sourceFormat);
        }

        var bpp = sourceFormat switch
        {
            PixelFormat.Bgra32 => 4,
            PixelFormat.Rgb24 or PixelFormat.Bgr24 => 3,
            PixelFormat.Gray8 => 1,
            _ => 0,
        };
        if (bpp == 0) return new SourceView(default, 0, null, false, PixelFormat.Rgba32);
        if (width <= 0 || height <= 0 || sourceStride < width * bpp
            || rgba.Length < ((long)sourceStride * (height - 1)) + ((long)width * bpp))
        {
            return new SourceView(default, 0, null, false, PixelFormat.Rgba32);
        }

        var destinationStride = width * 4;
        var bytes = (int)((long)destinationStride * height);
        // TP12：归一化中转统一走 BufferPool（容量可观测，与解码池同一记账）。
        var rented = BufferPool.Rent(bytes);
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

        return new SourceView(view, destinationStride, rented, true, PixelFormat.Rgba32);
    }

    /// <summary>16 位源降位到 RGBA8：<c>(v + 128) / 257</c>（ADR-035，IR-11 的 BitDepth=8 路径）。</summary>
    private static SourceView Downcast16ToRgba8(ReadOnlySpan<byte> source, int width, int height, int stride, PixelFormat format)
    {
        var sourceBpp = PixelFormatInfo.BytesPerPixel(format);
        if (sourceBpp == 0) return new SourceView(default, 0, null, false, PixelFormat.Rgba32);

        var destinationStride = width * 4;
        var bytes = (int)((long)destinationStride * height);
        var rented = BufferPool.Rent(bytes);
        var view = rented.AsSpan(0, bytes);
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * stride, width * sourceBpp);
            var target = view.Slice(y * destinationStride, destinationStride);
            for (var x = 0; x < width; x++)
            {
                var s = x * sourceBpp;
                var t = x * 4;
                switch (format)
                {
                    case PixelFormat.Rgba64:
                        target[t] = Downcast(ReadLittleEndian(row, s));
                        target[t + 1] = Downcast(ReadLittleEndian(row, s + 2));
                        target[t + 2] = Downcast(ReadLittleEndian(row, s + 4));
                        target[t + 3] = Downcast(ReadLittleEndian(row, s + 6));
                        break;

                    case PixelFormat.Rgb48:
                        target[t] = Downcast(ReadLittleEndian(row, s));
                        target[t + 1] = Downcast(ReadLittleEndian(row, s + 2));
                        target[t + 2] = Downcast(ReadLittleEndian(row, s + 4));
                        target[t + 3] = 255;
                        break;

                    default: // Gray16
                        var gray = Downcast(ReadLittleEndian(row, s));
                        target[t] = gray;
                        target[t + 1] = gray;
                        target[t + 2] = gray;
                        target[t + 3] = 255;
                        break;
                }
            }
        }

        return new SourceView(view, destinationStride, rented, true, PixelFormat.Rgba32);
    }

    private static ushort ReadLittleEndian(ReadOnlySpan<byte> data, int offset) =>
        (ushort)(data[offset] | data[offset + 1] << 8);

    private static byte Downcast(ushort value) => (byte)((value + 128) / 257);

    private ref struct SourceView
    {
        private byte[]? _rented;

        internal SourceView(ReadOnlySpan<byte> pixels, int stride, byte[]? rented, bool ok, PixelFormat sourceFormat)
        {
            Pixels = pixels;
            Stride = stride;
            _rented = rented;
            Ok = ok;
            SourceFormat = sourceFormat;
        }

        internal ReadOnlySpan<byte> Pixels { get; }

        /// <summary>归一化后的行跨度：Rgba32 沿用调用方 stride，其余布局为 <c>width × 4</c>。</summary>
        internal int Stride { get; }

        internal bool Ok { get; }

        /// <summary>归一化后的布局：8 位入口恒为 Rgba32；PNG 16 位源保留原布局。</summary>
        internal PixelFormat SourceFormat { get; }

        /// <summary>幂等归还（2026-12-14）：归还后置空，using 与手动调用叠加不再双重入池。</summary>
        public void Dispose()
        {
            var rented = _rented;
            _rented = null;
            if (rented is not null) BufferPool.Return(rented);
        }
    }
}
