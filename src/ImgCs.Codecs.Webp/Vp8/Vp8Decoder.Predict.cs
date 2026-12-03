// VP8 反量化与帧内预测：Y2/Y 的 16×16 与 4×4 九模式、色度 8×8 四模式。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    /// <summary>
    /// 反量化 16 个系数：第 0 个用 dcFactor，其余 15 个用 acFactor。
    /// 原为 16 次标量乘法；整块 64 字节正好是两个 Vector256，一次载入、一次乘、一次存储。
    /// 第 0 个元素用掩码换成 dcFactor 的结果。
    /// </summary>
    internal static void DequantizeBlock(ReadOnlySpan<int> coefficients, int dcFactor, int acFactor, Span<int> destination)
    {
        // P0-C09：VP8 token 的 cat6 系数最大约 4095，乘最大反量化因子可超过 short 范围，
        // Loeffler 蝶形的 35468/20091 乘法在 int32 下溢出（静默错像素）。IDCT 输入钳到 int16；
        // 合法流的反量化系数本就在该范围内，钳位对正常码流无影响。
        const int min = short.MinValue;
        const int max = short.MaxValue;
        if (!Vector256.IsHardwareAccelerated)
        {
            destination[0] = Math.Clamp(coefficients[0] * dcFactor, min, max);
            for (var i = 1; i < 16; i++) destination[i] = Math.Clamp(coefficients[i] * acFactor, min, max);
            return;
        }

        ref var sourceRef = ref MemoryMarshal.GetReference(coefficients);
        ref var targetRef = ref MemoryMarshal.GetReference(destination);
        var ac = Vector256.Create(acFactor);
        var minVector = Vector256.Create(min);
        var maxVector = Vector256.Create(max);

        var low = Vector256.Min(Vector256.Max(Vector256.Multiply(Vector256.LoadUnsafe(ref sourceRef), ac), minVector), maxVector);
        var high = Vector256.Min(Vector256.Max(Vector256.Multiply(Vector256.LoadUnsafe(ref sourceRef, 8), ac), minVector), maxVector);

        // 元素 0 换成 dcFactor 的结果：掩码只保留最低 lane。
        // 注意 AndNot(left, right) 是 left & ~right（.NET 语义），不是 Intel andnot 的 ~a & b
        var dcMask = Vector256.Create(-1, 0, 0, 0, 0, 0, 0, 0);
        var dcValue = Vector256.Create(Math.Clamp(coefficients[0] * dcFactor, min, max));
        low = Vector256.BitwiseOr(Vector256.BitwiseAnd(dcMask, dcValue), Vector256.AndNot(low, dcMask));

        Vector256.StoreUnsafe(low, ref targetRef);
        Vector256.StoreUnsafe(high, ref targetRef, 8);
    }

    private void Predict16(int mode, int x, int y)
    {
        var plane = _y;
        var stride = _yStride;
        switch (mode)
        {
            case 0:
            {
                var sum = 0;
                if (y > 0)
                {
                    for (var i = 0; i < 16; i++) sum += plane[(y) * stride + x + i + 1];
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
                for (var i = 0; i < 256; i++) _prediction16[i] = (byte)dc;
                break;
            }
            case 1:
            {
                for (var row = 0; row < 16; row++)
                {
                    for (var i = 0; i < 16; i++) _prediction16[row * 16 + i] = plane[y * stride + x + i + 1];
                }

                break;
            }
            case 2:
            {
                for (var row = 0; row < 16; row++)
                {
                    var value = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 16; i++) _prediction16[row * 16 + i] = value;
                }

                break;
            }
            default:
            {
                var topLeft = plane[y * stride + x];
                for (var row = 0; row < 16; row++)
                {
                    var left = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 16; i++)
                    {
                        _prediction16[row * 16 + i] = Clamp(left + plane[y * stride + x + i + 1] - topLeft);
                    }
                }

                break;
            }
        }
    }

    private void Predict8(int mode, int x, int y, int chroma)
    {
        var plane = chroma == 0 ? _u : _v;
        var stride = _uvStride;
        switch (mode)
        {
            case 0:
            {
                var sum = 0;
                if (y > 0)
                {
                    for (var i = 0; i < 8; i++) sum += plane[y * stride + x + i + 1];
                }

                if (x > 0)
                {
                    for (var i = 0; i < 8; i++) sum += plane[(y + i + 1) * stride + x];
                }

                int dc;
                if (y > 0 && x > 0) dc = (sum + 8) >> 4;
                else if (y > 0) dc = (sum + 4) >> 3;
                else if (x > 0) dc = (sum + 4) >> 3;
                else dc = 128;
                for (var i = 0; i < 64; i++) _prediction8[i] = (byte)dc;
                break;
            }
            case 1:
            {
                for (var row = 0; row < 8; row++)
                {
                    for (var i = 0; i < 8; i++) _prediction8[row * 8 + i] = plane[y * stride + x + i + 1];
                }

                break;
            }
            case 2:
            {
                for (var row = 0; row < 8; row++)
                {
                    var value = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 8; i++) _prediction8[row * 8 + i] = value;
                }

                break;
            }
            default:
            {
                var topLeft = plane[y * stride + x];
                for (var row = 0; row < 8; row++)
                {
                    var left = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 8; i++)
                    {
                        _prediction8[row * 8 + i] = Clamp(left + plane[y * stride + x + i + 1] - topLeft);
                    }
                }

                break;
            }
        }
    }

    private void ComputeMacroblockTopRight(int mbColumn, int mbRow)
    {
        // 右缘子块共用宏块上方的 4 个上右像素（RFC 6386 12.3）
        for (var i = 0; i < 4; i++)
        {
            if (mbRow == 0)
            {
                _macroblockTopRight[i] = 127;
            }
            else if (mbColumn == _mbColumns - 1)
            {
                _macroblockTopRight[i] = _y[(mbRow * 16) * _yStride + mbColumn * 16 + 15 + 1];
            }
            else
            {
                _macroblockTopRight[i] = _y[(mbRow * 16) * _yStride + mbColumn * 16 + 16 + i + 1];
            }
        }
    }

    private void Predict4(int mode, int x, int y, int mbColumn, int mbRow)
    {
        Span<byte> above = stackalloc byte[8];
        Span<byte> left = stackalloc byte[4];
        var plane = _y;
        var stride = _yStride;
        var topRow = y * stride;

        for (var i = 0; i < 8; i++)
        {
            above[i] = (x & 15) == 12 && i >= 4
                ? _macroblockTopRight[i - 4]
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
                _prediction4.AsSpan().Fill(dc);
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
                        System.Runtime.CompilerServices.Unsafe.WriteUnaligned(
                            ref _prediction4[pair * 8], packed.GetLower());
                    }

                    break;
                }

                for (var row = 0; row < 4; row++)
                {
                    for (var i = 0; i < 4; i++)
                    {
                        _prediction4[row * 4 + i] = Clamp(left[row] + above[i] - topLeft);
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
                    _prediction4[i] = value;
                    _prediction4[4 + i] = value;
                    _prediction4[8 + i] = value;
                    _prediction4[12 + i] = value;
                }

                break;
            }
            case 3:
            {
                var bottom = Avg3(left[2], left[3], left[3]);
                for (var i = 0; i < 4; i++) _prediction4[12 + i] = bottom;
                for (var row = 2; row >= 0; row--)
                {
                    // L[-1] 取 P，故 row=0 用 (P, L0, L1)
                    var value = row == 0 ? Avg3(topLeft, left[0], left[1]) : Avg3P(left, row);
                    for (var i = 0; i < 4; i++) _prediction4[row * 4 + i] = value;
                }

                break;
            }
            case 4:
            {
                _prediction4[0] = Avg3P(above, 1);
                _prediction4[1] = _prediction4[4] = Avg3P(above, 2);
                _prediction4[2] = _prediction4[5] = _prediction4[8] = Avg3P(above, 3);
                _prediction4[3] = _prediction4[6] = _prediction4[9] = _prediction4[12] = Avg3P(above, 4);
                _prediction4[7] = _prediction4[10] = _prediction4[13] = Avg3P(above, 5);
                _prediction4[11] = _prediction4[14] = Avg3P(above, 6);
                _prediction4[15] = Avg3(above[6], above[7], above[7]);
                break;
            }
            case 5:
            {
                // B_RD：E[0..3]=L3..L0，E[4]=P，E[5..8]=A0..A3
                _prediction4[12] = Avg3(left[3], left[2], left[1]);
                _prediction4[13] = _prediction4[8] = Avg3(left[2], left[1], left[0]);
                _prediction4[14] = _prediction4[9] = _prediction4[4] = Avg3(left[1], left[0], topLeft);
                _prediction4[15] = _prediction4[10] = _prediction4[5] = _prediction4[0] = Avg3(left[0], topLeft, above[0]);
                _prediction4[11] = _prediction4[6] = _prediction4[1] = Avg3(topLeft, above[0], above[1]);
                _prediction4[7] = _prediction4[2] = Avg3(above[0], above[1], above[2]);
                _prediction4[3] = Avg3(above[1], above[2], above[3]);
                break;
            }
            case 6:
            {
                // B_VR：斜线斜率 ±2，混合 avg3 与 avg2
                _prediction4[12] = Avg3(left[2], left[1], left[0]);
                _prediction4[8] = Avg3(left[1], left[0], topLeft);
                _prediction4[13] = _prediction4[4] = Avg3(left[0], topLeft, above[0]);
                _prediction4[9] = _prediction4[0] = Avg2(topLeft, above[0]);
                _prediction4[14] = _prediction4[5] = Avg3(topLeft, above[0], above[1]);
                _prediction4[10] = _prediction4[1] = Avg2(above[0], above[1]);
                _prediction4[15] = _prediction4[6] = Avg3(above[0], above[1], above[2]);
                _prediction4[11] = _prediction4[2] = Avg2(above[1], above[2]);
                _prediction4[7] = Avg3(above[1], above[2], above[3]);
                _prediction4[3] = Avg2(above[2], above[3]);
                break;
            }
            case 7:
            {
                _prediction4[0] = Avg2(above[0], above[1]);
                _prediction4[4] = Avg3(above[0], above[1], above[2]);
                _prediction4[8] = _prediction4[1] = Avg2(above[1], above[2]);
                _prediction4[5] = _prediction4[12] = Avg3(above[1], above[2], above[3]);
                _prediction4[9] = _prediction4[2] = Avg2(above[2], above[3]);
                _prediction4[13] = _prediction4[6] = Avg3(above[2], above[3], above[4]);
                _prediction4[10] = _prediction4[3] = Avg2(above[3], above[4]);
                _prediction4[14] = _prediction4[7] = Avg3(above[3], above[4], above[5]);
                _prediction4[11] = Avg3(above[4], above[5], above[6]);
                _prediction4[15] = Avg3(above[5], above[6], above[7]);
                break;
            }
            case 8:
            {
                // B_HD：斜线斜率 ±1/2
                _prediction4[12] = Avg2(left[3], left[2]);
                _prediction4[13] = Avg3(left[3], left[2], left[1]);
                _prediction4[8] = _prediction4[14] = Avg2(left[2], left[1]);
                _prediction4[9] = _prediction4[15] = Avg3(left[2], left[1], left[0]);
                _prediction4[4] = _prediction4[10] = Avg2(left[1], left[0]);
                _prediction4[5] = _prediction4[11] = Avg3(left[1], left[0], topLeft);
                _prediction4[0] = _prediction4[6] = Avg2(left[0], topLeft);
                _prediction4[1] = _prediction4[7] = Avg3(left[0], topLeft, above[0]);
                _prediction4[2] = Avg3(topLeft, above[0], above[1]);
                _prediction4[3] = Avg3(above[0], above[1], above[2]);
                break;
            }
            default:
            {
                _prediction4[0] = Avg2(left[0], left[1]);
                _prediction4[1] = Avg3(left[0], left[1], left[2]);
                _prediction4[4] = _prediction4[2] = Avg2(left[1], left[2]);
                _prediction4[5] = _prediction4[3] = Avg3(left[1], left[2], left[3]);
                _prediction4[8] = _prediction4[6] = Avg2(left[2], left[3]);
                _prediction4[9] = _prediction4[7] = Avg3(left[2], left[3], left[3]);
                _prediction4[10] = _prediction4[11] = _prediction4[12] = _prediction4[13] = _prediction4[14] = _prediction4[15] = left[3];
                break;
            }
        }
    }
}
