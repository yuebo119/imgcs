// PNG 逆滤波（ISO/IEC 15948 滤波类型 0 至 4）。三档 SIMD 输出逐字节一致。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using V256 = System.Runtime.Intrinsics.Vector256;

namespace ImgCs.Codecs.Png.Kernels;

internal static class Unfilter
{
    /// <summary>标量路径。前一行是本 pass 的上一行（首行为全 0）。按滤波类型分派一次，行内不再逐字节分支。</summary>
    public static void Scalar(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var rowLength = current.Length;
        switch (filter)
        {
            case 0:
                current.CopyTo(output);
                return;

            case 1:
            {
                for (var i = 0; i < bytesPerPixel && i < rowLength; i++) output[i] = current[i];
                for (var x = bytesPerPixel; x < rowLength; x++) output[x] = (byte)(current[x] + output[x - bytesPerPixel]);
                return;
            }

            case 2:
            {
                for (var x = 0; x < rowLength; x++) output[x] = (byte)(current[x] + previous[x]);
                return;
            }

            case 3:
            {
                for (var i = 0; i < bytesPerPixel && i < rowLength; i++) output[i] = (byte)(current[i] + (previous[i] >> 1));
                for (var x = bytesPerPixel; x < rowLength; x++)
                {
                    output[x] = (byte)(current[x] + ((output[x - bytesPerPixel] + previous[x]) >> 1));
                }

                return;
            }

            case 4:
            {
                for (var i = 0; i < bytesPerPixel && i < rowLength; i++) output[i] = (byte)(current[i] + Paeth(0, previous[i], 0));
                if (bytesPerPixel == 4)
                {
                    // 选择器查表 + 掩码混合。WhiteNoise 类语料的选择器在 0/1/2 间随机，
                    // 三态分支的误预测约 15 周期/像素；掩码版把选择压成 6 条 ALU 指令。
                    // 生产形态（1080 行真实流）同进程交替 A/B：总耗时 59.24 → 29.90 ms（1.98×）。
                    for (var x = bytesPerPixel; x < rowLength; x++)
                    {
                        var a = output[x - bytesPerPixel];
                        var b = previous[x];
                        var c = previous[x - bytesPerPixel];
                        var selector = PaethSelector[(a - c + 255) * 511 + (b - c + 255)];
                        var maskB = -(selector & 1);
                        var maskC = -((selector >> 1) & 1);
                        var maskA = ~(maskB | maskC);
                        output[x] = (byte)(current[x] + ((a & maskA) | (b & maskB) | (c & maskC)));
                    }

                    return;
                }

                for (var x = bytesPerPixel; x < rowLength; x++)
                {
                    output[x] = (byte)(current[x] + Paeth(output[x - bytesPerPixel], previous[x], previous[x - bytesPerPixel]));
                }

                return;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(filter), filter, "非法的滤波类型");
        }
    }

    /// <summary>
    /// Paeth 查表候选：预测选择只取决于 (a-c, b-c) 两差值，
    /// 预计算 511×511 的选择表（0=a、1=b、2=c），运行时一次查表 + 选择。
    /// </summary>
    private static readonly byte[] PaethSelector = BuildPaethSelector();

    private static byte[] BuildPaethSelector()
    {
        var table = new byte[511 * 511];
        for (var da = -255; da <= 255; da++)
        {
            for (var db = -255; db <= 255; db++)
            {
                var pa = Math.Abs(db);
                var pb = Math.Abs(da);
                var pc = Math.Abs(da + db);
                table[(da + 255) * 511 + (db + 255)] = (byte)(pa <= pb && pa <= pc ? 0 : pb <= pc ? 1 : 2);
            }
        }

        return table;
    }

    /// <summary>
    /// 三态分支查表版（沙盒对照用，生产走 Scalar 的掩码路径）：`--kernel png-paeth-ab` 的 A 侧。
    /// </summary>
    public static void PaethTableBranch(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var length = current.Length;
        for (var i = 0; i < 4 && i < length; i++) output[i] = (byte)(current[i] + previous[i]);

        for (var x = 4; x < length; x++)
        {
            var a = output[x - 4];
            var b = previous[x];
            var c = previous[x - 4];
            var selector = PaethSelector[(a - c + 255) * 511 + (b - c + 255)];
            output[x] = (byte)(current[x] + (selector == 0 ? a : selector == 1 ? b : c));
        }
    }

    /// <summary>Vector256 档：类型 2 走向量化（沙盒 2.31× 中位），其余类型退回标量。</summary>
    public static void Vector256(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output) =>
        UpVectorized(filter, bytesPerPixel, current, previous, output);

    public static void Vector128(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output) =>
        Scalar(filter, bytesPerPixel, current, previous, output);

    /// <summary>候选：类型 2（Up）逐字节无依赖，可整段向量化。其余类型退回标量。</summary>
    public static void UpVectorized(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        if (filter != 2 || current.Length != previous.Length)
        {
            Scalar(filter, bytesPerPixel, current, previous, output);
            return;
        }

        var length = current.Length;
        var i = 0;
        if (V256.IsHardwareAccelerated)
        {
            ref var currentRef = ref MemoryMarshal.GetReference(current);
            ref var previousRef = ref MemoryMarshal.GetReference(previous);
            ref var outputRef = ref MemoryMarshal.GetReference(output);
            for (; i + 32 <= length; i += 32)
            {
                var a = V256.LoadUnsafe(ref currentRef, (nuint)i);
                var b = V256.LoadUnsafe(ref previousRef, (nuint)i);
                V256.StoreUnsafe(V256.Add(a, b), ref outputRef, (nuint)i);
            }
        }

        for (; i < length; i++) output[i] = (byte)(current[i] + previous[i]);
    }

    private static byte Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }
}
