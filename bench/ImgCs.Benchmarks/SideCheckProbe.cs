using System.Diagnostics;
using ImgCs;

/// <summary>
/// 对照侧口径取证（纯行为测量）：只调用双方公开解码 API 并计时，不读取任何元数据或内部结构。
/// 用途：判别对照侧是否多线程（CPU 时间 ÷ 墙钟 &gt; 1.5），以及是否抛异常。
/// 像素正确性对拍走项目B（ImageSharp，已验证单线程且输出与本库逐字节一致），
/// 项目A 侧按净室规则不做实现对拍（取不到公开的 byte[] 出口，也不以枚举其类型成员的方式绕过）。
/// 用法：--kernel sidecheck &lt;格式&gt; [流路径]
/// </summary>
internal static class SideCheckProbe
{
    public static int Run(string arg)
    {
        string? path;
        string format;
        if (File.Exists(arg))
        {
            path = arg;
            format = GuessFormat(Path.GetFileName(arg));
        }
        else
        {
            format = arg;
            path = PickStream(format);
        }

        if (path is null || !File.Exists(path))
        {
            Console.Error.WriteLine($"找不到 {format} 的流文件");
            return 2;
        }

        var data = File.ReadAllBytes(path);
        Console.WriteLine($"流 {Path.GetFileName(path)}  {data.Length:N0} B");
        if (!ImageCodec.TryReadInfo(data, out var info, out var rerr))
        {
            Console.Error.WriteLine($"TryReadInfo 失败：{rerr}");
            return 2;
        }

        var (w, h) = (info.Width, info.Height);
        Console.WriteLine($"尺寸 {w}x{h}  期望 RGBA {w * h * 4:N0} B");
        var ours = new byte[w * h * 4];
        if (!ImageCodec.TryDecodeInto(data, ours, w * 4, out _, out var derr))
        {
            Console.Error.WriteLine($"本库解码失败：{derr}");
            return 2;
        }

        // 本库：计时 + 并行度（应恒为 1.0，单线程口径 C-13）
        Measure("imgcs", () => { ImageCodec.TryDecodeInto(data, ours, w * 4, out _, out _); });
        // 项目B：计时 + 并行度 + 像素对拍（唯一可信对照）
        CompareWithOurs("项目B", data, ours, w, h);
        // 项目A：只测计时与并行度
        Measure("项目A", () => { using var img = Sdcb.SimdCodecs.ImageCodecs.Decode(data, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32); });
        return 0;
    }

    private static string GuessFormat(string fileName)
    {
        foreach (var f in new[] { "JPEG", "PNG", "GIF", "WebP", "BMP", "TIFF", "TGA", "PBM", "QOI" })
        {
            if (fileName.StartsWith(f, StringComparison.OrdinalIgnoreCase)) return f;
        }

        return "JPEG";
    }

    private static string? PickStream(string format)
    {
        var dir = Path.Combine("bench", "corpus", "streams", format);
        if (!Directory.Exists(dir)) return null;
        var files = Directory.GetFiles(dir, "*1920x1080.bin");
        return files.FirstOrDefault(f => f.Contains("WhiteNoise", StringComparison.OrdinalIgnoreCase))
            ?? files.OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>只测时间与并行度：预热 2 次后采样 7 次取最小，CPU 时间与墙钟同段采集。</summary>
    private static void Measure(string name, Action action)
    {
        try
        {
            for (var i = 0; i < 2; i++) action();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{name}: 预热抛异常 {ex.GetType().Name}: {ex.Message}");
            return;
        }

        var best = double.MaxValue;
        var bestParallel = double.NaN;
        for (var i = 0; i < 7; i++)
        {
            var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            action();
            wall.Stop();
            var cpuAfter = Process.GetCurrentProcess().TotalProcessorTime;
            var ms = wall.Elapsed.TotalMilliseconds;
            if (ms < best)
            {
                best = ms;
                bestParallel = ms > 0.01 ? (cpuAfter - cpuBefore).TotalMilliseconds / ms : double.NaN;
            }
        }

        Console.WriteLine($"{name}: {best,7:F2} ms  并行度 {bestParallel:F2}{(bestParallel > 1.5 ? "（多线程）" : "（单线程）")}");
    }

    private static void CompareWithOurs(string name, byte[] data, byte[] ours, int w, int h)
    {
        byte[] theirs;
        int tw, th;
        try
        {
            using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(data);
            tw = image.Width;
            th = image.Height;
            theirs = new byte[tw * th * 4];
            image.CopyPixelDataTo(theirs);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{name}: 解码抛异常 {ex.GetType().Name}: {ex.Message}");
            return;
        }

        if (tw != w || th != h)
        {
            Console.WriteLine($"{name}: 尺寸不符 {tw}x{th}");
            return;
        }

        long diffPixels = 0, sumSq = 0;
        var maxErr = 0;
        for (var i = 0; i < w * h; i++)
        {
            var o = i * 4;
            var d = 0;
            for (var c = 0; c < 4; c++)
            {
                var delta = Math.Abs(ours[o + c] - theirs[o + c]);
                if (delta > d) d = delta;
                sumSq += (long)delta * delta;
            }

            if (d > 0) diffPixels++;
            if (d > maxErr) maxErr = d;
        }

        var mse = (double)sumSq / (w * h * 4);
        var psnr = mse == 0 ? 99.0 : 10 * Math.Log10(255.0 * 255.0 / mse);
        Console.WriteLine($"{name}: 不同像素 {diffPixels * 100.0 / (w * h):F2}%  最大误差 {maxErr}  PSNR {psnr:F2} dB");
        Measure(name, () =>
        {
            using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(data);
        });
    }
}
