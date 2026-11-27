// 渐进式 JPEG 精修扫描判零子操作对照（2026-11-27）。
//
// 背景：段归因显示精修扫描占渐进式 49–71%（PhotoLike 11.87 ms）。其主循环每系数一次
// block[natural] 散读判零（int 4 字节 + 分支），候选形态是首扫时维护每块 ulong 非零位图，
// 精修用位测试判零。本探针同进程对照两个判零子操作（位流消费用本地位缓冲模拟，保持依赖链）。
// 结论门槛：位图版对散读版 <1.3× 则判零不是成本主体，候选关闭。
//
// 用法：--kernel jpeg-prog-refine [<块数>]，缺省 4096
using System.Diagnostics;
using ImgCs.Codecs.Jpeg;

namespace ImgCs.Benchmarks;

internal static class JpegProgRefineProbe
{
    public static int Run(string? arg)
    {
        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;
        var random = new Random(0xBEEF);
        // 块内 30% 非零（模拟精修扫描时典型块状态；自然序存储与生产一致）
        var coefficients = new int[blocks * 64];
        for (var b = 0; b < blocks; b++)
        {
            for (var i = 0; i < 64; i++)
            {
                coefficients[b * 64 + i] = random.Next(10) < 3 ? random.Next(-8192, 8192) : 0;
            }
        }

        // 每块非零位图（首扫置位，精修只读；位图构建成本不计入计时循环）
        var bitmaps = new ulong[blocks];
        for (var b = 0; b < blocks; b++)
        {
            ulong map = 0;
            for (var i = 0; i < 64; i++)
            {
                if (coefficients[b * 64 + i] != 0) map |= 1UL << i;
            }
            bitmaps[b] = map;
        }

        long sink;

        // 形态 A（生产）：zigzag 序遍历 + block[natural] 散读判零
        void ScalarJudge()
        {
            long acc = 0;
            for (var b = 0; b < blocks; b++)
            {
                var block = coefficients.AsSpan(b * 64, 64);
                for (var k = 1; k < 64; k++)
                {
                    var natural = ZigZag.ToNatural[k];
                    if (block[natural] != 0) acc++;
                }
            }
            sink = acc;
        }

        // 形态 B（候选）：位图位测试判零（位索引为 natural 序）
        void BitmapJudge()
        {
            long acc = 0;
            for (var b = 0; b < blocks; b++)
            {
                var map = bitmaps[b];
                for (var k = 1; k < 64; k++)
                {
                    var natural = ZigZag.ToNatural[k];
                    if ((map >> natural & 1) != 0) acc++;
                }
            }
            sink = acc;
        }

        try
        {
            // 语义一致校验（两形态判非零次数相同）
            ScalarJudge();
            var a = sink;
            BitmapJudge();
            var b2 = sink;
            if (a != b2)
            {
                Console.WriteLine($"语义不一致：散读 {a} 位图 {b2}");
                return 1;
            }

            for (var i = 0; i < 3; i++)
            {
                ScalarJudge();
                BitmapJudge();
            }

            const int Rounds = 24;
            var scalarTimes = new double[Rounds];
            var bitmapTimes = new double[Rounds];
            for (var r = 0; r < Rounds; r++)
            {
                if ((r & 1) == 0)
                {
                    scalarTimes[r] = Time(ScalarJudge);
                    bitmapTimes[r] = Time(BitmapJudge);
                }
                else
                {
                    bitmapTimes[r] = Time(BitmapJudge);
                    scalarTimes[r] = Time(ScalarJudge);
                }
            }

            var ms = Median(scalarTimes, Rounds - 6);
            var mb = Median(bitmapTimes, Rounds - 6);
            Console.WriteLine(
                $"jpeg.prog.refine {blocks} 块 | 散读判零 {ms:F3} ms | 位图判零 {mb:F3} ms | "
                + $"位图/散读 {mb / ms:F3}x | 非零数一致 {a}");
        }
        finally
        {
            sink = 0;
        }

        return 0;
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double Median(double[] xs, int from)
    {
        var tail = xs[from..];
        Array.Sort(tail);
        return tail.Length % 2 == 1 ? tail[tail.Length / 2] : (tail[tail.Length / 2 - 1] + tail[tail.Length / 2]) / 2;
    }
}
