// 行写出：分量条带 → 上采样 → 色彩转换 → 目标缓冲（RGBA8 / Rgb24 / Gray8 按 OutputBytesPerPixel）。
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Jpeg;

internal sealed class JpegRowWriter
{
    private readonly JpegFrame _frame;
    private readonly ComponentPlane[] _planes;
    private readonly byte[]? _chromaVerticalA;
    private readonly byte[]? _chromaVerticalB;
    private readonly byte[]? _chromaFullA;
    private readonly byte[]? _chromaFullB;
    // 4 分量（CMYK/YCCK）的第 4 个分量（K）需要独立的垂直/水平暂存。
    private readonly byte[]? _chromaVerticalC;
    private readonly byte[]? _chromaFullC;
    private readonly int _bytesPerPixel;
    private readonly byte[]? _rgbaLine;

    public JpegRowWriter(JpegFrame frame, ComponentPlane[] planes, int bytesPerPixel = 4)
    {
        _frame = frame;
        _planes = planes;
        _bytesPerPixel = bytesPerPixel;
        // Rgb24 直写：彩色路径仍由 4 字节内核产出，再按行转 3 字节，整图中转降为单行中转。
        _rgbaLine = bytesPerPixel == 3 ? new byte[(frame.Width * 4) + 16] : null;

        if (frame.ComponentCount == 4)
        {
            var maxChromaStride = Math.Max(planes[1].StripStride, Math.Max(planes[2].StripStride, planes[3].StripStride));
            _chromaVerticalA = new byte[maxChromaStride];
            _chromaVerticalB = new byte[maxChromaStride];
            _chromaVerticalC = new byte[maxChromaStride];
            _chromaFullA = new byte[frame.Width + 16];
            _chromaFullB = new byte[frame.Width + 16];
            _chromaFullC = new byte[frame.Width + 16];
            return;
        }

        if (frame.ComponentCount != 3) return;

        var maxChroma = Math.Max(planes[1].StripStride, planes[2].StripStride);
        _chromaVerticalA = new byte[maxChroma];
        _chromaVerticalB = new byte[maxChroma];
        _chromaFullA = new byte[frame.Width + 16];
        _chromaFullB = new byte[frame.Width + 16];
    }

    /// <summary>写出某个 MCU 行覆盖的全部输出行。</summary>
    public void WriteRows(int mcuRow, Span<byte> destination, int stride)
    {
        var rowsPerMcu = _frame.MaxVerticalSampling * 8;
        var startY = mcuRow * rowsPerMcu;

        for (var row = 0; row < rowsPerMcu; row++)
        {
            var y = startY + row;
            if (y >= _frame.Height) break;

            var destinationRow = destination.Slice(y * stride, _frame.Width * _bytesPerPixel);
            var lumaRow = PlaneRow(_planes[0], mcuRow, row);

            if (_frame.ComponentCount == 1)
            {
                // 灰度直写（ADR-035，IR-06 6b）：Gray8 写亮度平面，Rgb24 写三通道复制。
                if (_bytesPerPixel == 1)
                {
                    lumaRow[.._frame.Width].CopyTo(destinationRow);
                }
                else if (_bytesPerPixel == 3)
                {
                    for (var x = 0; x < _frame.Width; x++)
                    {
                        var gray = lumaRow[x];
                        destinationRow[x * 3] = gray;
                        destinationRow[x * 3 + 1] = gray;
                        destinationRow[x * 3 + 2] = gray;
                    }
                }
                else
                {
                    ColorConvert.GrayToRgba(lumaRow[.._frame.Width], destinationRow, _frame.Width);
                }

                continue;
            }

            if (_frame.ComponentCount == 4)
            {
                // CMYK（transform 0）与 YCCK（transform 2）共用 4 平面写出（ADR-033）。
                // 分量 0 由采样校验保证取最大采样率，其余分量按各自采样率上采样。
                var c1 = FullRow(_planes[1], mcuRow, row, _chromaVerticalA!, _chromaFullA!);
                var c2 = FullRow(_planes[2], mcuRow, row, _chromaVerticalB!, _chromaFullB!);
                var c3 = FullRow(_planes[3], mcuRow, row, _chromaVerticalC!, _chromaFullC!);
                if (_frame.AdobeTransform == 2)
                {
                    if (_bytesPerPixel == 3)
                    {
                        ColorConvert.YcckToRgba(lumaRow[.._frame.Width], c1, c2, c3, _rgbaLine!, _frame.Width);
                        PixelOps.RgbaToRgb(_rgbaLine!, _frame.Width * 4, destinationRow, _frame.Width * 3, _frame.Width, 1);
                    }
                    else
                    {
                        ColorConvert.YcckToRgba(lumaRow[.._frame.Width], c1, c2, c3, destinationRow, _frame.Width);
                    }
                }
                else
                {
                    if (_bytesPerPixel == 3)
                    {
                        ColorConvert.CmykToRgba(lumaRow[.._frame.Width], c1, c2, c3, _rgbaLine!, _frame.Width);
                        PixelOps.RgbaToRgb(_rgbaLine!, _frame.Width * 4, destinationRow, _frame.Width * 3, _frame.Width, 1);
                    }
                    else
                    {
                        ColorConvert.CmykToRgba(lumaRow[.._frame.Width], c1, c2, c3, destinationRow, _frame.Width);
                    }
                }

                continue;
            }

            var cbRow = ChromaRow(_planes[1], mcuRow, row, _chromaVerticalA!);
            var crRow = ChromaRow(_planes[2], mcuRow, row, _chromaVerticalB!);

            // 水平上采样按各分量自身的采样率判断（P0-C03）：Cb 与 Cr 采样率可以不同，
            // 原实现只按 Cb 判断并对两者都做 2 倍上采样。
            if (_frame.MaxHorizontalSampling != _planes[1].Component.HorizontalSampling)
            {
                Upsample.Horizontal2(cbRow, _chromaFullA!);
                cbRow = _chromaFullA!.AsSpan(0, _frame.Width);
            }

            if (_frame.MaxHorizontalSampling != _planes[2].Component.HorizontalSampling)
            {
                Upsample.Horizontal2(crRow, _chromaFullB!);
                crRow = _chromaFullB!.AsSpan(0, _frame.Width);
            }

            if (_bytesPerPixel == 3)
            {
                ColorConvert.YCbCrToRgba(lumaRow[.._frame.Width], cbRow[.._frame.Width], crRow[.._frame.Width], _rgbaLine!, _frame.Width);
                PixelOps.RgbaToRgb(_rgbaLine!, _frame.Width * 4, destinationRow, _frame.Width * 3, _frame.Width, 1);
            }
            else
            {
                ColorConvert.YCbCrToRgba(lumaRow[.._frame.Width], cbRow[.._frame.Width], crRow[.._frame.Width], destinationRow, _frame.Width);
            }
        }
    }

    /// <summary>保存本 MCU 行各降采样分量的末行，供下一条的垂直滤波上光晕使用。</summary>
    public void SaveLastRow(int mcuRow)
    {
        for (var c = 0; c < _planes.Length; c++)
        {
            var plane = _planes[c];
            if (_frame.MaxVerticalSampling == plane.Component.VerticalSampling) continue;

            var strip = plane.Slot(mcuRow);
            var offset = (plane.StripHeight - 1) * plane.StripStride;
            strip.AsSpan(offset, plane.StripStride).CopyTo(plane.SavedLastRow);
        }
    }

    private ReadOnlySpan<byte> PlaneRow(ComponentPlane plane, int mcuRow, int row)
    {
        var strip = plane.Slot(mcuRow);
        var sourceRow = row * plane.Component.VerticalSampling / _frame.MaxVerticalSampling;
        return strip.AsSpan(sourceRow * plane.StripStride, plane.StripStride);
    }

    /// <summary>产量某分量在输出行的全宽像素：先垂直上采样，再按需水平上采样。</summary>
    private ReadOnlySpan<byte> FullRow(ComponentPlane plane, int mcuRow, int row, byte[] verticalScratch, byte[] fullRow)
    {
        var source = ChromaRow(plane, mcuRow, row, verticalScratch);
        if (_frame.MaxHorizontalSampling != plane.Component.HorizontalSampling)
        {
            Upsample.Horizontal2(source, fullRow);
            return fullRow.AsSpan(0, _frame.Width);
        }

        return source[.._frame.Width];
    }

    private ReadOnlySpan<byte> ChromaRow(ComponentPlane plane, int mcuRow, int row, byte[] verticalScratch)
    {        var component = plane.Component;
        var factor = _frame.MaxVerticalSampling / component.VerticalSampling;
        if (factor == 1)
        {
            return PlaneRow(plane, mcuRow, row);
        }

        var strip = plane.Slot(mcuRow);
        var nextStrip = plane.Slot(mcuRow + 1);
        var sourceRow = row * component.VerticalSampling / _frame.MaxVerticalSampling;
        if (sourceRow >= plane.StripHeight) sourceRow = plane.StripHeight - 1;

        ReadOnlySpan<byte> current = strip.AsSpan(sourceRow * plane.StripStride, plane.StripStride);
        // 上光晕：条带首行取上一 MCU 行末行；整图首行复制延拓。
        ReadOnlySpan<byte> above = sourceRow > 0
            ? strip.AsSpan((sourceRow - 1) * plane.StripStride, plane.StripStride)
            : (mcuRow > 0 ? plane.SavedLastRow.AsSpan(0, plane.StripStride) : current);
        // 下光晕：条带末行取下一 MCU 行首行；整图末行复制延拓。
        ReadOnlySpan<byte> below = sourceRow + 1 < plane.StripHeight
            ? strip.AsSpan((sourceRow + 1) * plane.StripStride, plane.StripStride)
            : (mcuRow + 1 < _frame.McuRows ? nextStrip.AsSpan(0, plane.StripStride) : current);

        var even = (row & 1) == 0;
        Upsample.VerticalRow(above, current, below, even, verticalScratch.AsSpan(0, plane.StripStride));
        return verticalScratch.AsSpan(0, plane.StripStride);
    }
}
