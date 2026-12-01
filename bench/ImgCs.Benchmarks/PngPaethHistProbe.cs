// Paeth 选择器分布取证（2026-11-28 第七十五轮）。
//
// 目的：PNG 反滤波 9 条形态证伪（BL-2/3/5/6/24/25/27/30/39/43）全部改「算术形式」或
// 「并行展开」，没有一条按「选择器实际分布」开专用路径（该族在本项目有先例：
// WebP m2 专用 34×、LZ77 distance=1 广播 12×、GIF 少色路径 3.4×）。
// 本探针经生产开关 Unfilter.PaethHistEnabled 统计判定流上 Paeth 预测器选 a/b/c
// 的实际分布；若某选择器占比极高，专用路径（无分支常值预测）成为候选。
//
// 用法：--kernel png-paeth-hist [流目录或流路径]
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class PngPaethHistProbe
{
    public static int Run(string? streamPath)
    {
        var files = new List<string>();
        if (streamPath is not null && File.Exists(streamPath))
        {
            files.Add(streamPath);
        }
        else
        {
            var dir = streamPath ?? Path.Combine("bench", "corpus", "streams", "PNG");
            if (Directory.Exists(dir))
            {
                files.AddRange(Directory.GetFiles(dir, "PNG-noninterlaced-*-1920x1080.bin").OrderBy(x => x));
            }
        }

        if (files.Count == 0)
        {
            Console.WriteLine("未找到 PNG 流");
            return 1;
        }

        foreach (var file in files)
        {
            var stream = File.ReadAllBytes(file);
            var info = default(ImgCs.ImageInfo);
            if (!ImgCs.ImageCodec.TryReadInfo(stream, out info, out var infoError, DecodeOptions.Default))
            {
                Console.WriteLine($"{Path.GetFileName(file)} 读取信息失败：{infoError}");
                continue;
            }

            var destination = new byte[info.Width * info.Height * 4];
            var stride = info.Width * 4;

            // 热态 6 轮（不开统计）
            var best = double.MaxValue;
            for (var i = 0; i < 6; i++)
            {
                var watch = Stopwatch.StartNew();
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _, DecodeOptions.Default);
                watch.Stop();
                if (watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
            }

            Array.Clear(ImgCs.Codecs.Png.Kernels.Unfilter.PaethSelectorHist);
            ImgCs.Codecs.Png.Kernels.Unfilter.PaethHistEnabled = true;
            ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _, DecodeOptions.Default);
            ImgCs.Codecs.Png.Kernels.Unfilter.PaethHistEnabled = false;

            var h = ImgCs.Codecs.Png.Kernels.Unfilter.PaethSelectorHist;
            var total = h[0] + h[1] + h[2] + h[3];
            if (total == 0)
            {
                Console.WriteLine($"{Path.GetFileName(file),-44} 热态 {best,7:F2} ms | 无 Paeth 像素（该流滤波非全类型 4）");
                continue;
            }

            var pct = new Func<long, string>(v => (v * 100.0 / total).ToString("F2") + "%");
            Console.WriteLine(
                $"{Path.GetFileName(file),-44} 热态 {best,7:F2} ms | Paeth 像素 {total} | "
                + $"选a {pct(h[0])} 选b {pct(h[1])} 选c {pct(h[2])} 其他 {pct(h[3])}");
        }

        return 0;
    }
}
