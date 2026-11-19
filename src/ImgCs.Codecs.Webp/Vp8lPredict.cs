// VP8L 空间预测（transform 类型 0）：编码端算残差与解码端逆变换共用的单一实现。
// 模式表与边界覆盖规则两处共用，避免编解码分叉。
namespace ImgCs.Codecs.Webp;

internal static class Vp8lPredict
{
    /// <summary>预测值：14 种模式，通道独立运算。left/top/topRight/topLeft 为已重建像素（编码端即原图像素）。</summary>
    public static uint Predict(int mode, uint left, uint top, uint topRight, uint topLeft) =>
        mode switch
        {
            0 => 0xFF000000u,
            1 => left,
            2 => top,
            3 => topRight,
            4 => topLeft,
            5 => Average2(Average2(left, topRight), top),
            6 => Average2(left, topLeft),
            7 => Average2(left, top),
            8 => Average2(topLeft, top),
            9 => Average2(top, topRight),
            10 => Average2(Average2(left, topLeft), Average2(top, topRight)),
            11 => Select(left, top, topLeft),
            12 => ClampAddSubtractFull(left, top, topLeft),
            13 => ClampAddSubtractHalf(Average2(left, top), topLeft),
            _ => 0xFF000000u,
        };

    /// <summary>取指定坐标的预测值；边界覆盖规则与解码端一致（原点用 0、顶行用 L、左列用 T）。</summary>
    public static uint PredictAt(ReadOnlySpan<uint> pixels, int width, int height, int x, int y, int mode)
    {
        var index = y * width + x;
        var left = x > 0 ? pixels[index - 1] : 0xFF000000u;
        var top = y > 0 ? pixels[index - width] : 0xFF000000u;
        var topLeft = y > 0 && x > 0 ? pixels[index - width - 1] : 0xFF000000u;
        uint topRight;
        if (y == 0) topRight = 0xFF000000u;
        else if (x + 1 < width) topRight = pixels[index - width + 1];
        else topRight = pixels[y * width]; // 右边界：本行最左像素

        if (x == 0 && y == 0) mode = 0;
        else if (y == 0) mode = 1;
        else if (x == 0) mode = 2;

        return Predict(mode, left, top, topRight, topLeft);
    }

    /// <summary>逐通道相减（模 256），用于编码端生成残差。</summary>
    public static uint Subtract(uint a, uint b) =>
        Combine((Channel(a, 3) - Channel(b, 3)) & 0xFF,
                (Channel(a, 2) - Channel(b, 2)) & 0xFF,
                (Channel(a, 1) - Channel(b, 1)) & 0xFF,
                (Channel(a, 0) - Channel(b, 0)) & 0xFF);

    /// <summary>逐通道相加（模 256），用于解码端还原。</summary>
    public static uint Add(uint a, uint b) =>
        Combine((Channel(a, 3) + Channel(b, 3)) & 0xFF,
                (Channel(a, 2) + Channel(b, 2)) & 0xFF,
                (Channel(a, 1) + Channel(b, 1)) & 0xFF,
                (Channel(a, 0) + Channel(b, 0)) & 0xFF);

    private static uint Average2(uint a, uint b) =>
        Combine((Channel(a, 3) + Channel(b, 3)) >> 1,
                (Channel(a, 2) + Channel(b, 2)) >> 1,
                (Channel(a, 1) + Channel(b, 1)) >> 1,
                (Channel(a, 0) + Channel(b, 0)) >> 1);

    private static uint Select(uint left, uint top, uint topLeft)
    {
        var pAlpha = Channel(left, 3) + Channel(top, 3) - Channel(topLeft, 3);
        var pRed = Channel(left, 2) + Channel(top, 2) - Channel(topLeft, 2);
        var pGreen = Channel(left, 1) + Channel(top, 1) - Channel(topLeft, 1);
        var pBlue = Channel(left, 0) + Channel(top, 0) - Channel(topLeft, 0);

        var pL = Math.Abs(pAlpha - Channel(left, 3)) + Math.Abs(pRed - Channel(left, 2)) +
                 Math.Abs(pGreen - Channel(left, 1)) + Math.Abs(pBlue - Channel(left, 0));
        var pT = Math.Abs(pAlpha - Channel(top, 3)) + Math.Abs(pRed - Channel(top, 2)) +
                 Math.Abs(pGreen - Channel(top, 1)) + Math.Abs(pBlue - Channel(top, 0));
        return pL < pT ? left : top;
    }

    private static uint ClampAddSubtractFull(uint a, uint b, uint c) =>
        Combine(Clamp(Channel(a, 3) + Channel(b, 3) - Channel(c, 3)),
                Clamp(Channel(a, 2) + Channel(b, 2) - Channel(c, 2)),
                Clamp(Channel(a, 1) + Channel(b, 1) - Channel(c, 1)),
                Clamp(Channel(a, 0) + Channel(b, 0) - Channel(c, 0)));

    private static uint ClampAddSubtractHalf(uint a, uint b) =>
        Combine(Clamp(Channel(a, 3) + (Channel(a, 3) - Channel(b, 3)) / 2),
                Clamp(Channel(a, 2) + (Channel(a, 2) - Channel(b, 2)) / 2),
                Clamp(Channel(a, 1) + (Channel(a, 1) - Channel(b, 1)) / 2),
                Clamp(Channel(a, 0) + (Channel(a, 0) - Channel(b, 0)) / 2));

    private static int Channel(uint pixel, int shift) => (int)((pixel >> (shift * 8)) & 0xFF);

    private static int Clamp(int value) => value < 0 ? 0 : value > 255 ? 255 : value;

    private static uint Combine(int alpha, int red, int green, int blue) =>
        (uint)(alpha << 24 | red << 16 | green << 8 | blue);
}
