// SIMD 宽度实测（2026-11-25）。
//
// ADR-002 原文：「若未来实测证明 AVX-512 在目标硬件净收益 ≥10%，追加第四档并补 ADR」。
// 本机为 Zen 4（双泵 256 位 AVX-512），需实测 512 位是否真的更快。
//
// 口径（关键）：固定**总元素数**，不是固定循环次数。256 位每轮 8 元素、512 位每轮 16 元素，
// 若按循环次数相同去比，512 干的活是 2 倍，比值会反向。这里固定元素总数，比值即有效吞吐比。
//
// 三种负载对应项目真实形态：
//   A 四路独立乘加链（FDCT / IDCT 的 8 个输出累加器）
//   B 字节零扩展（色彩转换 / 采样装载）
//   C 内存流累加（写出 / 反滤波的读侧带宽）
//
// 用法：--kernel simd-width [元素数]
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Benchmarks;

internal static class SimdWidthProbe
{
    public static int Run(string? arg)
    {
        var elements = arg is not null && int.TryParse(arg, out var n) ? n : 1 << 20;
        Console.WriteLine($"Avx2={Avx2.IsSupported} Avx512F={Avx512F.IsSupported} Avx512BW={Avx512BW.IsSupported}  元素数 {elements:N0}");

        if (!Avx512F.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX-512，保持 ADR-002 两档（Vector128 / Vector256）");
            return 0;
        }

        var a256 = Measure("A 乘加链 256", () => MulChain256(elements));
        var a512 = Measure("A 乘加链 512", () => MulChain512(elements));
        var b256 = Measure("B 字节扩展 256", () => Widen256(elements));
        var b512 = Measure("B 字节扩展 512", () => Widen512(elements));
        var c256 = Measure("C 内存流 256", () => Stream256(elements));
        var c512 = Measure("C 内存流 512", () => Stream512(elements));

        Console.WriteLine();
        Console.WriteLine($"A 乘加链   512/256 吞吐 = {a256 / a512:F2}x");
        Console.WriteLine($"B 字节扩展 512/256 吞吐 = {b256 / b512:F2}x");
        Console.WriteLine($"C 内存流   512/256 吞吐 = {c256 / c512:F2}x");
        var best = Math.Max(Math.Max(a256 / a512, b256 / b512), c256 / c512);
        Console.WriteLine($"最好一项 {best:F2}x，ADR-002 门槛 1.10x → {(best >= 1.10 ? "达标，可追加第四档" : "不达标，维持两档")}");
        return 0;
    }

    // 四路独立累加器，避免单条依赖链主导
    private static long MulChain256(int elements)
    {
        var acc0 = Vector256.Create(1);
        var acc1 = Vector256.Create(2);
        var acc2 = Vector256.Create(3);
        var acc3 = Vector256.Create(4);
        var m = Vector256.Create(5);
        for (var i = 0; i < elements; i += 32)
        {
            acc0 = Vector256.Add(acc0, m);
            acc1 = Vector256.Add(acc1, m);
            acc2 = Vector256.Add(acc2, m);
            acc3 = Vector256.Add(acc3, m);
        }

        return acc0.GetElement(0) + acc1.GetElement(0) + acc2.GetElement(0) + acc3.GetElement(0);
    }

    private static long MulChain512(int elements)
    {
        var acc0 = Vector512.Create(1);
        var acc1 = Vector512.Create(2);
        var acc2 = Vector512.Create(3);
        var acc3 = Vector512.Create(4);
        var m = Vector512.Create(5);
        for (var i = 0; i < elements; i += 64)
        {
            acc0 = Vector512.Add(acc0, m);
            acc1 = Vector512.Add(acc1, m);
            acc2 = Vector512.Add(acc2, m);
            acc3 = Vector512.Add(acc3, m);
        }

        return acc0.GetElement(0) + acc1.GetElement(0) + acc2.GetElement(0) + acc3.GetElement(0);
    }

    private static long Widen256(int elements)
    {
        Span<byte> src = stackalloc byte[64];
        long sum = 0;
        for (var i = 0; i < elements; i += 8)
        {
            sum += Avx2.ConvertToVector256Int32(Vector128.Create<byte>(src)).GetElement(0);
        }

        return sum;
    }

    private static long Widen512(int elements)
    {
        Span<byte> src = stackalloc byte[64];
        long sum = 0;
        for (var i = 0; i < elements; i += 16)
        {
            sum += Avx512F.ConvertToVector512Int32(Vector128.Create<byte>(src)).GetElement(0);
        }

        return sum;
    }

    private static long Stream256(int elements)
    {
        var data = new int[elements];
        long sum = 0;
        for (var i = 0; i + 8 <= elements; i += 8)
        {
            sum += Vector256.LoadUnsafe(ref MemoryMarshal.GetReference<int>(data.AsSpan()), (nuint)i).GetElement(0);
        }

        return sum;
    }

    private static long Stream512(int elements)
    {
        var data = new int[elements];
        long sum = 0;
        for (var i = 0; i + 16 <= elements; i += 16)
        {
            sum += Vector512.LoadUnsafe(ref MemoryMarshal.GetReference<int>(data.AsSpan()), (nuint)i).GetElement(0);
        }

        return sum;
    }

    private static double Measure(string label, Func<long> body)
    {
        for (var i = 0; i < 2; i++) body();
        var best = double.MaxValue;
        for (var i = 0; i < 7; i++)
        {
            var watch = Stopwatch.StartNew();
            var sink = body();
            watch.Stop();
            if (watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
            if (sink == long.MinValue) Console.WriteLine("unreachable");
        }

        Console.WriteLine($"{label,-20} {best,8:F3} ms");
        return best;
    }
}
