// VP8L 逆预测：按 tile 分派，m1（左邻）与 m12（clamp 前缀和）与 m2（上邻）各有专用路径。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lDecoder
{
    /// <summary>逆预测。返回 false 表示模式表缺失或模式值越界（审计修复 2026-12-14：
    /// 旧实现越界按模式 0 静默产像素）。</summary>
    private static bool InversePredictor(Span<uint> pixels, int width, int height, Transform transform)
    {
        var sizeBits = transform.Bits;
        var blockWidth = (width + (1 << sizeBits) - 1) >> sizeBits;
        var modes = transform.Data;
        var modeCount = modes.Length;
        // m12 前缀和原为 Sse2/Ssse3 专有指令；改用通用 Vector128（x64 映射同一组指令，
        // ARM64 映射 Neon tbl/bsl），守卫保留 SSSE3 以维持 x64 无 SSSE3 机器的原标量行为。
        var useM12Prefix = M12PrefixEnabled && Vector128.IsHardwareAccelerated
            && (SimdCaps.Ssse3 || AdvSimd.IsSupported);
        var useM2Vector = M2VectorEnabled && SimdCaps.Vector128Accelerated;
        if (PhaseTrace) PredictModeHistogram[0] = modeCount;

        // 行基址、上邻行基址、mode 行偏移与「有无上邻行」提到内层循环外；
        // 边界（首行 / 首列 / 末列）一次性分派，避免每像素重复判断。
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * width;
            var topStart = rowStart - width;
            var modeRow = (y >> sizeBits) * blockWidth;
            var hasTop = y > 0;

            // 按 tile 分派：mode 每 16×16 像素读一次。m1（V_PRED，预测值 = 左邻）
            // 实测占 UiLow 100%、Gradient 97%，单独走一条只含「读左邻 + Add + 写」的循环，
            // 消除每像素的 4 次邻域读取与 14 路 switch（BL-22 证伪 tile 提级后锁定的瓶颈）。
            var tileX = 0;
            while (tileX < width)
            {
                var tileBlock = modeRow + (tileX >> sizeBits);
                // 审计修复（2026-12-14）：模式表覆盖不足或模式值越界一律数据非法。
                if (tileBlock >= modeCount) return false;
                var tileMode = (int)((modes[tileBlock] >> 8) & 0xFF);
                if (tileMode > 13) return false;
                if (PhaseTrace) PredictModeHistogram[1 + Math.Min(tileMode, 13)]++;
                var tileEnd = Math.Min(((tileX >> sizeBits) + 1) << sizeBits, width);

                if (tileMode == 1)
                {
                    var start = tileX;
                    if (start == 0)
                    {
                        // 首列：mode 退化为 2（有上邻取 top）或 0（原点取常量）
                        pixels[rowStart] = Vp8lPredict.Add(
                            pixels[rowStart],
                            hasTop ? pixels[topStart] : 0xFF000000u);
                        start = 1;
                    }

                    // m1 前缀和（WL-N2）实测四语料 B/A 0.991-1.008 不可判定（2026-11-30）：
                    // m1 逐像素是单条 load-add-store 依赖链、只读 1 次邻域，OoO 已把它跑到
                    // 吞吐上限；4 像素批的两级 shuffle 前缀和不比单链快（m12 的收益来自消
                    // 4 次邻域读取与 clamp 分支，m1 没有这些开销）。保留逐像素路径。
                    for (var i = start; i < tileEnd; i++)
                    {
                        var index = rowStart + i;
                        pixels[index] = Vp8lPredict.Add(pixels[index], pixels[index - 1]);
                    }

                    tileX = tileEnd;
                    continue;
                }

                if (tileMode == 12 && useM12Prefix && hasTop
                    && tileEnd - tileX >= 8)
                {
                    // m12（ClampAddSubtractFull，pred = clamp(left + top - topLeft)）前缀和路径。
                    // 递推 X[i] = clamp(X[i-1] + a[i]) + r[i]，其中 a[i] = top[i] - top[i-1]
                    // 只依赖上一行（行内可预计算），r[i] 为残差；clamp 不触发时严格退化为
                    // X[i] = X[i-1] + d[i]（d = a + r）的 byte 域前缀和，4 像素一批。
                    // 批内 4 步的 clamp 用 short 域精确检测（vX 右移 1 像素插 carry 后与 a
                    // 相加，逐通道比较 [0,255]）：检测通过则前缀和结果与逐像素递推逐字节一致，
                    // 不过则该批回退标量重算（结果同样逐字节一致）。PhotoLike 判定流实测
                    // clamp 触发率 3.027%，约 88.5% 的批走向量路径。
                    var start = tileX;
                    if (start == 0)
                    {
                        // 首列：m12 退化为 top（left 与 topLeft 为不透明黑时 clamp 饱和到 top）
                        pixels[rowStart] = Vp8lPredict.Add(pixels[rowStart], pixels[topStart]);
                        start = 1;
                    }

                    ref var pixRef = ref System.Runtime.CompilerServices.Unsafe.As<uint, byte>(
                        ref MemoryMarshal.GetReference(pixels));
                    var i = start;
                    for (; i + 4 <= tileEnd; i += 4)
                    {
                        // 批首 carry = 行内前一像素重建值（回退批后从内存取到真实值，链自然接续）
                        var carry = System.Runtime.CompilerServices.Unsafe.Add(
                            ref MemoryMarshal.GetReference(pixels), rowStart + i - 1);
                        var carryVec = Vector128.CreateScalarUnsafe(carry).AsByte();

                        // r = 残差（写入前的像素值），top = 上一行同列 4 像素
                        var rVec = Vector128.LoadUnsafe(
                            ref System.Runtime.CompilerServices.Unsafe.Add(ref pixRef, (nint)((rowStart + i) * 4)));
                        var topVec = Vector128.LoadUnsafe(
                            ref System.Runtime.CompilerServices.Unsafe.Add(ref pixRef, (nint)((topStart + i) * 4)));

                        // topShifted[i] = top[i-1]（lane0 为界外值，单独插入）
                        var topShifted = Vector128.Shuffle(topVec, M12Shift1Ctrl);
                        var topPrevVec = Vector128.CreateScalarUnsafe(System.Runtime.CompilerServices.Unsafe.Add(
                            ref MemoryMarshal.GetReference(pixels), topStart + i - 1)).AsByte();
                        // 2026-12-07 修正：原形态 Or(AndNot(Mask, prev), And(Mask, shifted)) 依赖
                        // CreateScalarUnsafe 未定义的高 lane，且混合方向与注释意图相反；在
                        // 1920×1080 无损流上会产出错误预测（与标量路径差 255、PSNR 7.79 dB）。
                        // ConditionalSelect 只用 prev 的低 4 字节与 shifted 的高 12 字节，
                        // 输入已定义，两路产物逐字节一致。
                        topShifted = Vector128.ConditionalSelect(M12Pixel0Mask, topPrevVec, topShifted);

                        // a = top - topShifted（byte 域模 256），d = a + r
                        var aVec = Vector128.Subtract(topVec, topShifted);
                        var dVec = Vector128.Add(aVec, rVec);

                        // byte 域前缀和：shift1（4 字节）+ shift2（8 字节）两级
                        var v1 = Vector128.Add(dVec, Vector128.Shuffle(dVec, M12Shift1Ctrl));
                        var v2 = Vector128.Add(v1, Vector128.Shuffle(v1, M12Shift2Ctrl));

                        // X = carry + 前缀和（byte 域模 256，即无 clamp 假设下的重建值）
                        var xVec = Vector128.Add(v2, Vector128.Shuffle(carryVec, M12BcastCtrl));

                        // clamp 检测：P[j] = X[j-1] + a[j]，X[-1] = carry。
                        // xExt = [carry, X0, X1, X2]（vX 右移 1 像素，lane0 插 carry）
                        var xShuffled = Vector128.Shuffle(xVec, M12ShiftRightCtrl);
                        var xExt = Vector128.ConditionalSelect(M12Pixel0Mask, carryVec, xShuffled);
                        var xLo = M12ZeroExtendWiden(xExt, lower: true);
                        var xHi = M12ZeroExtendWiden(xExt, lower: false);
                        // a 的真值域是 [-255,255]（top - topLeft 的 byte 域差），原形态对 aVec
                        // 符号扩展只还原 [-128,127]，|真值|>127 时检测近似（真实语料实测漏判 0 批，
                        // 但理论上不完备）。改为零扩展 top/topShifted 后 int16 相减，检测域与真值一致。
                        var aLo = Vector128.Subtract(M12ZeroExtendWiden(topVec, lower: true), M12ZeroExtendWiden(topShifted, lower: true));
                        var aHi = Vector128.Subtract(M12ZeroExtendWiden(topVec, lower: false), M12ZeroExtendWiden(topShifted, lower: false));
                        var dLo = Vector128.Add(xLo, aLo);
                        var dHi = Vector128.Add(xHi, aHi);
                        var bad = Vector128.BitwiseOr(
                            Vector128.BitwiseOr(Vector128.GreaterThan(dLo, M12Max255), Vector128.GreaterThan(M12Zero, dLo)),
                            Vector128.BitwiseOr(Vector128.GreaterThan(dHi, M12Max255), Vector128.GreaterThan(M12Zero, dHi)));
                        // 原形态 PackSignedSaturate + MoveMask；bad 每 lane 只有 0 / -1，
                        // 直接取 8 个 short 的符号位，零判据等价且少一步打包。
                        var badMask = Vector128.ExtractMostSignificantBits(bad);
                        if (PhaseTrace) M12Batches++;

                        if (badMask == 0)
                        {
                            // 批内 4 步均无 clamp：前缀和结果即真实递推结果
                            ref var dst = ref System.Runtime.CompilerServices.Unsafe.Add(ref pixRef, (nint)((rowStart + i) * 4));
                            System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref dst, xVec);
                        }
                        else
                        {
                            // 有 clamp：该批 4 像素退回逐像素递推（left 从内存取真实值）
                            for (var j = i; j < i + 4 && j < tileEnd; j++)
                            {
                                var index = rowStart + j;
                                pixels[index] = Vp8lPredict.Add(
                                    pixels[index],
                                    Vp8lPredict.Predict(12, pixels[index - 1], pixels[topStart + j], 0, pixels[topStart + j - 1]));
                            }

                        }
                    }

                    // 尾部不足 4 像素走逐像素
                    for (; i < tileEnd; i++)
                    {
                        var index = rowStart + i;
                        pixels[index] = Vp8lPredict.Add(
                            pixels[index],
                            Vp8lPredict.Predict(12, pixels[index - 1], pixels[topStart + i], 0, pixels[topStart + i - 1]));
                    }

                    tileX = tileEnd;
                    continue;
                }

                if (tileMode == 2)
                {
                    // m2（T_PRED，预测 = 上邻）：每像素独立，8 像素一批 paddb 即可，
                    // 无需行内递推。仓库流 Gradient 100% 是 m2（旧形态走通用 14 路分派）。
                    var start = tileX;
                    if (!hasTop)
                    {
                        // 首行退化为 left（原点取常量），与原语义一致。
                        if (start == 0)
                        {
                            pixels[rowStart] = Vp8lPredict.Add(pixels[rowStart], 0xFF000000u);
                            start = 1;
                        }

                        for (var i = start; i < tileEnd; i++)
                        {
                            var index = rowStart + i;
                            pixels[index] = Vp8lPredict.Add(pixels[index], pixels[index - 1]);
                        }
                    }
                    else if (useM2Vector && tileEnd - start >= 8)
                    {
                        // m2 只依赖上邻，每像素独立：x64 有 AVX2 走 8 像素一批 paddb；
                        // ARM64 与无 AVX2 的 x64 走 4 像素的 Vector128 批（本实现无 X86 专有指令）。
                        ref var byteRef = ref System.Runtime.CompilerServices.Unsafe.As<uint, byte>(
                            ref MemoryMarshal.GetReference(pixels));
                        var i = start;
                        if (SimdCaps.Avx2 && !PreferVector128)
                        {
                            for (; i + 8 <= tileEnd; i += 8)
                            {
                                ref var dstRef = ref System.Runtime.CompilerServices.Unsafe.Add(
                                    ref byteRef, (nint)((rowStart + i) * 4));
                                ref var topRef = ref System.Runtime.CompilerServices.Unsafe.Add(
                                    ref byteRef, (nint)((topStart + i) * 4));
                                var v = Vector256.LoadUnsafe(ref dstRef);
                                var t = Vector256.LoadUnsafe(ref topRef);
                                Vector256.StoreUnsafe(Vector256.Add(v, t), ref dstRef);
                            }
                        }
                        else
                        {
                            for (; i + 4 <= tileEnd; i += 4)
                            {
                                ref var dstRef = ref System.Runtime.CompilerServices.Unsafe.Add(
                                    ref byteRef, (nint)((rowStart + i) * 4));
                                ref var topRef = ref System.Runtime.CompilerServices.Unsafe.Add(
                                    ref byteRef, (nint)((topStart + i) * 4));
                                var v = Vector128.LoadUnsafe(ref dstRef);
                                var t = Vector128.LoadUnsafe(ref topRef);
                                Vector128.StoreUnsafe(Vector128.Add(v, t), ref dstRef);
                            }
                        }

                        for (; i < tileEnd; i++)
                        {
                            var index = rowStart + i;
                            pixels[index] = Vp8lPredict.Add(pixels[index], pixels[topStart + i]);
                        }
                    }
                    else
                    {
                        // m2 只依赖上邻，省掉通用路径的 4 次邻域读取与 14 路分派。
                        for (var i = start; i < tileEnd; i++)
                        {
                            var index = rowStart + i;
                            pixels[index] = Vp8lPredict.Add(pixels[index], pixels[topStart + i]);
                        }
                    }

                    tileX = tileEnd;
                    continue;
                }

                for (var x = tileX; x < tileEnd; x++)
                {
                    var index = rowStart + x;
                    var mode = tileMode;

                    uint left, top, topLeft, topRight;
                    if (!hasTop)
                    {
                        // 首行：上邻三个采样退化为不透明黑；模式退化为 left（原点为常量）。
                        left = x > 0 ? pixels[index - 1] : 0xFF000000u;
                        top = 0xFF000000u;
                        topLeft = 0xFF000000u;
                        topRight = 0xFF000000u;
                        mode = x == 0 ? 0 : 1;
                    }
                    else if (x == 0)
                    {
                        // 首列：模式退化为 top；左邻与左上退化为不透明黑。
                        left = 0xFF000000u;
                        top = pixels[topStart];
                        topLeft = 0xFF000000u;
                        topRight = width > 1 ? pixels[topStart + 1] : 0xFF000000u;
                        mode = 2;
                    }
                    else
                    {
                        left = pixels[index - 1];
                        top = pixels[topStart + x];
                        topLeft = pixels[topStart + x - 1];
                        topRight = x + 1 < width ? pixels[topStart + x + 1] : pixels[rowStart];
                        if (PhaseTrace && tileMode == 12)
                        {
                            M12Total++;
                            if (M12ClampTriggers(left, top, topLeft)) M12ClampHits++;
                        }
                    }

                    pixels[index] = Vp8lPredict.Add(pixels[index], Vp8lPredict.Predict(mode, left, top, topRight, topLeft));
                }
                tileX = tileEnd;
            }
        }

        return true;
    }

    private static int Channel(uint pixel, int shift) => (int)((pixel >> (shift * 8)) & 0xFF);

    /// <summary>插针态：m12 的 clamp 是否会在任一通道触发（left + top - topLeft 越出 [0,255]）。</summary>
    private static bool M12ClampTriggers(uint left, uint top, uint topLeft)
    {
        for (var shift = 0; shift < 4; shift++)
        {
            var v = Channel(left, shift) + Channel(top, shift) - Channel(topLeft, shift);
            if (v < 0 || v > 255) return true;
        }
        return false;
    }

    private static uint Combine(int alpha, int red, int green, int blue) =>
        (uint)(alpha << 24 | red << 16 | green << 8 | blue);

    private static uint AddPixels(uint a, uint b) =>
        Combine((Channel(a, 3) + Channel(b, 3)) & 0xFF,
                (Channel(a, 2) + Channel(b, 2)) & 0xFF,
                (Channel(a, 1) + Channel(b, 1)) & 0xFF,
                (Channel(a, 0) + Channel(b, 0)) & 0xFF);
}
