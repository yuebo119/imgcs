using ImgCs.Primitives.Pixels;

namespace ImgCs.Codecs.Png;

// PNG 有损调色板支持透明（ADR-035，IR-14）：透明索引 + 3 档半透明 + RGB 量化。
// 全透明像素映射到索引 0；半透明按 alpha 分 64/128/192 三档；不透明像素走 Wu 量化。
internal static partial class PngCodec
{
    private static readonly byte[] SemiTransparentAlphas = [0, 64, 128, 192];

    private static bool TryBuildLossyPaletteWithAlpha(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int stride,
        PngEncodeOptions options,
        out ChosenFormat format)
    {
        format = default;

        var hasAlpha = false;
        for (var y = 0; y < height && !hasAlpha; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (row[x * 4 + 3] != 255)
                {
                    hasAlpha = true;
                    break;
                }
            }
        }

        if (!hasAlpha) return false;

        // 只量化不透明像素：紧凑成单行 RGBA 缓冲。
        var opaqueCount = 0;
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (row[x * 4 + 3] == 255) opaqueCount++;
            }
        }

        var opaquePixels = new byte[Math.Max(1, opaqueCount) * 4];
        var write = 0;
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (row[x * 4 + 3] != 255) continue;
                var offset = x * 4;
                opaquePixels[write++] = row[offset];
                opaquePixels[write++] = row[offset + 1];
                opaquePixels[write++] = row[offset + 2];
                opaquePixels[write++] = 255;
            }
        }

        var colorBudget = Math.Max(2, options.PaletteColors - SemiTransparentAlphas.Length);
        if (WuQuantizer.Build(opaquePixels, Math.Max(1, opaqueCount), 1, Math.Max(1, opaqueCount) * 4, colorBudget, options.Dither, out var quantized) != QuantizeStatus.Ok)
        {
            return false;
        }

        var colorOffset = SemiTransparentAlphas.Length;
        var paletteCount = colorOffset + quantized.ColorCount;
        var plte = new byte[paletteCount * 3];
        var trns = new byte[paletteCount];
        for (var i = 0; i < SemiTransparentAlphas.Length; i++)
        {
            // 透明项 RGB 取黑，alpha 为档位值（0 表示全透明）。
            trns[i] = SemiTransparentAlphas[i];
        }

        for (var i = 0; i < quantized.ColorCount; i++)
        {
            plte[(colorOffset + i) * 3] = quantized.Palette[i * 3];
            plte[(colorOffset + i) * 3 + 1] = quantized.Palette[i * 3 + 1];
            plte[(colorOffset + i) * 3 + 2] = quantized.Palette[i * 3 + 2];
            trns[colorOffset + i] = 255;
        }

        var indices = new byte[width * height];
        var cache = new int[32768];
        Array.Fill(cache, -1);
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var offset = x * 4;
                var alpha = row[offset + 3];
                if (alpha < 255)
                {
                    indices[y * width + x] = alpha switch
                    {
                        0 => 0,
                        < 64 => 1,
                        < 128 => 2,
                        _ => 3,
                    };
                    continue;
                }

                var key = (row[offset] >> 3) << 10 | (row[offset + 1] >> 3) << 5 | (row[offset + 2] >> 3);
                var nearest = cache[key];
                if (nearest < 0)
                {
                    nearest = NearestQuantized(quantized.Palette, row[offset], row[offset + 1], row[offset + 2]);
                    cache[key] = nearest;
                }

                indices[y * width + x] = (byte)(colorOffset + nearest);
            }
        }

        format = new ChosenFormat(3, PaletteBitDepth(paletteCount), plte, trns, null, indices);
        return true;
    }

    private static int NearestQuantized(byte[] palette, int r, int g, int b)
    {
        var best = 0;
        var bestDistance = int.MaxValue;
        for (var i = 0; i < palette.Length / 3; i++)
        {
            var dr = r - palette[i * 3];
            var dg = g - palette[i * 3 + 1];
            var db = b - palette[i * 3 + 2];
            var distance = dr * dr + dg * dg + db * db;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
                if (distance == 0) break;
            }
        }

        return best;
    }
}
