// Paeth SIMD 在 adam7 上的最小复现（2026-11-22）。
// 32×24 RGBA8 Adam7，逐 pass 逐行对比 SIMD（mode 0）与表法（mode 1），打印首个不一致位置。
// 用法：--kernel png-paeth-adam7
using ImgCs.Codecs.Png.Kernels;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class PngPaethAdam7Probe
{
    public static int Run()
    {
        const int width = 32;
        const int height = 24;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0x1234);
        byte[] png;
        using (var image = Image.LoadPixelData<Rgba32>(rgba, width, height))
        {
            using var stream = new MemoryStream();
            image.Save(stream, new PngEncoder
            {
                ColorType = SixLabors.ImageSharp.Formats.Png.PngColorType.RgbWithAlpha,
                BitDepth = SixLabors.ImageSharp.Formats.Png.PngBitDepth.Bit8,
                InterlaceMethod = SixLabors.ImageSharp.Formats.Png.PngInterlaceMode.Adam7,
            });
            png = stream.ToArray();
        }

        var simd = new byte[width * height * 4];
        var table = new byte[width * height * 4];

        Unfilter.PaethMode = 1;
        var okTable = ImgCs.ImageCodec.TryDecodeInto(png, table, width * 4, out _, out var e1);
        Unfilter.PaethMode = 0;
        var okSimd = ImgCs.ImageCodec.TryDecodeInto(png, simd, width * 4, out _, out var e2);
        Unfilter.PaethMode = 0;

        Console.WriteLine($"解码 table={okTable}({e1}) simd={okSimd}({e2})");
        var firstDiff = -1;
        for (var i = 0; i < simd.Length; i++)
        {
            if (simd[i] != table[i]) { firstDiff = i; break; }
        }

        if (firstDiff < 0)
        {
            Console.WriteLine("产物一致");
            return 0;
        }

        var pixel = firstDiff / 4;
        Console.WriteLine($"首个差异 字节 {firstDiff}（像素 {pixel}，x={pixel % width}，y={pixel / width}，通道 {firstDiff % 4}）");
        Console.WriteLine($"  table={table[firstDiff]} simd={simd[firstDiff]}");
        var from = Math.Max(0, firstDiff - 8);
        Console.Write("  table: ");
        for (var i = from; i < Math.Min(simd.Length, firstDiff + 8); i++) Console.Write($"{table[i],4}");
        Console.WriteLine();
        Console.Write("  simd : ");
        for (var i = from; i < Math.Min(simd.Length, firstDiff + 8); i++) Console.Write($"{simd[i],4}");
        Console.WriteLine();

        var diffCount = 0;
        for (var i = 0; i < simd.Length; i++) if (simd[i] != table[i]) diffCount++;
        Console.WriteLine($"差异总数 {diffCount}/{simd.Length}");

        return 0;
    }
}