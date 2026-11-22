// 内存采集：九格式编码/解码的分配字节。
// 会话目标要求「降低内存占用」，但此前的判定表只有耗时，内存维度零测量、零动作。
// 口径：GC.GetAllocatedBytesForCurrentThread 差值 ÷ 迭代数（单线程，C-13），
// 目标缓冲在循环外分配并复用，因此只统计编解码器内部自身的分配，不含输出缓冲。
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class MemoryProbe
{
    private static readonly ImgCs.ImageFormat[] Formats =
    [
        ImgCs.ImageFormat.Jpeg,
        ImgCs.ImageFormat.Png,
        ImgCs.ImageFormat.Gif,
        ImgCs.ImageFormat.Bmp,
        ImgCs.ImageFormat.Tiff,
        ImgCs.ImageFormat.Webp,
        ImgCs.ImageFormat.Qoi,
        ImgCs.ImageFormat.Tga,
        ImgCs.ImageFormat.Pbm,
    ];

    private static readonly (string Name, TestCorpusProfile Profile)[] Corpora =
    [
        ("UiLow", TestCorpusProfile.UiLowEntropy),
        ("Photo", TestCorpusProfile.PhotoLike),
        ("Noise", TestCorpusProfile.WhiteNoise),
    ];

    public static int Run(string[] args)
    {
        var width = args.Length > 0 && int.TryParse(args[0], out var w) ? w : 1024;
        var height = args.Length > 1 && int.TryParse(args[1], out var h) ? h : 768;
        const int warmup = 3;
        const int iterations = 10;
        var pixels = (double)width * height;

        Console.WriteLine($"内存采集 {width}x{height}，{warmup} 次预热 + {iterations} 次计数；单位为编解码器自身分配字节/次");
        Console.WriteLine();
        Console.WriteLine($"{"格式",-6} {"语料",-6} {"编码字节",12} {"编码",10} {"解码字节",12} {"解码",10}");

        foreach (var format in Formats)
        {
            foreach (var (name, profile) in Corpora)
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, format, null);
                var destination = new byte[bound];
                if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, format, null, destination, out var written, out var encodeError))
                {
                    Console.WriteLine($"{format,-6} {name,-6} 编码失败 {encodeError}");
                    continue;
                }

                var encoded = destination.AsSpan(0, written).ToArray();
                var decoded = new byte[width * height * 4];

                for (var i = 0; i < warmup; i++)
                {
                    ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, format, null, destination, out _, out _);
                    ImgCs.ImageCodec.TryDecodeInto(encoded, decoded, width * 4, out _, out _);
                }

                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < iterations; i++)
                {
                    ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, format, null, destination, out _, out _);
                }

                var encodeBytes = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;

                before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < iterations; i++)
                {
                    ImgCs.ImageCodec.TryDecodeInto(encoded, decoded, width * 4, out _, out _);
                }

                var decodeBytes = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;

                Console.WriteLine(
                    $"{format,-6} {name,-6} {encodeBytes,12} {encodeBytes / pixels,10:F2} {decodeBytes,12} {decodeBytes / pixels,10:F2}");
            }
        }

        Console.WriteLine();
        Console.WriteLine("右侧两列为每像素字节；4.00 = 一整帧 RGBA。值 > 4 表示除输出缓冲外还分配了整帧级工作区。");
        return 0;
    }

    /// <summary>跨遍复用工作区的产物一致性核对：开关两态各编码一次，逐字节比较；
    /// 再同进程交替计时（每轮复用/旧路背靠背，取中位），给出跨批不可比时的同批比值证据。</summary>
    public static int RunScratchAb(string[] args)
    {
        var width = args.Length > 0 && int.TryParse(args[0], out var w) ? w : 1024;
        var height = args.Length > 1 && int.TryParse(args[1], out var h) ? h : 768;
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Webp, null);
        var reuse = new byte[bound];
        var legacy = new byte[bound];
        var allSame = true;

        var cases = new List<(string Name, byte[] Rgba)>();
        foreach (var (name, profile) in Corpora)
        {
            cases.Add((name, TestCorpus.Build(profile, width, height, 0xBEEF)));
        }

        // 调色板路径（≤256 色）也要覆盖：它同样租用哈希桶，只是第一遍即短路。
        var palette = new byte[width * height * 4];
        uint[] colors = [0xFF0000FF, 0xFF00FF00, 0xFFFF0000, 0xFF000000, 0xFFFFFFFF];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var c = colors[(y / 4 + x / 4) % colors.Length];
                var o = (y * width + x) * 4;
                palette[o] = (byte)(c & 0xFF);
                palette[o + 1] = (byte)((c >> 8) & 0xFF);
                palette[o + 2] = (byte)((c >> 16) & 0xFF);
                palette[o + 3] = (byte)((c >> 24) & 0xFF);
            }
        }

        cases.Add(("Palette", palette));

        const int rounds = 9;
        foreach (var (name, rgba) in cases)
        {
            ImgCs.Codecs.Webp.Vp8lEncoder.ReuseScratch = true;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, reuse, out var reuseLength, out _);
            ImgCs.Codecs.Webp.Vp8lEncoder.ReuseScratch = false;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, legacy, out var legacyLength, out _);
            ImgCs.Codecs.Webp.Vp8lEncoder.ReuseScratch = true;

            var same = reuseLength == legacyLength && reuse.AsSpan(0, reuseLength).SequenceEqual(legacy.AsSpan(0, legacyLength));
            allSame &= same;

            // 同进程交替：每轮复用与旧路背靠背，消除机器状态漂移；再取中位
            var reuseTimes = new double[rounds];
            var legacyTimes = new double[rounds];
            for (var r = 0; r < rounds; r++)
            {
                reuseTimes[r] = MeasureOnce(rgba, reuse, width, height, reuseOn: true);
                legacyTimes[r] = MeasureOnce(rgba, legacy, width, height, reuseOn: false);
            }

            Array.Sort(reuseTimes);
            Array.Sort(legacyTimes);
            var reuseMedian = reuseTimes[rounds / 2];
            var legacyMedian = legacyTimes[rounds / 2];
            Console.WriteLine($"{name,-8} 复用 {reuseLength,9} 字节 / 旧路 {legacyLength,9} 字节 → {(same ? "逐字节一致" : "不一致")} | 中位 复用 {reuseMedian,7:F3} ms / 旧路 {legacyMedian,7:F3} ms → {reuseMedian / legacyMedian:F3}x");
        }

        return allSame ? 0 : 1;
    }

    private static double MeasureOnce(byte[] rgba, byte[] destination, int width, int height, bool reuseOn)
    {
        ImgCs.Codecs.Webp.Vp8lEncoder.ReuseScratch = reuseOn;
        // 预热一次再计时，避免首轮 JIT/池冷启动污染
        ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out _, out _);
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out _, out _);
        var elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - start;
        ImgCs.Codecs.Webp.Vp8lEncoder.ReuseScratch = true;
        return elapsed * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    /// <summary>GIF 编码的内存分段归因（GifCodec.AllocTrace）。</summary>
    public static int RunGifAllocTrace(string[] args)
    {
        var width = args.Length > 0 && int.TryParse(args[0], out var w) ? w : 1024;
        var height = args.Length > 1 && int.TryParse(args[1], out var h) ? h : 768;
        var pixels = (double)width * height;
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Gif, null);
        var destination = new byte[bound];

        foreach (var (name, profile) in Corpora)
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            for (var i = 0; i < 3; i++)
            {
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Gif, null, destination, out _, out _);
            }

            var trace = new List<(string Label, long Bytes)>();
            ImgCs.Codecs.Gif.GifCodec.AllocTrace = trace;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Gif, null, destination, out var written, out _);
            ImgCs.Codecs.Gif.GifCodec.AllocTrace = null;

            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(destination.AsSpan(0, written)));
            var total = trace.Sum(e => e.Bytes);
            Console.WriteLine($"== {name} {width}x{height}  合计 {total} 字节（{total / pixels:F2} B/px）产物 {written} 字节 sha256 {digest[..16]}");
            foreach (var group in trace.GroupBy(e => e.Label).OrderByDescending(g => g.Sum(e => e.Bytes)))
            {
                var sum = group.Sum(e => e.Bytes);
                Console.WriteLine($"   {group.Key,-16} {sum,11} {sum / pixels,8:F2} B/px  ×{group.Count()}");
            }
        }

        return 0;
    }

    /// <summary>WebP 无损编码的内存分段归因（Vp8lEncoder.AllocTrace）。</summary>
    public static int RunAllocTrace(string[] args)
    {
        var width = args.Length > 0 && int.TryParse(args[0], out var w) ? w : 1024;
        var height = args.Length > 1 && int.TryParse(args[1], out var h) ? h : 768;
        var pixels = (double)width * height;
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Webp, null);
        var destination = new byte[bound];

        foreach (var (name, profile) in Corpora)
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            for (var i = 0; i < 3; i++)
            {
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out _, out _);
            }

            var trace = new List<(string Label, long Bytes)>();
            ImgCs.Codecs.Webp.Vp8lEncoder.AllocTrace = trace;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out var written, out _);
            ImgCs.Codecs.Webp.Vp8lEncoder.AllocTrace = null;

            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(destination.AsSpan(0, written)));
            var total = trace.Sum(e => e.Bytes);
            Console.WriteLine($"== {name} {width}x{height}  合计 {total} 字节（{total / pixels:F2} B/px）产物 {written} 字节 sha256 {digest[..16]}");
            foreach (var group in trace.GroupBy(e => e.Label).OrderByDescending(g => g.Sum(e => e.Bytes)))
            {
                var sum = group.Sum(e => e.Bytes);
                Console.WriteLine($"   {group.Key,-16} {sum,11} {sum / pixels,8:F2} B/px  ×{group.Count()}");
            }
        }

        return 0;
    }
}
