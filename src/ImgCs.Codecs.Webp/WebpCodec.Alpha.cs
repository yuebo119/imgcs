// WebP ALPH 块的合成与反滤波（从 WebpCodec.cs 拆出，逻辑未变）。
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp;

internal static partial class WebpCodec
{
    /// <summary>ALPH 块：1 字节头（压缩方式 2 位、过滤方式 2 位、预处理 2 位）+ 位流。</summary>
    private static bool TryApplyAlpha(ReadOnlySpan<byte> payload, Span<byte> destination, int stride, int width, int height)
    {
        if (payload.Length < 1) return false;
        var header = payload[0];
        var compression = header & 3;
        var filter = (header >> 2) & 3;
        var preprocessing = (header >> 4) & 3;
        var bitstream = payload[1..];
        var pixelCount = width * height;

        // 审计修复（2026-12-14）：预处理位（级别缩减）此前不读不校验，此类 alpha 静默解错。
        // 未实现级别缩减逆变换，非 0 值显式不支持。
        if (preprocessing != 0) return false;

        // filter ≠ 0 时反滤波要就地改写，整帧 alpha 缓冲不能省；请求视图固定为 pixelCount，
        // 避免把池块的实际容量误当成有效像素长度。
        using var alphaOwner = new PooledBuffer(pixelCount);
        var alpha = alphaOwner.View;
        if (compression == 0)
        {
            if (bitstream.Length < pixelCount) return false;
            bitstream[..pixelCount].CopyTo(alpha);
        }
        else if (compression == 1)
        {
            if (!Vp8lDecoder.TryDecodeAlpha(bitstream, width, height, alpha)) return false;
        }
        else
        {
            return false;
        }

        if (filter != 0 && !UnfilterAlpha(alpha, width, height, filter)) return false;

        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            var sourceRow = alpha.Slice(y * width, width);
            for (var x = 0; x < width; x++) row[x * 4 + 3] = sourceRow[x];
        }

        return true;
    }

    private static bool UnfilterAlpha(Span<byte> alpha, int width, int height, int filter)
    {
        if (filter is < 1 or > 3) return false;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = y * width + x;
                int predictor;
                if (x == 0 && y == 0)
                {
                    predictor = 0;
                }
                else if (x == 0)
                {
                    predictor = alpha[index - width];
                }
                else if (y == 0)
                {
                    predictor = alpha[index - 1];
                }
                else
                {
                    predictor = filter switch
                    {
                        1 => alpha[index - 1],
                        2 => alpha[index - width],
                        _ => Math.Clamp(alpha[index - 1] + alpha[index - width] - alpha[index - width - 1], 0, 255),
                    };
                }

                alpha[index] = (byte)((predictor + alpha[index]) & 0xFF);
            }
        }

        return true;
    }
}
