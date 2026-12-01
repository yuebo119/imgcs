// 对照实现的 AOT 可用性探针（T-M0-16）。只调用公开 API（compliance CR-05），调用形态取自各包公开 README。
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace RefProbe;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length >= 2 && args[0] == "--threads")
            {
                return MeasureThreadScaling(args.AsSpan(1));
            }

            var png = EncodePng();

            using var image = Image.Load<Rgba32>(png);
            Console.WriteLine($"imagesharp: {image.Width}x{image.Height}");

            using var buffer = ImageCodecs.Decode(png, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
            Console.WriteLine($"sdcb: {buffer.Width}x{buffer.Height}");

            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"refprobe 失败：{exception.GetType().Name}: {exception.Message}");
            return 1;
        }
    }

    /// <summary>
    /// 并行度口径探针：同一份流，对照包默认配置与单线程配置各测一次中位耗时。
    /// 用途是判定「本库单线程 vs 对照默认并行」的比值是否被并行度放大（合规：只调公开 API）。
    /// </summary>
    private static int MeasureThreadScaling(ReadOnlySpan<string> files)
    {
        var singleThread = Configuration.Default.Clone();
        singleThread.MaxDegreeOfParallelism = 1;
        Console.WriteLine($"cpu={Environment.ProcessorCount} defaultMDOP={Configuration.Default.MaxDegreeOfParallelism}");
        foreach (var path in files)
        {
            var bytes = File.ReadAllBytes(path);
            var defaultMs = Median(() => DecodeOnce(Configuration.Default, bytes));
            var singleMs = Median(() => DecodeOnce(singleThread, bytes));
            var name = Path.GetFileName(path);
            Console.WriteLine($"{name}\tdefault={defaultMs:F3}\tsingle={singleMs:F3}\tsingle/default={singleMs / defaultMs:F3}");
        }

        return 0;
    }

    private static double DecodeOnce(Configuration configuration, byte[] bytes)
    {
        var options = new DecoderOptions { Configuration = configuration };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var image = Image.Load<Rgba32>(options, bytes);
        var checksum = 0;
        for (var y = 0; y < image.Height; y += 17) checksum += image[0, y].R + image[image.Width - 1, y].A;
        watch.Stop();
        if (checksum == int.MaxValue) Console.WriteLine("checksum 巧合"); // 防消除，实际不触发
        return watch.Elapsed.TotalMilliseconds;
    }

    private static double Median(Func<double> sample)
    {
        for (var i = 0; i < 3; i++) sample();
        var values = new double[9];
        for (var i = 0; i < values.Length; i++) values[i] = sample();
        Array.Sort(values);
        return values[values.Length / 2];
    }

    private static byte[] EncodePng()
    {
        using var image = new Image<Rgba32>(4, 4);
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder());
        return stream.ToArray();
    }
}
