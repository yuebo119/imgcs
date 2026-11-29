// 色度上采样域往返 A/B（2026-11-30 /goal 轮「类型怎么用更好」候选 T-N3a）。
//
// 现状（JpegRowWriter 4:2:0 路径）：VerticalRowVector256 在 ushort 域算垂直三角滤波，
// 出口 Narrow 窄化 byte 行缓冲；Horizontal2Vector256 入口再 vpmovzxbw 宽化回 ushort
// （cur/left/right 三次）。每 16 个色度像素约 4 条多余域转换指令。
// B 版：垂直出口保持 ushort（StoreUnsafe 16 lane 免 Narrow），水平入口直接
// LoadUnsafe ushort（免 3 条 vpmovzxbw）。滤波算法与生产逐运算一致。
//
// 语料：4:2:0 色度量（960 列 × 540 行，垂直 2× 输出 + 水平 2× 全做一轮）。
// 同进程交替 24 轮取末 6 轮中位；两侧产物逐字节一致是前置条件。
//
// 用法：--kernel upsample-wide-ab [<行数>]，缺省 540
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class UpsampleWideAbProbe
{
    public static int Run(string? arg)
    {
        if (!Avx2.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX2");
            return 0;
        }

        var rows = arg is not null && int.TryParse(arg, out var n) ? n : 540;
        const int width = 960; // 色度列数（1920/2）
        var above = new byte[width];
        var current = new byte[width];
        var below = new byte[width];
        var random = new Random(0xBEEF);
        random.NextBytes(above);
        random.NextBytes(current);
        random.NextBytes(below);

        var verticalByte = new byte[width];
        var fullA = new byte[width * 2 + 16];
        var fullB = new byte[width * 2 + 16];

        RunA(rows, above, current, below, verticalByte, fullA);
        RunB(rows, above, current, below, fullB);
        var mismatch = 0;
        for (var i = 0; i < fullA.Length; i++)
        {
            if (fullA[i] != fullB[i]) mismatch++;
        }
        Console.WriteLine($"产物对拍：{mismatch} / {fullA.Length} 处不一致（须为 0）");
        if (mismatch != 0) return 1;

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                aTimes[r] = Time(() => RunA(rows, above, current, below, verticalByte, fullA));
                bTimes[r] = Time(() => RunB(rows, above, current, below, fullB));
            }
            else
            {
                bTimes[r] = Time(() => RunB(rows, above, current, below, fullB));
                aTimes[r] = Time(() => RunA(rows, above, current, below, verticalByte, fullA));
            }
        }

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（byte 域往返，生产形态）：{aMed:F3} ms（{rows} 行）");
        Console.WriteLine($"B（ushort 域直传）：{bMed:F3} ms");
        Console.WriteLine($"B/A = {bMed / aMed:F4}");
        return 0;
    }

    private static void RunA(int rows, byte[] above, byte[] current, byte[] below, byte[] vertical, byte[] full)
    {
        for (var row = 0; row < rows; row++)
        {
            var even = (row & 1) == 0;
            Upsample.VerticalRowVector256(above, current, below, even, vertical);
            Upsample.Horizontal2Vector256(vertical, full);
        }
    }

    private static void RunB(int rows, byte[] above, byte[] current, byte[] below, byte[] full)
    {
        var vertical = new ushort[above.Length];
        for (var row = 0; row < rows; row++)
        {
            var even = (row & 1) == 0;
            VerticalRowWide(above, current, below, even, vertical);
            Horizontal2Wide(vertical, full);
        }
    }

    /// <summary>垂直 2 倍一行（ushort 域出口）：(3·cur + nb + 2) >> 2，免 Narrow 窄化。</summary>
    private static void VerticalRowWide(ReadOnlySpan<byte> above, ReadOnlySpan<byte> current, ReadOnlySpan<byte> below, bool evenRow, ushort[] destination)
    {
        var neighbour = evenRow ? above : below;
        var length = current.Length;
        ref var curRef = ref MemoryMarshal.GetReference(current);
        ref var nbRef = ref MemoryMarshal.GetReference(neighbour);
        ref var dstRef = ref MemoryMarshal.GetArrayDataReference(destination);
        var three = Vector256.Create((ushort)3);
        var two = Vector256.Create((ushort)2);
        var i = 0;

        for (; i + 16 <= length; i += 16)
        {
            var cur = Load16Wide(ref curRef, i);
            var nb = Load16Wide(ref nbRef, i);
            var value = Vector256.ShiftRightLogical(
                Vector256.Add(Vector256.Add(Vector256.Multiply(cur, three), nb), two), 2);
            Vector256.StoreUnsafe(value, ref dstRef, (nuint)i);
        }

        for (; i < length; i++)
        {
            destination[i] = (ushort)((3 * current[i] + neighbour[i] + 2) >> 2);
        }
    }

    /// <summary>水平 2 倍（ushort 域入口）：cur/left/right 免 vpmovzxbw，出口 Narrow + 交错与生产一致。</summary>
    private static void Horizontal2Wide(ushort[] source, Span<byte> destination)
    {
        var width = source.Length;
        destination[0] = (byte)source[0];
        destination[1] = (byte)((3 * source[0] + source[1 >= width ? width - 1 : 1] + 2) >> 2);
        ref var srcRef = ref MemoryMarshal.GetArrayDataReference(source);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var three = Vector256.Create((ushort)3);
        var two = Vector256.Create((ushort)2);
        var i = 1;

        for (; i + 17 <= width; i += 16)
        {
            var current = Vector256.LoadUnsafe(ref srcRef, (nuint)i);
            var left = Vector256.LoadUnsafe(ref srcRef, (nuint)(i - 1));
            var right = Vector256.LoadUnsafe(ref srcRef, (nuint)(i + 1));
            var even = Vector256.ShiftRightLogical(
                Vector256.Add(Vector256.Add(Vector256.Multiply(current, three), left), two), 2);
            var odd = Vector256.ShiftRightLogical(
                Vector256.Add(Vector256.Add(Vector256.Multiply(current, three), right), two), 2);
            var packed = Vector256.Narrow(even, odd);
            var evenBytes = packed.GetLower();
            var oddBytes = packed.GetUpper();
            Vector128.StoreUnsafe(Sse2.UnpackLow(evenBytes, oddBytes), ref dstRef, (nuint)(i * 2));
            Vector128.StoreUnsafe(Sse2.UnpackHigh(evenBytes, oddBytes), ref dstRef, (nuint)(i * 2 + 16));
        }

        for (; i < width; i++)
        {
            var cur = source[i];
            var left = source[i == 0 ? 0 : i - 1];
            var right = source[i + 1 >= width ? width - 1 : i + 1];
            destination[2 * i] = (byte)((3 * cur + left + 2) >> 2);
            destination[2 * i + 1] = (byte)((3 * cur + right + 2) >> 2);
        }
    }

    /// <summary>16 个字节零扩展为 16 个 ushort lane（Avx2.ConvertToVector256Int16，与生产 Load16Wide 同指令）。</summary>
    private static Vector256<ushort> Load16Wide(ref byte source, int offset)
    {
        var raw = Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref source, offset));
        return Avx2.ConvertToVector256Int16(raw).AsUInt16();
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double[] Tail(double[] all)
    {
        var sorted = new double[6];
        Array.Copy(all, all.Length - 6, sorted, 0, 6);
        Array.Sort(sorted);
        return sorted;
    }

    private static double Median(double[] sorted) => (sorted[2] + sorted[3]) / 2;
}
