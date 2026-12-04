// WebP 无损熵段循环外子段拆分归因（2026-11-28 第七十一轮）。
//
// 目的：BL-80 记录熵段 45% 在循环外（meta 熵图像子图解码 + 码表构建）但未做子段拆分。
// 本探针经生产开关 Vp8lDecoder.ProfileMetaSplit 把循环外拆成
// 颜色缓存分配 / 熵图像子图 / 码表组构建（含 Build）四段，并统计
// Build 调用次数、meta 组读取数、主循环实际使用组数（组使用率决定惰性构建是否有空间）。
// 与 webp-ll-entropy-split（主循环三段）互补：两者之和覆盖熵段全部构成。
//
// 用法：--kernel webp-ll-meta-split <WebP-lossless 流路径>
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class WebpLLMetaSplitProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel webp-ll-meta-split <WebP-lossless 流路径>");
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

        // 热态 24 轮（不开插桩），确认整链耗时与矩阵口径一致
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

        // 归因：开插桩跑一次，读循环外四段与计数
        ImgCs.Codecs.Webp.Vp8lDecoder.ResetMetaProfile();
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileMetaSplit = true;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs = default;
        if (!ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out _, DecodeOptions.Default))
        {
            Console.WriteLine("插桩解码失败");
            return 1;
        }
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileMetaSplit = false;

        var cacheMs = ImgCs.Codecs.Webp.Vp8lDecoder.MetaCacheMs;
        var subMs = ImgCs.Codecs.Webp.Vp8lDecoder.MetaSubMs;
        var groupMs = ImgCs.Codecs.Webp.Vp8lDecoder.MetaGroupMs;
        var buildMs = ImgCs.Codecs.Webp.Vp8lDecoder.MetaBuildMs;
        var buildCalls = ImgCs.Codecs.Webp.Vp8lDecoder.MetaBuildCalls;
        var groupsRead = ImgCs.Codecs.Webp.Vp8lDecoder.MetaGroupsRead;
        var groupsUsed = ImgCs.Codecs.Webp.Vp8lDecoder.CountUsedMetaGroups();
        var maxCode = ImgCs.Codecs.Webp.Vp8lDecoder.MetaMaxCode;
        var entropyMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs.EntropyMs;
        var outer = cacheMs + subMs + groupMs;

        // 第二跑：单独开 PhaseTrace 取逆变换分段（与循环外插桩互不污染）
        ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastColorTransformMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastSubtractGreenMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastOtherTransformMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.M12Total = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.M12ClampHits = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = true;
        if (!ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out _, DecodeOptions.Default))
        {
            Console.WriteLine("逆变换插桩解码失败");
            return 1;
        }
        ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = false;
        var inverseMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs.InverseMs;
        var predMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs;
        var colorMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastColorTransformMs;
        var greenMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastSubtractGreenMs;
        var otherMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastOtherTransformMs;
        var sc = ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts;
        var literalPixels = sc.Green - sc.CopyPixels - sc.CacheHits;

        Console.WriteLine(
            $"{Path.GetFileName(streamPath),-44} 热态 {best,7:F2} ms | 熵段 {entropyMs,7:F2} | 循环外 {outer,7:F2}（{outer * 100 / entropyMs,4:F1}% of 熵段）");
        Console.WriteLine(
            $"  缓存分配 {cacheMs,6:F2} | 熵图像子图 {subMs,6:F2} | 码表组 {groupMs,6:F2}（其中 Build {buildMs,6:F2} = {buildMs * 100 / Math.Max(groupMs, 0.001),4:F1}% of 组段，读码长 {groupMs - buildMs,6:F2}）");
        Console.WriteLine(
            $"  Build {buildCalls} 次（均 {buildMs * 1000 / Math.Max(buildCalls, 1),6:F1} us/次）| meta 组 读取 {groupsRead} / 使用 {groupsUsed}（maxCode {maxCode}）| 循环外占整链 {outer * 100 / best,4:F1}%");
        // ASCII 指标行：供 ab-verify 的 metric-regex 抓取（中文输出经 node 管道会乱码）。
        Console.WriteLine(
            $"KPI buildms={buildMs:F4} percall={buildMs * 1000 / Math.Max(buildCalls, 1):F4}us calls={buildCalls} entropy={entropyMs:F4}ms outer={outer:F4}ms best={best:F4}ms");
        Console.WriteLine(
            $"  逆变换 {inverseMs,7:F2}（占整链 {inverseMs * 100 / best,4:F1}%）：预测 {predMs,6:F2} / 色彩 {colorMs,6:F2} / 减绿 {greenMs,6:F2} / 索引 {otherMs,6:F2}");
        var m12Total = ImgCs.Codecs.Webp.Vp8lDecoder.M12Total;
        var m12Hits = ImgCs.Codecs.Webp.Vp8lDecoder.M12ClampHits;
        Console.WriteLine(
            $"  m12 逆预测 {m12Total} 像素，clamp 触发 {m12Hits}（{m12Hits * 100.0 / Math.Max(m12Total, 1):F3}%）| 前缀和批 {ImgCs.Codecs.Webp.Vp8lDecoder.M12Batches}");
        var loopTotal = sc.Green;
        Console.WriteLine(
            $"  主循环 green 符号 {loopTotal}：字面量像素 {literalPixels}（{literalPixels * 100.0 / Math.Max(loopTotal, 1):F1}%）/ 缓存命中 {sc.CacheHits}（{sc.CacheHits * 100.0 / Math.Max(loopTotal, 1):F1}%）/ LZ77 拷贝像素 {sc.CopyPixels}（{sc.CopyPixels * 100.0 / Math.Max(loopTotal, 1):F1}%）");

        // LZ77 拷贝长度直方图（前 CopyHistogramMaxLength 次拷贝）：量 8 像素批以下的占比
        var hist = ImgCs.Codecs.Webp.Vp8lDecoder.CopyLengthHistogram;
        var histTotal = hist.Sum();
        if (histTotal > 0)
        {
            var small = hist.Take(8).Sum();
            var mid = hist.Skip(8).Take(16).Sum();
            var large = hist[24];
            Console.WriteLine(
                $"  LZ77 拷贝长度（前 {histTotal} 次）：1-8 px {small * 100.0 / histTotal:F1}% / 9-64 px {mid * 100.0 / histTotal:F1}% / ≥65 px {large * 100.0 / histTotal:F1}%；桶 1-8：{string.Join(",", hist.Take(8))}，9-16：{string.Join(",", hist.Skip(8).Take(8))}");
            Array.Clear(hist);
        }

        return 0;
    }
}
