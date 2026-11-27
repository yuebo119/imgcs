// TIFF 无压缩档编码两态探针（2026-11-27）：直写目标缓冲 对 池租借 raw + 整产物拷贝。
//
// 问题：TryEncode 先 RgbaToRgb 写进 ArrayPool 租的 raw，再整段 CopyTo(destination)；
// 1920×1080 的 RGB 裁掉后是 6.22 MB，无压缩档这次拷贝是纯冗余搬运（像素在 raw 里已经是最终字节）。
// 无压缩档的产物长度在写头之前就完全确定（140 + w×h×3），所以可以在像素生成阶段直接写目标。
// Deflate 档必须先有完整 raw 才能压缩，不在本探针范围。
//
// 两态都在同一构建内：A 态 DirectWriteEnabled=true（直写），B 态 false（池租借+拷贝），
// 交替 24 轮取末 6 轮中位，并校验产物逐字节一致。
//
// 用法：--kernel tiff-enc-ab [<profile>] [<宽> <高>]，缺省 PhotoLike 1920×1080
using System.Diagnostics;
using ImgCs;
using ImgCs.Codecs.Tiff;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class TiffEncProbe
{
    public static int Run(string? args)
    {
        var parts = (args ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var profileName = parts.Length > 0 ? parts[0] : "PhotoLike";
        var width = parts.Length > 2 ? int.Parse(parts[1]) : 1920;
        var height = parts.Length > 2 ? int.Parse(parts[2]) : 1080;
        var profile = Enum.Parse<TestCorpusProfile>(profileName, ignoreCase: true);

        var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff, new TiffEncodeOptions { UseDeflate = false });
        var destination = new byte[bound];

        byte[]? productA = null;
        byte[]? productB = null;

        double Measure(bool direct)
        {
            TiffCodec.DirectWriteEnabled = direct;
            var sw = Stopwatch.StartNew();
            if (!ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Tiff,
                    new TiffEncodeOptions { UseDeflate = false }, destination, out var written, out var err))
            {
                throw new InvalidOperationException($"TIFF 无压缩编码失败：{err}");
            }

            sw.Stop();
            if (direct) productA ??= destination.AsSpan(0, written).ToArray();
            else productB ??= destination.AsSpan(0, written).ToArray();
            return sw.Elapsed.TotalMilliseconds;
        }

        try
        {
            for (var i = 0; i < 3; i++)
            {
                Measure(true);
                Measure(false);
            }

            const int Rounds = 24;
            var a = new double[Rounds];
            var b = new double[Rounds];
            for (var r = 0; r < Rounds; r++)
            {
                if ((r & 1) == 0)
                {
                    a[r] = Measure(true);
                    b[r] = Measure(false);
                }
                else
                {
                    b[r] = Measure(false);
                    a[r] = Measure(true);
                }
            }

            static double Median(double[] xs, int from)
            {
                var tail = xs[from..];
                Array.Sort(tail);
                return tail.Length % 2 == 1 ? tail[tail.Length / 2] : (tail[tail.Length / 2 - 1] + tail[tail.Length / 2]) / 2;
            }

            var ma = Median(a, Rounds - 6);
            var mb = Median(b, Rounds - 6);
            var identical = productA is not null && productB is not null && productA.AsSpan().SequenceEqual(productB);

            Console.WriteLine(
                $"tiff.enc.ab {profileName} {width}x{height} | 直写 {ma,6:F3} ms | 池租借+拷贝 {mb,6:F3} ms | "
                + $"speedup {mb / ma:F3}x | 产物 {productA?.Length ?? 0} B | 逐字节一致={identical}");

            return identical ? 0 : 1;
        }
        finally
        {
            TiffCodec.DirectWriteEnabled = true;
        }
    }
}
