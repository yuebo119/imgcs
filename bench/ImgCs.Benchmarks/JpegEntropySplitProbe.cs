// JPEG 基线熵段子拆分归因（2026-11-28）。
//
// 目的：熵段在 baseline 解码占 67–90%（jpeg-dec-phases 实测），且 BL-50 判定瓶颈是
// 「peek→查表→consume 链与三处分支」。但上轮 progressive 的经验是：不拆开就不知道
// 段内是否藏可批量化子操作（重建段 5.0 ms 里的标量 Dequantize 即由此定位）。
// 本探针经生产开关 JpegBaselineDecoder.ProfileEntropy 把每符号拆成五段累计，
// 归因跑一次（插桩有开销，不混进热态），输出各段 ms 与占比。
//
// 用法：--kernel jpeg-entropy-split <JPEG 流路径>
using System.Diagnostics;
using ImgCs.Codecs.Jpeg;

namespace ImgCs.Benchmarks;

internal static class JpegEntropySplitProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel jpeg-entropy-split <JPEG 流路径>");
            return 1;
        }

        var bytes = File.ReadAllBytes(streamPath);
        if (!JpegParser.TryParse(bytes, out var file, out var error))
        {
            Console.WriteLine($"解析失败：{error}");
            return 1;
        }

        var frame = file.Frame;
        var destination = new byte[frame.Width * frame.Height * 4];
        var stride = frame.Width * 4;

        // 热态 24 轮（不开插桩），确认整链耗时与 phases 口径一致
        var best = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            if (!ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out var decodeError, DecodeOptions.Default))
            {
                Console.WriteLine($"解码失败：{decodeError}");
                return 1;
            }
            watch.Stop();
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
        }

        // 归因：开插桩跑一次，读五段累计
        JpegBaselineDecoder.ProfileEntropy = true;
        JpegBaselineDecoder.LastEntropySplit = default;
        if (!ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out _, DecodeOptions.Default))
        {
            Console.WriteLine("插桩解码失败");
            return 1;
        }
        JpegBaselineDecoder.ProfileEntropy = false;
        var s = JpegBaselineDecoder.LastEntropySplit;
        var sum = s.ClearMs + s.DcMs + s.TableMs + s.ReaderMs + s.RestMs;
        var entropy = JpegBaselineDecoder.LastPhaseMs.EntropyMs;

        Console.WriteLine(
            $"{Path.GetFileName(streamPath),-44} 热态 {best,7:F2} ms | 熵段 {entropy,7:F2} | "
            + $"清零 {s.ClearMs,6:F2} | DC {s.DcMs,6:F2} | 查表链 {s.TableMs,7:F2}（{s.TableMs * 100 / sum,4:F1}%）| "
            + $"幅度位 {s.ReaderMs,6:F2}（{s.ReaderMs * 100 / sum,4:F1}%）| 其余 {s.RestMs,6:F2}（{s.RestMs * 100 / sum,4:F1}%）| 五段和 {sum,7:F2}");

        return 0;
    }
}
