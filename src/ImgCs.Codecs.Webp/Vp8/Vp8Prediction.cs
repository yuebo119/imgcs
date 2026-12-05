// VP8 4×4 帧内预测共享内核：解码器与编码器共用同一份预测数学，避免对偶漂移。
// 逻辑与 RFC 6386 第 12.3 节的十种 B 模式一一对应；B_HU 由 default 分支承担。
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Webp.Vp8;

internal static class Vp8Prediction
{
    private static byte Clamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

    private static byte Avg2(byte a, byte b) => (byte)((a + b + 1) >> 1);

    private static byte Avg3(byte a, byte b, byte c) => (byte)((a + 2 * b + c + 2) >> 2);

    private static byte Avg3P(ReadOnlySpan<byte> values, int index) => Avg3(values[index - 1], values[index], values[index + 1]);

    /// <summary>16×16 帧内预测四模式（DC / V / H / TM），RFC 6386 第 12.2 节。</summary>
    public static void Predict16(ReadOnlySpan<byte> plane, int stride, int x, int y, int mode, Span<byte> prediction)
    {
        var topRow = y * stride;
        switch (mode)
        {
            case 0:
            {
                var sum = 0;
                if (y > 0)
                {
                    for (var i = 0; i < 16; i++) sum += plane[topRow + x + i + 1];
                }

                if (x > 0)
                {
                    for (var i = 0; i < 16; i++) sum += plane[(y + i + 1) * stride + x];
                }

                int dc;
                if (y > 0 && x > 0) dc = (sum + 16) >> 5;
                else if (y > 0) dc = (sum + 8) >> 4;
                else if (x > 0) dc = (sum + 8) >> 4;
                else dc = 128;
                prediction.Fill((byte)dc);
                break;
            }
            case 1:
            {
                for (var row = 0; row < 16; row++)
                {
                    for (var i = 0; i < 16; i++) prediction[row * 16 + i] = plane[topRow + x + i + 1];
                }

                break;
            }
            case 2:
            {
                for (var row = 0; row < 16; row++)
                {
                    var value = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 16; i++) prediction[row * 16 + i] = value;
                }

                break;
            }
            default:
            {
                var topLeft = plane[topRow + x];
                for (var row = 0; row < 16; row++)
                {
                    var left = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 16; i++)
                    {
                        prediction[row * 16 + i] = Clamp(left + plane[topRow + x + i + 1] - topLeft);
                    }
                }

                break;
            }
        }
    }

    /// <summary>8×8 色度帧内预测四模式（DC / V / H / TM），RFC 6386 第 12.2 节；编码与解码共用。</summary>
    public static void Predict8(ReadOnlySpan<byte> plane, int stride, int x, int y, int mode, Span<byte> prediction)
    {
        var topRow = y * stride;
        switch (mode)
        {
            case 0:
            {
                var sum = 0;
                if (y > 0)
                {
                    for (var i = 0; i < 8; i++) sum += plane[topRow + x + i + 1];
                }

                if (x > 0)
                {
                    for (var i = 0; i < 8; i++) sum += plane[(y + i + 1) * stride + x];
                }

                int dc;
                if (y > 0 && x > 0) dc = (sum + 8) >> 4;
                else if (y > 0 || x > 0) dc = (sum + 4) >> 3;
                else dc = 128;
                prediction[..64].Fill((byte)dc);
                break;
            }
            case 1:
            {
                for (var row = 0; row < 8; row++)
                {
                    for (var i = 0; i < 8; i++) prediction[(row * 8) + i] = plane[topRow + x + i + 1];
                }

                break;
            }
            case 2:
            {
                for (var row = 0; row < 8; row++)
                {
                    var value = plane[((y + row + 1) * stride) + x];
                    for (var i = 0; i < 8; i++) prediction[(row * 8) + i] = value;
                }

                break;
            }
            default:
            {
                var topLeft = plane[topRow + x];
                for (var row = 0; row < 8; row++)
                {
                    var left = plane[((y + row + 1) * stride) + x];
                    for (var i = 0; i < 8; i++)
                    {
                        prediction[(row * 8) + i] = Clamp(left + plane[topRow + x + i + 1] - topLeft);
                    }
                }

                break;
            }
        }
    }

    /// <summary>
    /// 生成一个 4×4 预测块。plane 含 1 基边界（与解码器平面同构）；x、y 是块左上角在平面中的坐标
    /// （指向左侧邻居列与上方邻居行之间的原点）。macroblockTopRight 提供宏块右上 4 像素，
    /// 供最右子块的上方行第 5 至 8 列使用（RFC 6386 12.3）。
    /// </summary>
    public static void Predict4(
        ReadOnlySpan<byte> plane,
        int stride,
        int x,
        int y,
        int mode,
        ReadOnlySpan<byte> macroblockTopRight,
        Span<byte> prediction)
    {
        Span<byte> above = stackalloc byte[8];
        Span<byte> left = stackalloc byte[4];
        var topRow = y * stride;

        for (var i = 0; i < 8; i++)
        {
            above[i] = (x & 15) == 12 && i >= 4
                ? macroblockTopRight[i - 4]
                : plane[topRow + x + i + 1];
        }

        for (var i = 0; i < 4; i++) left[i] = plane[(y + i + 1) * stride + x];
        var topLeft = plane[topRow + x];

        switch (mode)
        {
            case 0:
            {
                var sum = 4;
                for (var i = 0; i < 4; i++) sum += above[i] + left[i];
                var dc = (byte)(sum >> 3);
                prediction.Fill(dc);
                break;
            }
            case 1:
            {
                // TrueMotion 16 像素 = 4 行 ×（left[row] + above[i] - topLeft）clamp[0,255]。
                // SIMD（BL-124 / ledger 表 7，2026-11-29 接入）：short 域 Vector128<ushort>
                // 8 像素一批（两行：行内 above4 重复 2 次成 8 lane 的行 r/r+1），加 left 广播、
                // 减 topLeft，clamp 后 Sse2.PackUnsignedSaturate 窄化一次写 8 字节。
                // 判定语料 mode 1 占 39.3%；AB 沙盒 UiLow 0.988 / Gradient 0.971 无退化。
                if (Vector128.IsHardwareAccelerated && Sse2.IsSupported)
                {
                    var tl = Vector128.Create((short)topLeft);
                    var above8 = Vector128.Create((short)above[0], (short)above[1], (short)above[2], (short)above[3],
                                                  (short)above[0], (short)above[1], (short)above[2], (short)above[3]);
                    for (var pair = 0; pair < 2; pair++)
                    {
                        var l = Vector128.Create((short)left[pair * 2], (short)left[pair * 2], (short)left[pair * 2], (short)left[pair * 2],
                                                (short)left[pair * 2 + 1], (short)left[pair * 2 + 1], (short)left[pair * 2 + 1], (short)left[pair * 2 + 1]);
                        var v = Vector128.Add(Vector128.Subtract(l, tl), above8);
                        v = Vector128.Min(Vector128.Max(v, Vector128<short>.Zero), Vector128.Create((short)255));
                        var packed = Sse2.PackUnsignedSaturate(v, v);
                        Unsafe.WriteUnaligned(ref prediction[pair * 8], packed.GetLower());
                    }

                    break;
                }

                for (var row = 0; row < 4; row++)
                {
                    for (var i = 0; i < 4; i++)
                    {
                        prediction[row * 4 + i] = Clamp(left[row] + above[i] - topLeft);
                    }
                }

                break;
            }
            case 2:
            {
                for (var i = 0; i < 4; i++)
                {
                    // A[-1] 取 P，故 i=0 用 (P, A0, A1)
                    var value = i == 0 ? Avg3(topLeft, above[0], above[1]) : Avg3P(above, i);
                    prediction[i] = value;
                    prediction[4 + i] = value;
                    prediction[8 + i] = value;
                    prediction[12 + i] = value;
                }

                break;
            }
            case 3:
            {
                var bottom = Avg3(left[2], left[3], left[3]);
                for (var i = 0; i < 4; i++) prediction[12 + i] = bottom;
                for (var row = 2; row >= 0; row--)
                {
                    // L[-1] 取 P，故 row=0 用 (P, L0, L1)
                    var value = row == 0 ? Avg3(topLeft, left[0], left[1]) : Avg3P(left, row);
                    for (var i = 0; i < 4; i++) prediction[row * 4 + i] = value;
                }

                break;
            }
            case 4:
            {
                prediction[0] = Avg3P(above, 1);
                prediction[1] = prediction[4] = Avg3P(above, 2);
                prediction[2] = prediction[5] = prediction[8] = Avg3P(above, 3);
                prediction[3] = prediction[6] = prediction[9] = prediction[12] = Avg3P(above, 4);
                prediction[7] = prediction[10] = prediction[13] = Avg3P(above, 5);
                prediction[11] = prediction[14] = Avg3P(above, 6);
                prediction[15] = Avg3(above[6], above[7], above[7]);
                break;
            }
            case 5:
            {
                // B_RD：E[0..3]=L3..L0，E[4]=P，E[5..8]=A0..A3
                prediction[12] = Avg3(left[3], left[2], left[1]);
                prediction[13] = prediction[8] = Avg3(left[2], left[1], left[0]);
                prediction[14] = prediction[9] = prediction[4] = Avg3(left[1], left[0], topLeft);
                prediction[15] = prediction[10] = prediction[5] = prediction[0] = Avg3(left[0], topLeft, above[0]);
                prediction[11] = prediction[6] = prediction[1] = Avg3(topLeft, above[0], above[1]);
                prediction[7] = prediction[2] = Avg3(above[0], above[1], above[2]);
                prediction[3] = Avg3(above[1], above[2], above[3]);
                break;
            }
            case 6:
            {
                // B_VR：斜线斜率 ±2，混合 avg3 与 avg2
                prediction[12] = Avg3(left[2], left[1], left[0]);
                prediction[8] = Avg3(left[1], left[0], topLeft);
                prediction[13] = prediction[4] = Avg3(left[0], topLeft, above[0]);
                prediction[9] = prediction[0] = Avg2(topLeft, above[0]);
                prediction[14] = prediction[5] = Avg3(topLeft, above[0], above[1]);
                prediction[10] = prediction[1] = Avg2(above[0], above[1]);
                prediction[15] = prediction[6] = Avg3(above[0], above[1], above[2]);
                prediction[11] = prediction[2] = Avg2(above[1], above[2]);
                prediction[7] = Avg3(above[1], above[2], above[3]);
                prediction[3] = Avg2(above[2], above[3]);
                break;
            }
            case 7:
            {
                prediction[0] = Avg2(above[0], above[1]);
                prediction[4] = Avg3(above[0], above[1], above[2]);
                prediction[8] = prediction[1] = Avg2(above[1], above[2]);
                prediction[5] = prediction[12] = Avg3(above[1], above[2], above[3]);
                prediction[9] = prediction[2] = Avg2(above[2], above[3]);
                prediction[13] = prediction[6] = Avg3(above[2], above[3], above[4]);
                prediction[10] = prediction[3] = Avg2(above[3], above[4]);
                prediction[14] = prediction[7] = Avg3(above[3], above[4], above[5]);
                prediction[11] = Avg3(above[4], above[5], above[6]);
                prediction[15] = Avg3(above[5], above[6], above[7]);
                break;
            }
            case 8:
            {
                // B_HD：斜线斜率 ±1/2
                prediction[12] = Avg2(left[3], left[2]);
                prediction[13] = Avg3(left[3], left[2], left[1]);
                prediction[8] = prediction[14] = Avg2(left[2], left[1]);
                prediction[9] = prediction[15] = Avg3(left[2], left[1], left[0]);
                prediction[4] = prediction[10] = Avg2(left[1], left[0]);
                prediction[5] = prediction[11] = Avg3(left[1], left[0], topLeft);
                prediction[0] = prediction[6] = Avg2(left[0], topLeft);
                prediction[1] = prediction[7] = Avg3(left[0], topLeft, above[0]);
                prediction[2] = Avg3(topLeft, above[0], above[1]);
                prediction[3] = Avg3(above[0], above[1], above[2]);
                break;
            }
            default:
            {
                prediction[0] = Avg2(left[0], left[1]);
                prediction[1] = Avg3(left[0], left[1], left[2]);
                prediction[4] = prediction[2] = Avg2(left[1], left[2]);
                prediction[5] = prediction[3] = Avg3(left[1], left[2], left[3]);
                prediction[8] = prediction[6] = Avg2(left[2], left[3]);
                prediction[9] = prediction[7] = Avg3(left[2], left[3], left[3]);
                prediction[10] = prediction[11] = prediction[12] = prediction[13] = prediction[14] = prediction[15] = left[3];
                break;
            }
        }
    }
}
