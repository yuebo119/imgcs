using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>
/// 组合类滤镜（ADR-017 档三）：像素化与双图层混合。
/// 混合公式按通道做归一化整数运算；alpha 按 source-over 合成，避免半透明叠加时出现硬边。
/// </summary>
internal static class Compositing
{
    /// <summary>像素化：块内取平均后填满整块。blockSize 为 1 时逐像素复制，即恒等。</summary>
    public static void Pixelate(
        ReadOnlySpan<byte> source,
        int stride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height,
        int blockSize,
        in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        Span<long> sums = stackalloc long[4];
        Span<byte> average = stackalloc byte[4];
        for (var blockY = 0; blockY < height; blockY += blockSize)
        {
            var blockEndY = Math.Min(blockY + blockSize, height);
            for (var blockX = 0; blockX < width; blockX += blockSize)
            {
                var blockEndX = Math.Min(blockX + blockSize, width);
                var count = (blockEndY - blockY) * (blockEndX - blockX);

                // 块内求和（long 防止大块溢出）。
                sums.Clear();
                for (var y = blockY; y < blockEndY; y++)
                {
                    var row = source.Slice(y * stride, width * bpp);
                    for (var x = blockX; x < blockEndX; x++)
                    {
                        var p = x * bpp;
                        for (var c = 0; c < bpp && c < 4; c++) sums[c] += row[p + c];
                    }
                }

                for (var c = 0; c < 4; c++)
                {
                    average[c] = c < bpp ? (byte)((sums[c] + count / 2) / count) : (byte)0;
                }

                // 平均色回填整块。
                for (var y = blockY; y < blockEndY; y++)
                {
                    var target = destination.Slice(y * destinationStride, width * bpp);
                    for (var x = blockX; x < blockEndX; x++)
                    {
                        var p = x * bpp;
                        for (var c = 0; c < bpp; c++) target[p + c] = average[c];
                    }
                }
            }
        }
    }

    /// <summary>
    /// 图层混合：overlay 为上层，source 为下层。<paramref name="mode"/> 决定 RGB 混合公式，
    /// <paramref name="opacityPercent"/> 与上层 alpha 共同决定混合权重。
    /// </summary>
    public static void Blend(
        ReadOnlySpan<byte> source,
        int stride,
        ReadOnlySpan<byte> overlay,
        int overlayStride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height,
        BlendMode mode,
        int opacityPercent,
        in PixelFormatInfo.Layout layout,
        in PixelFormatInfo.Layout overlayLayout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        var topBpp = overlayLayout.BytesPerPixel;
        var tr = overlayLayout.RedOffset;
        var tg = overlayLayout.GreenOffset;
        var tb = overlayLayout.BlueOffset;
        var ta = overlayLayout.AlphaOffset;
        for (var y = 0; y < height; y++)
        {
            var baseRow = source.Slice(y * stride, width * bpp);
            var topRow = overlay.Slice(y * overlayStride, width * topBpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                var q = x * topBpp;

                // 上层权重 = 上层 alpha × 不透明度。无 alpha 布局视为全不透明。
                var topAlpha = ta >= 0 ? topRow[q + ta] : 255;
                var weight = topAlpha * opacityPercent / 100;

                // TP09/T-G11：alpha 按 source-over 合成（ao = as + ab*(1-as)），颜色按预乘公式。
                // as 为上层有效 alpha（topAlpha × opacity/255 的归一化等价 = weight/255）。
                // 旧代码 alpha 走 Mix 线性插值，与 source-over 在半透明叠加时数值不一致。
                // 2026-12-14 审计修复：颜色改预乘 source-over——out = (top*as + base*ab*(1-as))/ao；
                // 旧 Mix 线性插值与 ao 不自洽，半透明叠半透明时亮度系统性偏暗（探针 150 vs 正确约 161）。
                // ao==0（两层全透明）时输出透明黑，与 source-over 定义一致。
                if (a0 >= 0)
                {
                    var baseAlpha = baseRow[p + a0];
                    var outAlpha = weight + baseAlpha * (255 - weight) / 255;
                    if (outAlpha <= 0)
                    {
                        target[p + r0] = 0; target[p + g0] = 0; target[p + b0] = 0; target[p + a0] = 0;
                    }
                    else
                    {
                        // 颜色：先按模式取混合色，再 premultiply 到 ao 空间：(mix*weight + base*baseAlpha*(255-weight)/255)/outAlpha
                        target[p + r0] = BlendChannelPremultiplied(baseRow[p + r0], topRow[q + tr], mode, weight, baseAlpha, outAlpha);
                        target[p + g0] = BlendChannelPremultiplied(baseRow[p + g0], topRow[q + tg], mode, weight, baseAlpha, outAlpha);
                        target[p + b0] = BlendChannelPremultiplied(baseRow[p + b0], topRow[q + tb], mode, weight, baseAlpha, outAlpha);
                        target[p + a0] = (byte)Math.Clamp(outAlpha, 0, 255);
                    }
                }
                else
                {
                    target[p + r0] = BlendChannel(baseRow[p + r0], topRow[q + tr], mode, weight);
                    target[p + g0] = BlendChannel(baseRow[p + g0], topRow[q + tg], mode, weight);
                    target[p + b0] = BlendChannel(baseRow[p + b0], topRow[q + tb], mode, weight);
                }
            }
        }
    }

    /// <summary>
    /// 按遮罩混合：遮罩值决定遮罩层（mask 图自身内容）的权重。
    /// 遮罩全白 ⇒ 输出遮罩层内容；全黑 ⇒ 输出 source。这与「遮罩白处可见、黑处透明」的通行语义一致。
    /// </summary>
    public static void ApplyMask(
        ReadOnlySpan<byte> source,
        int stride,
        ReadOnlySpan<byte> mask,
        int maskStride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height,
        MaskSource maskSource,
        int opacityPercent,
        in PixelFormatInfo.Layout layout,
        in PixelFormatInfo.Layout maskLayout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        var maskBpp = maskLayout.BytesPerPixel;
        var maskAlphaOffset = maskLayout.AlphaOffset;
        var maskRedOffset = maskLayout.RedOffset;
        var maskGreenOffset = maskLayout.GreenOffset;
        var maskBlueOffset = maskLayout.BlueOffset;
        for (var y = 0; y < height; y++)
        {
            var baseRow = source.Slice(y * stride, width * bpp);
            var maskRow = mask.Slice(y * maskStride, width * maskBpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                var q = x * maskBpp;
                var maskValue = maskSource == MaskSource.Alpha
                    ? (maskAlphaOffset >= 0 ? maskRow[q + maskAlphaOffset] : (byte)255)
                    : Filters.Luma(maskRow[q + maskRedOffset], maskRow[q + maskGreenOffset], maskRow[q + maskBlueOffset]);
                var weight = maskValue * opacityPercent / 100;

                // weight 表示遮罩层的权重：白 ⇒ 取遮罩层，黑 ⇒ 取 source。
                // 遮罩内容的通道偏移必须用遮罩自身布局（ADR-027 A-5 后允许异布局）。
                target[p + r0] = Mix(baseRow[p + r0], maskRow[q + maskRedOffset], weight);
                target[p + g0] = Mix(baseRow[p + g0], maskRow[q + maskGreenOffset], weight);
                target[p + b0] = Mix(baseRow[p + b0], maskRow[q + maskBlueOffset], weight);
                if (a0 >= 0)
                {
                    var baseAlpha = baseRow[p + a0];
                    var maskAlpha = maskAlphaOffset >= 0 ? maskRow[q + maskAlphaOffset] : (byte)255;
                    target[p + a0] = Mix(baseAlpha, maskAlpha, weight);
                }
            }
        }
    }

    private static byte BlendChannel(byte baseValue, byte topValue, BlendMode mode, int weight)
    {
        int blended = mode switch
        {
            BlendMode.Multiply => baseValue * topValue / 255,
            BlendMode.Screen => 255 - (255 - baseValue) * (255 - topValue) / 255,
            BlendMode.Overlay => baseValue < 128
                ? 2 * baseValue * topValue / 255
                : 255 - 2 * (255 - baseValue) * (255 - topValue) / 255,
            _ => topValue,
        };

        return Mix(baseValue, (byte)Math.Clamp(blended, 0, 255), weight);
    }

    /// <summary>带 alpha 的 Normal 模式颜色：预乘 source-over。(mixed*as + base*ab*(1-as))/ao。
    /// 非 Normal 模式仍按既有 BlendChannel 语义（先模式混合再按 as 插值），仅修正 Normal 的自洽性。
    /// weight 即 as（0..255 标度）；分子除以 255 化归 ao 空间后整除。</summary>
    private static byte BlendChannelPremultiplied(byte baseValue, byte topValue, BlendMode mode, int weight, int baseAlpha, int outAlpha)
    {
        if (mode != BlendMode.Normal)
        {
            return BlendChannel(baseValue, topValue, mode, weight);
        }

        var num = weight * topValue + baseValue * baseAlpha * (255 - weight) / 255;
        var v = num / Math.Max(1, outAlpha);
        return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)v;
    }

    /// <summary>按 weight（0..255）线性混合：weight=0 取 a，weight=255 取 b。</summary>
    private static byte Mix(byte a, byte b, int weight)
    {
        var value = a + (b - a) * weight / 255;
        return value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
    }
}
