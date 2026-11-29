// WebP 无损解码语料形态普查（BL-119 复活取证，临时资产）：
// 对五形态仓库流 + GB82/GB82-SC 35 张真实图（参照编码器现编码成无损流），
// 统计普通像素占比（OtherComponents/3）与拷贝覆盖像素，输出降序表。
// 目的：BL-119 三符号批量的收益上限 = 普通像素路径占比 × reader 逻辑占比，
// 需找「普通像素占比高」的流验证甜区是否存在。判定口径 = 参照侧（项目B）编码的流。
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Formats.Webp;

namespace ImgCs.Benchmarks;

public static class WebpLLCensusProbe
{
    public static int Run(string streamRoot)
    {
        var rows = new List<(string Name, int Total, int PlainPx, long CopyPx, long Symbols, long CopyOps, long FastHit, long FastMiss, double Hot)>();

        void Census(string name, byte[] stream)
        {
            if (!ImgCs.ImageCodec.TryReadInfo(stream, out var info, out _))
            {
                Console.WriteLine($"{name}: 信息读取失败");
                return;
            }
            ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = true;
            ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts = default;
            ImgCs.Codecs.Webp.Vp8lDecoder.CopyShape = default;
            ImgCs.Codecs.Webp.Vp8lDecoder.HuffmanHitCount = 0;
            ImgCs.Codecs.Webp.Vp8lDecoder.HuffmanMissCount = 0;
            var destination = new byte[info.Width * info.Height * 4];
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, info.Width * 4, out _, out _))
            {
                Console.WriteLine($"{name}: 解码失败");
                ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = false;
                return;
            }
            var symbols = ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts;
            var copy = ImgCs.Codecs.Webp.Vp8lDecoder.CopyShape;
            ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = false;
            var total = info.Width * info.Height;
            var plain = (int)(symbols.OtherComponents / 3); // 每普通像素 3 个 R/B/A 符号
            // 隔离模式（CENSUS_STREAM_DIR）下目标是第一条流，直接 MeasureKernel 的 3 次 warmup 不足以让
            // JIT 升 tier1（调用计数约 30 次才升级，tier0 下测得值高约 3×，曾造成 A/B 假回归 3.43×）。
            // 先裸预热 40 次再测，预热次数是两侧完全一致的确定行为。
            for (var i = 0; i < 40; i++)
            {
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, info.Width * 4, out _, out _);
            }
            var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"census.{name}", () =>
            {
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, info.Width * 4, out _, out _);
            }), warmup: 3, iterations: 11);
            rows.Add((name, total, plain, copy.NonOverlapPixels + copy.OverlapPixels,
                (long)symbols.Green + symbols.OtherComponents, copy.CopyOps,
                ImgCs.Codecs.Webp.Vp8lDecoder.HuffmanHitCount, ImgCs.Codecs.Webp.Vp8lDecoder.HuffmanMissCount, hot));
        }

        // A. 五形态仓库流（1920×1080，判定口径现役语料；CENSUS_SKIP_REPO=1 跳过，供 A/B 提纯度量）
        if (Environment.GetEnvironmentVariable("CENSUS_SKIP_REPO") is null)
        {
            foreach (var file in Directory.GetFiles(streamRoot, "WebP-lossless-*-1920x1080.bin").OrderBy(x => x))
            {
                Census(Path.GetFileNameWithoutExtension(file).Replace("WebP-lossless-", ""), File.ReadAllBytes(file));
            }
        }

        // B. GB82 / GB82-SC 真实图：参照编码器（项目B）无损编码后普查。
        // CENSUS_FILTER 限定文件名子串；CENSUS_DUMP_DIR 落盘编码流；CENSUS_STREAM_DIR 读预生成流（A/B 提纯：两侧同字节、无每轮编码开销）。
        var filter = Environment.GetEnvironmentVariable("CENSUS_FILTER");
        var streamDir = Environment.GetEnvironmentVariable("CENSUS_STREAM_DIR");
        var dumpDir = Environment.GetEnvironmentVariable("CENSUS_DUMP_DIR");
        if (dumpDir is not null) Directory.CreateDirectory(dumpDir);
        if (streamDir is not null)
        {
            foreach (var file in Directory.GetFiles(streamDir, "*.bin").OrderBy(x => x))
            {
                Census(Path.GetFileNameWithoutExtension(file), File.ReadAllBytes(file));
            }
        }
        else
        {
            var encoder = ReferenceEncoders.Webp(lossless: true);
            foreach (var dir in new[] { "gb82", "gb82-sc" })
            {
                var root = Path.Combine("tests", "testdata", "png", dir);
                if (!Directory.Exists(root)) continue;
                foreach (var file in Directory.GetFiles(root, "*.png").OrderBy(x => x))
                {
                    if (filter is not null && !Path.GetFileName(file).Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                    using var image = Image.Load<Rgba32>(file);
                    using var ms = new MemoryStream();
                    image.Save(ms, encoder);
                    var bytes = ms.ToArray();
                    if (dumpDir is not null) File.WriteAllBytes(Path.Combine(dumpDir, Path.GetFileNameWithoutExtension(file) + ".bin"), bytes);
                    Census(dir + "/" + Path.GetFileNameWithoutExtension(file), bytes);
                }
            }
        }

        Console.WriteLine("形态普查（按普通像素占比降序；hot 为热态全链 ms，A/B 度量列）：");
        Console.WriteLine($"{"流",-34} {"总像素",9} {"普通像素",9} {"普通占比",8} {"拷贝占比",8} {"符号",10} {"复制操作",8} {"快表命中率",9} {"hot",8}");
        foreach (var r in rows.OrderByDescending(r => (double)r.PlainPx / Math.Max(1, r.Total)))
        {
            var plainShare = (double)r.PlainPx / Math.Max(1, r.Total);
            var copyShare = (double)r.CopyPx / Math.Max(1, r.Total);
            var fast = r.FastHit + r.FastMiss > 0 ? (double)r.FastHit / (r.FastHit + r.FastMiss) : double.NaN;
            Console.WriteLine($"{r.Name,-34} {r.Total,9} {r.PlainPx,9} {plainShare,7:P1} {copyShare,7:P1} {r.Symbols,10} {r.CopyOps,8} {fast,8:P2} {r.Hot,7:F2} ms");
        }
        return 0;
    }
}
