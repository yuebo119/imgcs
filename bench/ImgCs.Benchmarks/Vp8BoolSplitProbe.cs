// WebP 有损布尔熵子段拆分归因（2026-11-28）。
//
// 目的：系数段（布尔熵解码）占 WebP-lossy dec 89%（webp-lossy-dec 段归因），
// BL-50/52 只在段级证伪「码字+幅度位合并读取」与「位读取器内联」；段内是否藏
// 可批量子操作未经拆分验证。本探针经生产开关 Vp8Decoder.ProfileBoolSplit 把
// 每个 token 拆成码字 / 幅度位 / 符号位 / 其余四段累计，与 JPEG 熵段（BL-76）、
// GIF LZW 段（BL-75）的子段拆分同形态。
//
// 用法：--kernel vp8-bool-split <WebP-lossy 流路径>
using System.Diagnostics;
using ImgCs.Codecs.Webp.Vp8;

namespace ImgCs.Benchmarks;

internal static class Vp8BoolSplitProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel vp8-bool-split <WebP-lossy 流路径>");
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

        // 归因：开插桩跑一次，读四段累计（PhaseTrace 同时开：子块 token 数直方图与 context 分布由它门控）
        Vp8Decoder.ProfileBoolSplit = true;
        Vp8Decoder.PhaseTrace = true;
        Vp8Decoder.LastBoolSplit = default;
        Vp8Decoder.LastPhaseMs = default;
        Array.Clear(Vp8Decoder.ProbHistogram);
        Vp8Decoder.ProbLastValue = -1;
        Vp8Decoder.ProbSameRun = 0;
        Vp8Decoder.Prob128RunBits = 0;
        if (!ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out _, DecodeOptions.Default))
        {
            Console.WriteLine("插桩解码失败");
            return 1;
        }
        Vp8Decoder.ProfileBoolSplit = false;
        Vp8Decoder.PhaseTrace = false;
        var s = Vp8Decoder.LastBoolSplit;
        var sum = s.TokenMs + s.ExtraMs + s.SignMs + s.RestMs;
        var coeff = Vp8Decoder.LastPhaseMs.CoeffMs;

        // probability 分布取证：prob=128 占比与连续段（供 prob=128 批量候选）
        var hist = Vp8Decoder.ProbHistogram;
        long probTotal = 0, prob128 = 0, probLow = 0, probHigh = 0;
        for (var p = 0; p < 256; p++)
        {
            probTotal += hist[p];
            if (p == 128) prob128 += hist[p];
            else if (p < 128) probLow += hist[p];
            else probHigh += hist[p];
        }

        Console.WriteLine(
            $"{Path.GetFileName(streamPath),-44} 热态 {best,7:F2} ms | 系数段 {coeff,7:F2} | "
            + $"码字 {s.TokenMs,7:F2}（{s.TokenMs * 100 / sum,4:F1}%）| 幅度位 {s.ExtraMs,6:F2}（{s.ExtraMs * 100 / sum,4:F1}%）| "
            + $"符号位 {s.SignMs,6:F2}（{s.SignMs * 100 / sum,4:F1}%）| 其余 {s.RestMs,7:F2}（{s.RestMs * 100 / sum,4:F1}%）| 四段和 {sum,7:F2}");
        Console.WriteLine(
            $"               ReadBit 共 {probTotal} 次：prob=128 占 {prob128 * 100.0 / Math.Max(1, probTotal):F1}%、"
            + $"<128 占 {probLow * 100.0 / Math.Max(1, probTotal):F1}%、>128 占 {probHigh * 100.0 / Math.Max(1, probTotal):F1}%；"
            + $"连续 prob=128 段（≥2 位）合计 {Vp8Decoder.Prob128RunBits} 位（{Vp8Decoder.Prob128RunBits * 100.0 / Math.Max(1, probTotal):F1}%）");

        // 子块 token 数分布与 context 分布（算法层候选取证：全零块占比 / 块入口固定成本占比）
        var blocks = Vp8Decoder.BlocksTotal;
        if (blocks > 0)
        {
            var btc = Vp8Decoder.BlockTokenCountHistogram;
            var eob = btc[0];
            var small = btc[1] + btc[2] + btc[3];
            var mid = btc[4] + btc[5] + btc[6] + btc[7];
            var large = blocks - eob - small - mid;
            var ctx = Vp8Decoder.ContextHistogram;
            var th = Vp8Decoder.TokenHistogram;
            long tokenTotal = 0;
            foreach (var t in th) tokenTotal += t;
            Console.WriteLine(
                $"               子块 {blocks}：仅 EOB（全零块）{eob * 100.0 / blocks:F1}% / 2-4 token {small * 100.0 / blocks:F1}% / 5-8 {mid * 100.0 / blocks:F1}% / ≥9 {large * 100.0 / blocks:F1}%；"
                + $"首 token context 分布 c0 {ctx[0] * 100.0 / blocks:F1}% / c1 {ctx[1] * 100.0 / blocks:F1}% / c2 {ctx[2] * 100.0 / blocks:F1}%");
            Console.WriteLine(
                $"               token 类别 0..10/EOB（{tokenTotal}）：" + string.Join("/", th.Select(t => (t * 100.0 / tokenTotal).ToString("F1") + "%")));
        }

        return 0;
    }
}
