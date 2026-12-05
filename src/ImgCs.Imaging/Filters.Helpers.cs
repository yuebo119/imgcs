namespace ImgCs.Imaging;

/// <summary>滤镜共用的数值辅助：BT.601 亮度、钳位、RGB/HSV 互转。</summary>
internal static partial class Filters
{
    /// <summary>BT.601 亮度整数近似：(299R + 587G + 114B + 500) / 1000。合成与滤镜共用（B-9）。</summary>
    internal static byte Luma(byte r, byte g, byte b) => (byte)((299 * r + 587 * g + 114 * b + 500) / 1000);

    private static byte Clamp(int value) => value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;

    /// <summary>RGB 到 HSV：hue 单位度 [0,360)，saturation 与 value 为 [0,1]。</summary>
    private static void RgbToHsv(byte r, byte g, byte b, out double hue, out double saturation, out double value)
    {
        var rn = r / 255.0;
        var gn = g / 255.0;
        var bn = b / 255.0;
        var max = Math.Max(rn, Math.Max(gn, bn));
        var min = Math.Min(rn, Math.Min(gn, bn));
        var delta = max - min;
        value = max;
        saturation = max <= 0 ? 0 : delta / max;
        if (delta <= 0)
        {
            hue = 0;
            return;
        }

        if (max == rn) hue = 60.0 * (((gn - bn) / delta) % 6.0);
        else if (max == gn) hue = 60.0 * ((bn - rn) / delta + 2.0);
        else hue = 60.0 * ((rn - gn) / delta + 4.0);
        if (hue < 0) hue += 360.0;
    }

    /// <summary>HSV 到 RGB：hue 单位度，saturation 与 value 为 [0,1]。</summary>
    private static void HsvToRgb(double hue, double saturation, double value, out byte r, out byte g, out byte b)
    {
        var c = value * saturation;
        var h = hue / 60.0;
        var x = c * (1 - Math.Abs(h % 2.0 - 1));
        double rn, gn, bn;
        if (h < 1) (rn, gn, bn) = (c, x, 0);
        else if (h < 2) (rn, gn, bn) = (x, c, 0);
        else if (h < 3) (rn, gn, bn) = (0, c, x);
        else if (h < 4) (rn, gn, bn) = (0, x, c);
        else if (h < 5) (rn, gn, bn) = (x, 0, c);
        else (rn, gn, bn) = (c, 0, x);

        var m = value - c;
        r = Clamp((int)Math.Round((rn + m) * 255.0));
        g = Clamp((int)Math.Round((gn + m) * 255.0));
        b = Clamp((int)Math.Round((bn + m) * 255.0));
    }
}
