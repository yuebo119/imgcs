// TIFF 平铺编码段级探针（T-R03，2026-12-04）。
//
// 背景：平铺编码原为双遍（第一遍只累计压缩长度、第二遍重新 FillTile + Compress），
// 已改为单遍压缩直写数据区。本探针以 1920×1080 PhotoLike、256×256 平铺、Deflate 编码，
// 24 轮取中位，供 ab-verify 对比双遍/单遍。
//
// 用法：--kernel tiff-tiled-enc
using System.Diagnostics;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class TiffTiledProbe
{
    public static int Run(string? arg)
    {
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        // P1-2 对照修正（2026-12-14）：原探针只设 TileWidth 未开 Tiling，实际跑条带路径，
        // 双遍与单遍差异测不到。补 Tiling = true 才进入平铺编码。
        var options = new ImgCs.TiffEncodeOptions { Tiling = true, TileWidth = 256, Compression = ImgCs.TiffCompression.Deflate };
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Tiff);
        var destination = new byte[bound];

        void RunOnce()
        {
            if (!ImgCs.ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, options, destination, out _, out var error))
            {
                throw new InvalidOperationException($"tiled tiff encode failed: {error}");
            }
        }

        for (var i = 0; i < 5; i++) RunOnce();

        const int Rounds = 24;
        var samples = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            var watch = Stopwatch.StartNew();
            RunOnce();
            watch.Stop();
            samples[r] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        Console.WriteLine($"tiff.tiled-enc 1920x1080 tile=256 deflate {samples[Rounds / 2]:F3} ms");
        return 0;
    }
}
