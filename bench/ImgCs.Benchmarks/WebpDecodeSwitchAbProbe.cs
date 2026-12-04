// WebP 无损解码开关同进程 A/B 通用探针（2026-12-05 极致形态重做轮）。
//
// 用同一个解码调用序列交替两种开关态，产物逐字节一致是前置条件；
// ABBA 24 轮取末 6 轮中位。开关名映射见 Switch 方法。
//
// 用法：--kernel webp-dec-ab <WebP-lossless 流路径> [开关名]
// 开关：subgreen（F18 减绿向量化）/ sgfuse（BL-143 减绿+换序融合）/ 缺省 subgreen
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class WebpDecodeSwitchAbProbe
{
    public static int Run(string? streamPath, string? switchName)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel webp-dec-ab <WebP-lossless 流路径>（开关经 IMGCS_WEBP_SWITCH：subgreen|sgfuse）");
            return 1;
        }

        var sw = (switchName ?? "subgreen").ToLowerInvariant();
        Action<bool> set = sw switch
        {
            "subgreen" => on => ImgCs.Codecs.Webp.Vp8lDecoder.SubtractGreenSimdEnabled = on,
            _ => null!,
        };
        if (set is null)
        {
            Console.WriteLine($"未知开关：{sw}");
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

        set(true);
        if (!Decode(outA)) { Console.WriteLine("A 解码失败"); set(true); return 1; }
        set(false);
        if (!Decode(outB)) { Console.WriteLine("B 解码失败"); set(true); return 1; }
        set(true);

        var mismatch = 0;
        for (var i = 0; i < outA.Length; i++)
        {
            if (outA[i] != outB[i]) mismatch++;
        }

        Console.WriteLine($"{Path.GetFileName(streamPath)} 开关={sw} 产物对拍：{mismatch} / {outA.Length} 处不一致（须为 0）");
        if (mismatch != 0) return 1;

        for (var i = 0; i < 3; i++)
        {
            set(true);
            Decode(outA);
            set(false);
            Decode(outB);
        }

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                set(true);
                aTimes[r] = Time();
                set(false);
                bTimes[r] = Time();
            }
            else
            {
                set(false);
                bTimes[r] = Time();
                set(true);
                aTimes[r] = Time();
            }
        }

        set(true);

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（开关开）：{aMed:F3} ms");
        Console.WriteLine($"B（开关关）：{bMed:F3} ms");
        Console.WriteLine($"A/B = {aMed / bMed:F4}（<1 表示开更快）");
        return 0;

        double Time()
        {
            var watch = Stopwatch.StartNew();
            Decode(outA);
            watch.Stop();
            return watch.Elapsed.TotalMilliseconds;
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
        var copied = new double[6];
        Array.Copy(all, all.Length - 6, copied, 0, 6);
        return copied;
    }
}
