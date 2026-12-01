// JPEG progressive 段拆分归因（2026-11-29）。
//
// 目的：JPEG-progressive dec 是五个 >1 键之一（1.056–1.473），段构成未经本轮取证。
// 本探针经生产开关 JpegProgressiveDecoder.ProfileScan 拆出首扫 / 精修 / 重建三段，
// 并统计精修段「继承 eobRun 尾部」路径的块数与修正位数（评估修正位批量读候选）。
//
// 用法：--kernel jpeg-prog-split <JPEG-progressive 流路径>
using System.Diagnostics;
using ImgCs.Codecs.Jpeg;

namespace ImgCs.Benchmarks;

internal static class JpegProgSplitProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel jpeg-prog-split <JPEG-progressive 流路径>");
            return 1;
        }

        var bytes = File.ReadAllBytes(streamPath);
        var info = default(ImgCs.ImageInfo);
        if (!ImgCs.ImageCodec.TryReadInfo(bytes, out info, out var infoError, DecodeOptions.Default))
        {
            Console.WriteLine($"读取信息失败：{infoError}");
            return 1;
        }

        var destination = new byte[info.Width * info.Height * 4];
        var stride = info.Width * 4;

        // 热态 24 轮（不开插桩）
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

        // 插桩跑一次，读三段累计与尾部统计
        JpegProgressiveDecoder.ProfileScan = true;
        if (!ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out _, DecodeOptions.Default))
        {
            Console.WriteLine("插桩解码失败");
            return 1;
        }
        JpegProgressiveDecoder.ProfileScan = false;

        var first = JpegProgressiveDecoder.FirstScanMs;
        var refine = JpegProgressiveDecoder.RefineScanMs;
        var reconstruct = JpegProgressiveDecoder.ReconstructMs;
        var tailBlocks = JpegProgressiveDecoder.RefineTailBlocks;
        var tailCorrections = JpegProgressiveDecoder.RefineTailCorrections;
        var sum = first + refine + reconstruct;

        Console.WriteLine(
            $"{Path.GetFileName(streamPath),-46} 热态 {best,7:F2} ms | 插桩和 {sum,7:F2} = "
            + $"首扫 {first,6:F2}（{first * 100 / sum,4:F1}%）| 精修 {refine,6:F2}（{refine * 100 / sum,4:F1}%）| 重建 {reconstruct,6:F2}（{reconstruct * 100 / sum,4:F1}%）");
        Console.WriteLine(
            $"              精修段继承 eobRun 尾部：{tailBlocks} 块、修正位 {tailCorrections} 个"
            + $"（平均 {(tailBlocks == 0 ? 0 : (double)tailCorrections / tailBlocks):F1} 个/块）");

        return 0;
    }
}
