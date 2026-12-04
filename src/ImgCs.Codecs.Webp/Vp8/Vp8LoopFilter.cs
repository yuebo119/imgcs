// VP8 环路滤波（RFC 6386 第 15 节）：简单滤波只作用于亮度，常规滤波区分宏块边与子块边。
namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    private void LoopFilterFrame()
    {
        var active = 0;
        var max = 0;
        var sum = 0;
        for (var i = 0; i < _mbCount; i++)
        {
            var level = MacroblockFilterLevel(i);
            if (level > 0) active++;
            if (level > max) max = level;
            sum += level;
        }

        FilterStats = (active, max, sum);

        for (var mbRow = 0; mbRow < _mbRows; mbRow++)
        {
            for (var mbColumn = 0; mbColumn < _mbColumns; mbColumn++)
            {
                var mbIndex = mbRow * _mbColumns + mbColumn;
                var level = MacroblockFilterLevel(mbIndex);
                if (level == 0) continue;

                var interior = InteriorLimit(level);
                var hevThreshold = HevThreshold(level);
                var mbEdgeLimit = ((level + 2) * 2) + interior;
                var subEdgeLimit = (level * 2) + interior;
                var skipInner = _mbYMode[mbIndex] != BModePred && _mbSkip[mbIndex];

                var y0 = mbRow * 16;
                var yx = mbColumn * 16;
                var c0 = mbRow * 8;
                var cx = mbColumn * 8;

                if (mbColumn > 0)
                {
                    FilterEdge(_y, _yStride, yx, y0, 1, 0, 16, true, interior, mbEdgeLimit, hevThreshold);
                    FilterEdge(_u, _uvStride, cx, c0, 1, 0, 8, true, interior, mbEdgeLimit, hevThreshold);
                    FilterEdge(_v, _uvStride, cx, c0, 1, 0, 8, true, interior, mbEdgeLimit, hevThreshold);
                }

                if (!skipInner)
                {
                    for (var offset = 4; offset < 16; offset += 4)
                    {
                        FilterEdge(_y, _yStride, yx + offset, y0, 1, 0, 16, false, interior, subEdgeLimit, hevThreshold);
                    }

                    FilterEdge(_u, _uvStride, cx + 4, c0, 1, 0, 8, false, interior, subEdgeLimit, hevThreshold);
                    FilterEdge(_v, _uvStride, cx + 4, c0, 1, 0, 8, false, interior, subEdgeLimit, hevThreshold);
                }

                if (mbRow > 0)
                {
                    FilterEdge(_y, _yStride, yx, y0, 0, 1, 16, true, interior, mbEdgeLimit, hevThreshold);
                    FilterEdge(_u, _uvStride, cx, c0, 0, 1, 8, true, interior, mbEdgeLimit, hevThreshold);
                    FilterEdge(_v, _uvStride, cx, c0, 0, 1, 8, true, interior, mbEdgeLimit, hevThreshold);
                }

                if (!skipInner)
                {
                    for (var offset = 4; offset < 16; offset += 4)
                    {
                        FilterEdge(_y, _yStride, yx, y0 + offset, 0, 1, 16, false, interior, subEdgeLimit, hevThreshold);
                    }

                    FilterEdge(_u, _uvStride, cx, c0 + 4, 0, 1, 8, false, interior, subEdgeLimit, hevThreshold);
                    FilterEdge(_v, _uvStride, cx, c0 + 4, 0, 1, 8, false, interior, subEdgeLimit, hevThreshold);
                }
            }
        }
    }

    private int MacroblockFilterLevel(int mbIndex)
    {
        var segment = _mbSegment[mbIndex];
        // T-F16：原条件 `A && B && C || A` 中前两项被末项短路，恒等于 A（_segmentationEnabled），
        // 简化后行为不变。
        var level = _segmentationEnabled
            ? (_absoluteSegmentMode ? _segmentFilter[segment] : _filterLevel + _segmentFilter[segment])
            : _filterLevel;
        if (_filterAdjustment)
        {
            var modeIndex = _mbYMode[mbIndex] == BModePred ? 0 : 1;
            level += _refFrameDeltas[0] + _modeDeltas[modeIndex];
        }

        return Math.Clamp(level, 0, 63);
    }

    private int InteriorLimit(int level)
    {
        var interior = level;
        if (_sharpness != 0)
        {
            interior >>= _sharpness > 4 ? 2 : 1;
            if (interior > 9 - _sharpness) interior = 9 - _sharpness;
        }

        return interior == 0 ? 1 : interior;
    }

    private static int HevThreshold(int level)
    {
        if (level >= 40) return 2;
        return level >= 15 ? 1 : 0;
    }

    private void FilterEdge(byte[] plane, int stride, int x, int y, int dx, int dy, int length, bool interMacroblock, int interior, int edge, int hevThreshold)
    {
        // (dx, dy) 是「跨边」方向：垂直边为 (1,0)、水平边为 (0,1)。
        // 沿边步进必须取它的正交方向，否则会把 16 个采样点铺在跨边方向上（这是此前的缺陷：
        // 同一组 dx/dy 既当沿边又当跨边，两条边的方向互换，且沿 x 铺 16 点后 ±4 会越过平面右界）。
        var stepX = dy;
        var stepY = dx;
        for (var step = 0; step < length; step += 4)
        {
            var px = x + stepX * step;
            var py = y + stepY * step;
            FilterSegment(plane, stride, px, py, dx, dy, interMacroblock, interior, edge, hevThreshold);
        }
    }

    private void FilterSegment(byte[] plane, int stride, int x, int y, int dx, int dy, bool interMacroblock, int interior, int edge, int hevThreshold)
    {
        var p3 = Pixel(plane, stride, x - 4 * dx, y - 4 * dy);
        var p2 = Pixel(plane, stride, x - 3 * dx, y - 3 * dy);
        var p1 = Pixel(plane, stride, x - 2 * dx, y - 2 * dy);
        var p0 = Pixel(plane, stride, x - dx, y - dy);
        var q0 = Pixel(plane, stride, x, y);
        var q1 = Pixel(plane, stride, x + dx, y + dy);
        var q2 = Pixel(plane, stride, x + 2 * dx, y + 2 * dy);
        var q3 = Pixel(plane, stride, x + 3 * dx, y + 3 * dy);

        if (_simpleFilter)
        {
            if (ReferenceEquals(plane, _u) || ReferenceEquals(plane, _v)) return;
            if (Math.Abs(p0 - q0) * 2 + Math.Abs(p1 - q1) / 2 <= edge)
            {
                CommonAdjust(true, p1, p0, q0, q1, out var newP0, out var newQ0);
                SetPixel(plane, stride, x - dx, y - dy, newP0);
                SetPixel(plane, stride, x, y, newQ0);
            }

            return;
        }

        if (!FilterYes(interior, edge, p2, p1, p0, q0, q1, q2)) return;
        var highVariance = Math.Abs(p1 - p0) > hevThreshold || Math.Abs(q1 - q0) > hevThreshold;

        if (interMacroblock)
        {
            if (highVariance)
            {
                CommonAdjust(true, p1, p0, q0, q1, out var newP0, out var newQ0);
                SetPixel(plane, stride, x - dx, y - dy, newP0);
                SetPixel(plane, stride, x, y, newQ0);
                return;
            }

            var w = Clip8((p1 - 128) - (q1 - 128) + 3 * ((q0 - 128) - (p0 - 128)));
            var a = Clip8((27 * w + 63) >> 7);
            SetPixel(plane, stride, x, y, Saturate(q0 - 128 - a));
            SetPixel(plane, stride, x - dx, y - dy, Saturate(p0 - 128 + a));
            a = Clip8((18 * w + 63) >> 7);
            SetPixel(plane, stride, x + dx, y + dy, Saturate(q1 - 128 - a));
            SetPixel(plane, stride, x - 2 * dx, y - 2 * dy, Saturate(p1 - 128 + a));
            a = Clip8((9 * w + 63) >> 7);
            SetPixel(plane, stride, x + 2 * dx, y + 2 * dy, Saturate(q2 - 128 - a));
            SetPixel(plane, stride, x - 3 * dx, y - 3 * dy, Saturate(p2 - 128 + a));
            _ = p3;
            _ = q3;
            return;
        }

        var adjustment = (CommonAdjust(highVariance, p1, p0, q0, q1, out var subP0, out var subQ0) + 1) >> 1;
        SetPixel(plane, stride, x - dx, y - dy, subP0);
        SetPixel(plane, stride, x, y, subQ0);
        if (!highVariance)
        {
            SetPixel(plane, stride, x + dx, y + dy, Saturate(q1 - 128 - adjustment));
            SetPixel(plane, stride, x - 2 * dx, y - 2 * dy, Saturate(p1 - 128 + adjustment));
        }
    }

    private static bool FilterYes(int interior, int edge, int p2, int p1, int p0, int q0, int q1, int q2)
    {
        return Math.Abs(p0 - q0) * 2 + Math.Abs(p1 - q1) / 2 <= edge
               && Math.Abs(p2 - p1) <= interior
               && Math.Abs(p1 - p0) <= interior
               && Math.Abs(q2 - q1) <= interior
               && Math.Abs(q1 - q0) <= interior;
    }

    private static int CommonAdjust(bool useOuterTaps, int p1, int p0, int q0, int q1, out int newP0, out int newQ0)
    {
        var s1 = p1 - 128;
        var s0 = p0 - 128;
        var t0 = q0 - 128;
        var t1 = q1 - 128;
        var a = Clip8((useOuterTaps ? Clip8(s1 - t1) : 0) + 3 * (t0 - s0));
        var b = Clip8(a + 3) >> 3;
        var adjustment = Clip8(a + 4) >> 3;
        newQ0 = Saturate(t0 - adjustment);
        newP0 = Saturate(s0 + b);
        return adjustment;
    }

    private static int Clip8(int value) => value < -128 ? -128 : value > 127 ? 127 : value;

    private static int Saturate(int signedValue) => Clip8(signedValue) + 128;

    private static int Pixel(byte[] plane, int stride, int x, int y) => plane[(y + 1) * stride + x + 1];

    private static void SetPixel(byte[] plane, int stride, int x, int y, int value) => plane[(y + 1) * stride + x + 1] = (byte)value;
}
