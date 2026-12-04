// WebP 无损减绿逆变换向量化同进程 A/B（T-F18，2026-12-04 优化方案第二批）。
//
// A：SubtractGreenSimdEnabled=true（8 像素 Vector256 批）。B：false（纯标量）。
// 产物逐字节一致是前置条件；同进程 ABBA 24 轮取末 6 轮中位。
//
// 用法：--kernel webp-ll-subgreen-ab <WebP-lossless 流路径>
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class WebpLLSubtractGreenAbProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel webp-ll-subgreen-ab <WebP-lossless 流路径>");
            return 1;
        }

        var bytes = File.ReadAllBytes(streamPath);
        if (!ImgCs.ImageCodec.TryReadInfo(bytes, out var info, out var infoError, DecodeOptions.Default))
        {
            Console.WriteLine($"读取信息失败：{infoError}");
            return 1;
        }

        var stride = info.Width * 4;
        var outA = new byte[info.Width * info.Height * 4];
        var outB = new byte[info.Width * info.Height * 4];

        bool Decode(byte[] destination) =>
            ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out _, DecodeOptions.Default);

        ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = true;
        if (!Decode(outA)) { Console.WriteLine("A 解码失败"); return 1; }
        ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = false;
        if (!Decode(outB)) { Console.WriteLine("B 解码失败"); return 1; }
        ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = true;

        var mismatch = 0;
        for (var i = 0; i < outA.Length; i++)
        {
            if (outA[i] != outB[i]) mismatch++;
        }

        Console.WriteLine($"产物对拍：{mismatch} / {outA.Length} 处不一致（须为 0）");
        if (mismatch != 0) return 1;

        for (var i = 0; i < 3; i++)
        {
            ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = true;
            Decode(outA);
            ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = false;
            Decode(outB);
        }

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = true;
                aTimes[r] = Time();
                ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = false;
                bTimes[r] = Time();
            }
            else
            {
                ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = false;
                bTimes[r] = Time();
                ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = true;
                aTimes[r] = Time();
            }
        }

        ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = true;

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"{Path.GetFileName(streamPath)}");
        Console.WriteLine($"A（SIMD 减绿）：{aMed:F3} ms");
        Console.WriteLine($"B（标量减绿）：{bMed:F3} ms");
        Console.WriteLine($"A/B = {aMed / bMed:F4}（<1 表示 A 更快）");
        return 0;

        double Time()
        {
            var sw = Stopwatch.StartNew();
            Decode(outA);
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds;
        }
    }

    private static double Median(double[] values)
    {
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        return sorted[sorted.Length / 2];
    }

    private static double[] Tail(double[] all)
    {
        var sorted = new double[6];
        Array.Copy(all, all.Length - 6, sorted, 0, 6);
        return sorted;
    }
}
