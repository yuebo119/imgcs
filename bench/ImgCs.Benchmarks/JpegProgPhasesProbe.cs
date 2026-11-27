// 渐进式 JPEG 解码段归因（2026-11-27）。
//
// 目的：渐进式 10 遍扫描的耗时分布未知（JpegBaselineDecoder.LastPhaseMs 只接 baseline 路径）。
// 本探针读 JpegProgressiveDecoder 的三段诊断字段（首扫 / 精修 / 重建），给出真实构成。
//
// 用法：--kernel jpeg-prog-phases <JPEG 流路径>
using System.Diagnostics;
using ImgCs.Codecs.Jpeg;

namespace ImgCs.Benchmarks;

internal static class JpegProgPhasesProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel jpeg-prog-phases <JPEG 流路径>");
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

        // 热态：24 轮取末 6 轮最小值
        var best = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out var decodeError);
            watch.Stop();
            if (decodeError != ImgCs.DecodeError.None) return 1;
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
        }

        // 归因单独跑一次（段计时引入开销，不能混进热态）
        JpegProgressiveDecoder.ProfileScan = true;
        JpegProgressiveDecoder.FirstScanMs = 0;
        JpegProgressiveDecoder.RefineScanMs = 0;
        JpegProgressiveDecoder.ReconstructMs = 0;
        ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out _);
        var first = JpegProgressiveDecoder.FirstScanMs;
        var refine = JpegProgressiveDecoder.RefineScanMs;
        var reconstruct = JpegProgressiveDecoder.ReconstructMs;
        JpegProgressiveDecoder.ProfileScan = false;
        var sum = first + refine + reconstruct;

        Console.WriteLine(
            $"{Path.GetFileName(streamPath)} | 热态 {best,7:F2} ms | 首扫 {first,6:F2} | 精修 {refine,6:F2} | "
            + $"重建 {reconstruct,6:F2}（{reconstruct * 100 / Math.Max(0.01, sum),4:F1}%）| 三段和 {sum,7:F2}");

        return 0;
    }
}
