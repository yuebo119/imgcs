// VP8 反量化与帧内预测：Y2/Y 的 16×16 四模式、色度 8×8 四模式。4×4 十模式在 Vp8Prediction 共享内核。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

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

    private void Predict4(int mode, int x, int y)
        => Vp8Prediction.Predict4(_y, _yStride, x, y, mode, _macroblockTopRight, _prediction4);
}
