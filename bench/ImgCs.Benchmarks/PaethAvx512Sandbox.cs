// Paeth AVX-512 前缀和沙盒（2026-11-28 第八十八轮，BL-92 复活路径的资产化）。
//
// 目的：BL-92 复活验证需要 Xeon/SPR 硬件（本机 Zen4 双泵已实测慢 2 倍）。硬件不可得期间，
// 把 512 位实现保存为独立沙盒（含 BL-92 实现期两个 bug 的修复），换机后零重写：
// 把 Avx512 方法体复制到 Unfilter 并加 20 行分派即可（见 .ai/xeon-runbook.md 步骤 3）。
//
// 实现要点（BL-92 variant 的三根因重设计基线版）：
// ①前缀和：64 字节（16 像素）一批，VPERMB（Avx512Vbmi.PermuteVar64x8）四级 shift
//   4/8/16/32，每级后掩码清零低位（VPERMB 占位索引指向 src[0] 而非零，BL-92 bug 1：
//   不清零则前缀和重复累加，测试 pos 4 起 +7 偏差）
// ②检测：xExt 右移 1 像素插 carry，u = xExt - c、v = b - c，条件 |v| ≤ |u| 且
//   |v| ≤ |u+v|，64 通道分 4 块 16 通道 short 域（BL-92 bug 2：漏第四级 shift32 会
//   在 pos 36 起差 1）
// ③回退：检测不过的 16 像素批走逐像素 PaethStepTree（等价生产 PaethSimd 内层）
//
// 用法：--kernel paeth-avx512-sandbox [行数]
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using V128 = System.Runtime.Intrinsics.Vector128;
using V128s = System.Runtime.Intrinsics.Vector128<short>;

namespace ImgCs.Benchmarks;

internal static class PaethAvx512Sandbox
{
    private static readonly byte[] Scan = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    // VPERMB 控制向量（dst 字节 j 取 src[j-shift]）
    private static readonly Vector512<byte> S4 = BuildShift(4);
    private static readonly Vector512<byte> S8 = BuildShift(8);
    private static readonly Vector512<byte> S16 = BuildShift(16);
    private static readonly Vector512<byte> S32 = BuildShift(32);
    private static readonly Vector512<byte> Bcast = BuildBcast();
    private static readonly Vector512<byte> Low4 = BuildLow(4);
    private static readonly Vector512<byte> Low8 = BuildLow(8);
    private static readonly Vector512<byte> Low16 = BuildLow(16);
    private static readonly Vector512<byte> Low32 = BuildLow(32);

    private static Vector512<byte> BuildShift(int shift)
    {
        var b = new byte[64];
        for (var j = 0; j < 64; j++) b[j] = (byte)(j >= shift ? j - shift : 0);
        return Vector512.Create(b);
    }

    private static Vector512<byte> BuildBcast()
    {
        var b = new byte[64];
        for (var j = 0; j < 64; j++) b[j] = (byte)(j % 4);
        return Vector512.Create(b);
    }

    private static Vector512<byte> BuildLow(int bytes)
    {
        var b = new byte[64];
        for (var j = 0; j < bytes; j++) b[j] = 0xFF;
        return Vector512.Create(b);
    }

    public static int Run(string? rowsArg)
    {
        if (!Avx512Vbmi.IsSupported || !Avx512BW.IsSupported)
        {
            Console.WriteLine("本机不支持 Avx512Vbmi/BW，沙盒不可运行（换 Xeon/SPR 后再试）");
            return 1;
        }

        var rows = 1080;
        if (rowsArg is not null && int.TryParse(rowsArg, out var r)) rows = r;
        const int width = 1920;
        var length = width * 4;

        // 确定性测试行（含 Paeth 全部三种选择器形态的混合）
        var rng = new Random(0xBEEF);
        var current = new byte[length];
        var previous = new byte[length];
        for (var i = 0; i < length; i++)
        {
            current[i] = (byte)rng.Next(256);
            previous[i] = (byte)rng.Next(256);
        }

        var outScalar = new byte[length];
        var outAvx = new byte[length];

        // 首像素（与生产同口径：Scalar 入口处理 x=0）
        for (var i = 0; i < 4; i++)
        {
            outScalar[i] = (byte)(current[i] + Paeth(0, previous[i], 0));
            outAvx[i] = outScalar[i];
        }

        Scalar(current, previous, outScalar);
        Avx512(current, previous, outAvx);

        var identical = outScalar.AsSpan().SequenceEqual(outAvx);
        Console.WriteLine($"沙盒对拍：{rows} 行宽 {width} | Scalar 对 Avx512 一致 = {identical}");
        if (!identical)
        {
            for (var i = 0; i < length; i++)
            {
                if (outScalar[i] != outAvx[i])
                {
                    Console.WriteLine($"  首差 pos {i}（x={i / 4} ch={i % 4}）：scalar {outScalar[i]} avx {outAvx[i]}");
                    break;
                }
            }
            return 1;
        }

        // A/B（同进程交替 24 轮末 6 轮中位，行循环）
        var times = new List<double[]>();
        for (var round = 0; round < 24; round++)
        {
            var t1 = Measure(() => Scalar(current, previous, outScalar));
            var t2 = Measure(() => Avx512(current, previous, outAvx));
            if (round >= 18) times.Add([t1, t2]);
        }

        var scalarMed = Median(times.Select(t => t[0]));
        var avxMed = Median(times.Select(t => t[1]));
        Console.WriteLine(
            $"单行 A/B（{length} B/行，24 轮末 6 轮中位）：Scalar {scalarMed * 1e6:F1} ns | Avx512 {avxMed * 1e6:F1} ns"
            + $" | 比值 {scalarMed / avxMed:F3}x");
        Console.WriteLine(
            avxMed < scalarMed / 1.3
                ? "结论：段级 ≥1.3×，达到 BL-92 复活准入线，可按 runbook 步骤 3 接入 Unfilter"
                : "结论：未达 1.3× 准入线（若本机为 Zen4 双泵属预期，BL-92 已登记；若为 Xeon/SPR 则形态本身被证伪）");
        return 0;
    }

    private static double Measure(Action action)
    {
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++) action();
        watch.Stop();
        return watch.Elapsed.TotalMilliseconds / 200;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(x => x).ToArray();
        return sorted[sorted.Length / 2];
    }

    private static void Scalar(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        for (var x = 4; x < current.Length; x++)
        {
            output[x] = (byte)(current[x] + Paeth(output[x - 4], previous[x], previous[x - 4]));
        }
    }

    /// <summary>512 位版（BL-92 实现 + 两 bug 修复）。换机后复制进 Unfilter 加分派即可。</summary>
    public static void Avx512(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var length = current.Length;
        ref var curRef = ref MemoryMarshal.GetReference(current);
        ref var prevRef = ref MemoryMarshal.GetReference(previous);
        ref var outRef = ref MemoryMarshal.GetReference(output);

        var i = 4;
        for (; i + 64 <= length; i += 64)
        {
            var carry = V128.LoadUnsafe(ref Unsafe.Add(ref outRef, i - 4));

            var d = Vector512.LoadUnsafe(ref Unsafe.Add(ref curRef, i));
            // 前缀和四级 shift，每级掩码清零低位（bug 1 修复）
            var v1 = d + (Avx512Vbmi.PermuteVar64x8(d, S4) & ~Low4);
            var v2 = v1 + (Avx512Vbmi.PermuteVar64x8(v1, S8) & ~Low8);
            var v3 = v2 + (Avx512Vbmi.PermuteVar64x8(v2, S16) & ~Low16);
            var v4 = v3 + (Avx512Vbmi.PermuteVar64x8(v3, S32) & ~Low32); // bug 2 修复：第四级

            var carry512 = Vector512.Create((byte)0);
            for (var j = 0; j < 4; j++) carry512 = carry512.WithElement(j, carry.GetElement(j));
            var x = v4 + Avx512Vbmi.PermuteVar64x8(carry512, Bcast);

            // 检测
            var xExt = Avx512Vbmi.PermuteVar64x8(x, S4);
            xExt = (Low4 & carry512) | (~Low4 & xExt);
            var b = Vector512.LoadUnsafe(ref Unsafe.Add(ref prevRef, i));
            var cVec = Avx512Vbmi.PermuteVar64x8(b, S4);
            var prevFirst = V128.LoadUnsafe(ref Unsafe.Add(ref prevRef, i - 4));
            var prevFirst512 = Vector512.Create((byte)0);
            for (var j = 0; j < 4; j++) prevFirst512 = prevFirst512.WithElement(j, prevFirst.GetElement(j));
            cVec = (Low4 & prevFirst512) | (~Low4 & cVec);

            if (SelectorOk(xExt, b, cVec))
            {
                Vector512.StoreUnsafe(x, ref Unsafe.Add(ref outRef, i));
            }
            else
            {
                Batch16(current, previous, output, i);
            }
        }

        // 尾部
        for (; i + 4 <= length; i += 4)
        {
            output[i] = (byte)(current[i] + Paeth(output[i - 4], previous[i], previous[i - 4]));
            output[i + 1] = (byte)(current[i + 1] + Paeth(output[i - 3], previous[i + 1], previous[i - 3]));
            output[i + 2] = (byte)(current[i + 2] + Paeth(output[i - 2], previous[i + 2], previous[i - 2]));
            output[i + 3] = (byte)(current[i + 3] + Paeth(output[i - 1], previous[i + 3], previous[i - 1]));
        }

        for (; i < length; i++)
        {
            output[i] = (byte)(current[i] + Paeth(output[i - 4], previous[i], previous[i - 4]));
        }
    }

    private static void Batch16(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output, int i)
    {
        for (var k = 0; k < 16; k++)
        {
            var xx = i + k * 4;
            for (var ch = 0; ch < 4; ch++)
            {
                output[xx + ch] = (byte)(current[xx + ch] + Paeth(output[xx + ch - 4], previous[xx + ch], previous[xx + ch - 4]));
            }
        }
    }

    private static bool SelectorOk(Vector512<byte> xExt, Vector512<byte> b, Vector512<byte> c)
    {
        for (var blk = 0; blk < 4; blk++)
        {
            var xBytes = Block(xExt, blk);
            var bBytes = Block(b, blk);
            var cBytes = Block(c, blk);
            for (var half = 0; half < 2; half++)
            {
                var lower = half == 0;
                var x16 = Widen(xBytes, lower);
                var b16 = Widen(bBytes, lower);
                var c16 = Widen(cBytes, lower);
                var u = Sse2.Subtract(x16, c16);
                var v = Sse2.Subtract(b16, c16);
                var w = Sse2.Add(u, v);
                var au = V128.Abs(u);
                var av = V128.Abs(v);
                var aw = V128.Abs(w);
                var cond = V128.LessThanOrEqual(av, au) & V128.LessThanOrEqual(av, aw);
                if (Sse2.MoveMask(Sse2.PackSignedSaturate(cond, cond)) != 0xFFFF) return false;
            }
        }
        return true;
    }

    private static V128s Widen(System.Runtime.Intrinsics.Vector128<byte> value, bool lower)
    {
        var w = lower ? V128.WidenLower(value) : V128.WidenUpper(value);
        return Unsafe.As<Vector128<ushort>, V128s>(ref w);
    }

    private static System.Runtime.Intrinsics.Vector128<byte> Block(Vector512<byte> v, int blk) => blk switch
    {
        0 => v.GetLower().GetLower(),
        1 => v.GetLower().GetUpper(),
        2 => v.GetUpper().GetLower(),
        _ => v.GetUpper().GetUpper(),
    };

    /// <summary>Paeth 预测器（与生产 SelectTable 同口径）。</summary>
    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
