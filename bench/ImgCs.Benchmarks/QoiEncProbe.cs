// QOI 编码内核探针（2026-11-27）：直写目标缓冲 对 池租借+整产物拷贝。
//
// 问题：TryEncode 原先把产物写进 BufferPool 租借的临时缓冲，最后整段 CopyTo(destination)，
// 1920×1080 PhotoLike 产物约 932 KB，这次拷贝是纯冗余搬运。改为调用方缓冲 ≥ 上界时直写目标后，
// 需要同进程交替证明收益与「产物逐字节不变」。
//
// 两态都在同一构建内：A 态把 destination 传成「恰好等于上界」（命中直写），
// B 态传成「上界少 1 字节」逼走池租借+拷贝分支，其余参数完全一致。
// 这与生产路径的差别只是 destination 长度，不改变任何编码逻辑。
//
// 用法：--kernel qoi-enc-ab <RGBA 裸像素文件> <宽> <高>
//   缺省用 TestCorpus PhotoLike 1920×1080。
using System.Diagnostics;
using ImgCs;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class QoiEncProbe
{
    public static int Run(string? args)
    {
        var parts = (args ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var profileName = parts.Length > 0 ? parts[0] : "PhotoLike";
        var width = parts.Length > 2 ? int.Parse(parts[1]) : 1920;
        var height = parts.Length > 2 ? int.Parse(parts[2]) : 1080;
        var profile = Enum.Parse<TestCorpusProfile>(profileName, ignoreCase: true);

        var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Qoi, null);

        // A 态：destination 长度 == 上界 → 直写；B 态：产物 + 1 B（仍 < 上界）→ 池租借 + 整产物拷贝
        var direct = new byte[bound];
        if (!ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Qoi, null, direct, out var productSize, out var probeErr))
        {
            throw new InvalidOperationException($"直写编码失败：{probeErr}");
        }

        if (productSize + 1 >= bound)
        {
            // 产物顶到上界（WhiteNoise 这类每像素一个 RGBA 操作码的语料），无法构造「放得下但小于上界」的缓冲，
            // 该语料的两态对照不成立。
            Console.WriteLine($"qoi.enc.ab {profileName} {width}x{height} | 产物 {productSize} B 已达上界 {bound} B，两态不可对照");
            return 0;
        }

        var copy = new byte[productSize + 1];
        var productA = direct.AsSpan(0, productSize).ToArray();
        byte[]? productB = null;

        double MeasureDirect()
        {
            var sw = Stopwatch.StartNew();
            if (!ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Qoi, null, direct, out _, out var err))
            {
                throw new InvalidOperationException($"直写编码失败：{err}");
            }

            sw.Stop();
            return sw.Elapsed.TotalMilliseconds;
        }

        double MeasureCopy()
        {
            var sw = Stopwatch.StartNew();
            if (!ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Qoi, null, copy, out var written, out var err))
            {
                throw new InvalidOperationException($"拷贝态编码失败：{err}（缓冲 {copy.Length} B）");
            }

            sw.Stop();
            productB ??= copy.AsSpan(0, written).ToArray();
            return sw.Elapsed.TotalMilliseconds;
        }

        // 预热
        for (var i = 0; i < 3; i++)
        {
            MeasureDirect();
            MeasureCopy();
        }

        const int Rounds = 24;
        var a = new double[Rounds];
        var b = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            // 交替顺序抵消机器漂移
            if ((r & 1) == 0)
            {
                a[r] = MeasureDirect();
                b[r] = MeasureCopy();
            }
            else
            {
                b[r] = MeasureCopy();
                a[r] = MeasureDirect();
            }
        }

        static double Median(double[] xs, int from)
        {
            var tail = xs[from..];
            Array.Sort(tail);
            return tail.Length % 2 == 1 ? tail[tail.Length / 2] : (tail[tail.Length / 2 - 1] + tail[tail.Length / 2]) / 2;
        }

        var ma = Median(a, Rounds - 6);
        var mb = Median(b, Rounds - 6);
        var identical = productB is not null && productA.AsSpan().SequenceEqual(productB);

        Console.WriteLine(
            $"qoi.enc.ab {profileName} {width}x{height} | 直写 {ma,6:F3} ms | 池租借+拷贝 {mb,6:F3} ms | "
            + $"speedup {mb / ma:F3}x | 产物 {productA.Length} B | 逐字节一致={identical}");

        return identical ? 0 : 1;
    }
}
