using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Core;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

/// <summary>
/// Alpha 扫描的 SIMD 批宽对照：标量 / Vector128（16 字节一批）/ Vector256（32 字节一批）。
/// 目的：验证「每 16 字节一批是否最优」。纯比较类操作不受 128 位 shuffle 通道粒度限制，
/// 理论上 Vector256 每批处理 8 个 alpha 字节，迭代数减半；是否成立由实测回答。
/// 同进程交替三档，另做正确性对拍（三者返回值必须一致）。
/// </summary>
internal static class AlphaScanProbe
{
    private static readonly Vector128<byte> AlphaMask =
        Vector128.Create<byte>([0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255]);

    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        var stride = width * 4;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);

        // 正确性对拍：三种形态必须给出同一结论
        var s = Scalar(rgba, stride, width, height);
        var a = V128(rgba, stride, width, height);
        var b = V256(rgba, stride, width, height);
        if (!(s == a && a == b))
        {
            Console.Error.WriteLine($"正确性不一致：标量={s} v128={a} v256={b}");
            return 1;
        }

        var scalarMs = CaseRunner.MeasureKernel(
            new ActionKernelCase("alpha.scan.scalar", () => Scalar(rgba, stride, width, height)),
            warmup: 5, iterations: 20);
        var v128Ms = CaseRunner.MeasureKernel(
            new ActionKernelCase("alpha.scan.v128", () => V128(rgba, stride, width, height)),
            warmup: 5, iterations: 20);
        var v256Ms = CaseRunner.MeasureKernel(
            new ActionKernelCase("alpha.scan.v256", () => V256(rgba, stride, width, height)),
            warmup: 5, iterations: 20);

        Console.WriteLine($"alpha.scan 标量 {scalarMs:F3} ms | v128 {v128Ms:F3} ms | v256 {v256Ms:F3} ms");
        Console.WriteLine($"v128 / 标量 = {scalarMs / v128Ms:F3}x，v256 / 标量 = {scalarMs / v256Ms:F3}x，v256 / v128 = {v128Ms / v256Ms:F3}x（>1 表示更快）");
        Console.WriteLine($"判定语料 PhotoLike 1920×1080 不透明，三者结论一致：{s}");
        return 0;
    }

    private static bool Scalar(ReadOnlySpan<byte> rgba, int stride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (row[x * 4 + 3] != 255) return false;
            }
        }

        return true;
    }

    private static bool V128(ReadOnlySpan<byte> rgba, int stride, int width, int height)
    {
        var rowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, rowBytes);
            ref var start = ref MemoryMarshal.GetReference(row);
            var x = 0;
            for (; x + 16 <= rowBytes; x += 16)
            {
                var v = Vector128.LoadUnsafe(ref start, (nuint)x);
                if (!Vector128.EqualsAll(v & AlphaMask, AlphaMask)) return false;
            }

            for (; x < rowBytes; x += 4)
            {
                if (row[x + 3] != 255) return false;
            }
        }

        return true;
    }

    private static bool V256(ReadOnlySpan<byte> rgba, int stride, int width, int height)
    {
        var rowBytes = width * 4;
        var mask = Vector256.Create(AlphaMask, AlphaMask);
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, rowBytes);
            ref var start = ref MemoryMarshal.GetReference(row);
            var x = 0;
            for (; x + 32 <= rowBytes; x += 32)
            {
                var v = Vector256.LoadUnsafe(ref start, (nuint)x);
                if (!Vector256.EqualsAll(v & mask, mask)) return false;
            }

            for (; x + 16 <= rowBytes; x += 16)
            {
                var v = Vector128.LoadUnsafe(ref start, (nuint)x);
                if (!Vector128.EqualsAll(v & AlphaMask, AlphaMask)) return false;
            }

            for (; x < rowBytes; x += 4)
            {
                if (row[x + 3] != 255) return false;
            }
        }

        return true;
    }
}
