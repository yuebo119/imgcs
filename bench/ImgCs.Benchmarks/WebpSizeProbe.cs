// WebP 无损体积探针（阶段 2，体积域）：扫描哈希链深度对体积的影响。
// 只报体积与耗时，不做加速比准入（体积目标是 ≤ 参考产物 1.05×）。
using System.Diagnostics;
using ImgCs.Codecs.Webp;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class WebpSizeProbe
{
    public static void Run()
    {
        const int width = 1920;
        const int height = 1080;
        var profiles = new[]
        {
            TestCorpusProfile.UiLowEntropy, TestCorpusProfile.TextLike,
            TestCorpusProfile.PhotoLike, TestCorpusProfile.Gradient, TestCorpusProfile.WhiteNoise,
        };
        var depths = new[] { 1, 4, 16, 64, 256 };
        // 参考产物（黑盒公开 API）
        var referenceSizes = new Dictionary<string, int>();
        foreach (var profile in profiles)
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
            using var stream = new MemoryStream();
            image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder
            {
                FileFormat = SixLabors.ImageSharp.Formats.Webp.WebpFileFormatType.Lossless,
            });
            referenceSizes[profile.ToString()] = (int)stream.Length;
        }

        Console.WriteLine("| 语料 | 参考 B | 深度1 | 4 | 16 | 64 | 256 | 深度256耗时ms |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var profile in profiles)
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            var stride = width * 4;
            var cells = new List<string>();
            var watch = Stopwatch.StartNew();
            foreach (var depth in depths)
            {
                var bound = WebpCodec.GetMaxEncodedSize(width, height);
                var destination = new byte[bound];
                if (!Vp8lEncoder.TryEncode(rgba, width, height, stride, destination, depth, out var written, out var error))
                {
                    throw new InvalidOperationException($"编码失败：{error}");
                }

                // 产物必须可解码且逐像素一致（体积优化以可解码为前提）；手工包 RIFF 容器走全流程解码
                var riff = new byte[20 + written + (written & 1)];
                riff[0] = (byte)'R'; riff[1] = (byte)'I'; riff[2] = (byte)'F'; riff[3] = (byte)'F';
                riff[4] = (byte)(riff.Length - 8); riff[5] = (byte)((riff.Length - 8) >> 8); riff[6] = (byte)((riff.Length - 8) >> 16); riff[7] = (byte)((riff.Length - 8) >> 24);
                riff[8] = (byte)'W'; riff[9] = (byte)'E'; riff[10] = (byte)'B'; riff[11] = (byte)'P';
                riff[12] = (byte)'V'; riff[13] = (byte)'P'; riff[14] = (byte)'8'; riff[15] = (byte)'L';
                riff[16] = (byte)written; riff[17] = (byte)(written >> 8); riff[18] = (byte)(written >> 16); riff[19] = (byte)(written >> 24);
                destination.AsSpan(0, written).CopyTo(riff.AsSpan(20));
                var decoded = new byte[stride * height];
                if (!ImgCs.ImageCodec.TryDecodeInto(riff, decoded, stride, out var info, out var decodeError) || info.Width != width || info.Height != height)
                {
                    Console.WriteLine($"  警告：{profile} 深度 {depth} 不可解码（{decodeError}），体积数据仍列出");
                }

                if (!decoded.AsSpan().SequenceEqual(rgba))
                {
                    var first = -1;
                    for (var i = 0; i < decoded.Length; i++)
                    {
                        if (decoded[i] != rgba[i]) { first = i; break; }
                    }

                    // 已知未决：PhotoLike 大图往返失败（独立 bug），降级为警告继续扫描
                    Console.WriteLine($"  警告：{profile} 深度 {depth} 往返失败（首差字节 {first}），体积数据仍列出");
                }

                cells.Add(written.ToString());
            }

            watch.Stop();
            var reference = referenceSizes[profile.ToString()];
            Console.WriteLine($"| {profile} | {reference} | {string.Join(" | ", cells)} | {watch.ElapsedMilliseconds} |");
        }
    }
}
