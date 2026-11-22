// JPEG 解码段归因（2026-11-22）。
//
// 目的：验证「熵解码类型迁入 Jpeg 程序集」是否真的让生产解码路径变快。
// 沙盒对照（--kernel jpeg-fasttable）在 bench 程序集内实测同构熵解码 10.27 ns/符号（PhotoLike），
// 而 bench 调用 Jpeg 程序集的生产表是 16.94 ns/符号。迁移后生产路径（Jpeg 内部）应接近前者。
// 本探针直接读生产的 JpegBaselineDecoder.LastPhaseMs，给出真实熵段成本与端到端。
//
// 用法：--kernel jpeg-dec-phases <JPEG 流路径>
using System.Diagnostics;
using ImgCs.Codecs.Jpeg;

namespace ImgCs.Benchmarks;

internal static class JpegDecodePhasesProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel jpeg-dec-phases <JPEG 流路径>");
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
        ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out _);
        var phases = JpegBaselineDecoder.LastPhaseMs;
        var sum = phases.ParseMs + phases.EntropyMs + phases.TransformMs + phases.WriteMs;

        Console.WriteLine(
            $"{Path.GetFileName(streamPath)} | 热态 {best,7:F2} ms | 解析 {phases.ParseMs,5:F2} | "
            + $"熵 {phases.EntropyMs,7:F2}（{phases.EntropyMs * 100 / Math.Max(0.01, sum),4:F1}%）| "
            + $"变换 {phases.TransformMs,6:F2} | 写出 {phases.WriteMs,5:F2} | 四段和 {sum,7:F2}");

        return 0;
    }
}