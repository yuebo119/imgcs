// 亮度采样零扩展两态对比（2026-11-25）。
//
// 原形态：WidenToUInt32 用两次 WidenLower（byte→ushort→uint），2 条指令。
// 新形态：Avx2.ConvertToVector256Int32（vpmovzxbd），1 条。
// 每块 16 次调用（8 行 × 2 半批 × 3 通道），所以每块省 16 条指令。
//
// 判据：两态采样结果逐值一致，且段级 ≥1.3×（项目准入门槛）。
// 用法：--kernel luma-widen [块数]
using System.Diagnostics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class LumaWidenProbe
{
    public static int Run(string? arg)
    {
        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;
        const int stride = 1920 * 4;
        var rgba = new byte[stride * 8 * blocks / 8];
        var random = new Random(0xBEEF);
        random.NextBytes(rgba);

        var slow = new int[64];
        var fast = new int[64];
        var mismatches = 0;
        for (var b = 0; b < Math.Min(blocks, 64); b++)
        {
            var offset = (b % 8) * 8 * 4;
            LumaSample.UseAvx2Widen = false;
            LumaSample.SampleBlockVector128(rgba.AsSpan(offset), stride, slow);
            LumaSample.UseAvx2Widen = true;
            LumaSample.SampleBlockVector128(rgba.AsSpan(offset), stride, fast);
            for (var i = 0; i < 64; i++) if (slow[i] != fast[i]) mismatches++;
        }

        Console.WriteLine($"采样值差异 {mismatches}（要求 0）");

        // 每块在 8 行上采样 8×8；为公平，比较同一批块的采样总耗时
        var slowSamples = new List<double>();
        var fastSamples = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            foreach (var useFast in new[] { false, true })
            {
                LumaSample.UseAvx2Widen = useFast;
                var watch = Stopwatch.StartNew();
                for (var b = 0; b < blocks; b++)
                {
                    LumaSample.SampleBlockVector128(rgba.AsSpan((b % 8) * 8 * 4), stride, useFast ? fast : slow);
                }

                watch.Stop();
                if (round < 18) continue;
                (useFast ? fastSamples : slowSamples).Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        LumaSample.UseAvx2Widen = true;
        var a = slowSamples.Min();
        var c = fastSamples.Min();
        Console.WriteLine($"两次 WidenLower {a:F3} ms | vpmovzxbd {c:F3} ms | 加速 {a / c:F2}x（{blocks} 块）");

        // 第三态：256 位装 8 lane（只填 4 lane） vs 128 位 4 lane 满宽
        var wide = new int[64];
        var narrow = new int[64];
        var laneMismatches = 0;
        for (var b = 0; b < Math.Min(blocks, 64); b++)
        {
            var offset = (b % 8) * 8 * 4;
            LumaSample.SampleBlockVector128(rgba.AsSpan(offset), stride, wide);
            LumaSample.SampleBlockVector128Narrow(rgba.AsSpan(offset), stride, narrow);
            for (var i = 0; i < 64; i++) if (wide[i] != narrow[i]) laneMismatches++;
        }

        var wideSamples = new List<double>();
        var narrowSamples = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            foreach (var useNarrow in new[] { false, true })
            {
                var watch = Stopwatch.StartNew();
                for (var b = 0; b < blocks; b++)
                {
                    if (useNarrow) LumaSample.SampleBlockVector128Narrow(rgba.AsSpan((b % 8) * 8 * 4), stride, narrow);
                    else LumaSample.SampleBlockVector128(rgba.AsSpan((b % 8) * 8 * 4), stride, wide);
                }

                watch.Stop();
                if (round < 18) continue;
                (useNarrow ? narrowSamples : wideSamples).Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        var wideMs = wideSamples.Min();
        var narrowMs = narrowSamples.Min();
        Console.WriteLine($"256 位 8 lane {wideMs:F3} ms | 128 位 4 lane {narrowMs:F3} ms | 窄/宽 {narrowMs / wideMs:F3}（<1 表示 128 更慢）| 逐值差异 {laneMismatches}");
        return mismatches == 0 && laneMismatches == 0 && a / c >= 1.3 ? 0 : 1;
    }
}
