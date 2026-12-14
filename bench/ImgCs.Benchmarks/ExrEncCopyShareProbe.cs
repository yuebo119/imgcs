// EXR 编码块拷贝占比探针（P1-6 决策依据，2026-12-14）。
//
// 现状：ExrEncoder 把每块压缩数据放进 List<byte[]>，最后整表拷入目标。本探针测
// 「编码总时长」与「等价数据量的 Buffer.BlockCopy 时长」，给出块拷贝的占比上界。
// 占比低于 10% 即按方案停止条件搁置改造。
// 用法：--kernel exr-enc-copy-share
using System.Diagnostics;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class ExrEncCopyShareProbe
{
    public static int Run()
    {
        const int width = 640;
        const int height = 360;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var floats = new float[width * height * 4];
        for (var i = 0; i < floats.Length; i++) floats[i] = rgba[i] / 255f;

        var bound = ImgCs.ImageCodec.GetMaxEncodedSizeFloat(width, height, ImgCs.ImageFormat.Exr);
        var destination = new byte[bound];

        int written = 0;
        var options = new ImgCs.ExrEncodeOptions();
        void RunOnce()
        {
            if (!ImgCs.ImageCodec.TryEncodeFloat(floats, width, height, width * 4, options, destination, out written, out var error))
            {
                throw new InvalidOperationException($"exr encode failed: {error}");
            }
        }

        for (var i = 0; i < 3; i++) RunOnce();

        const int Rounds = 11;
        var encodeMs = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            var watch = Stopwatch.StartNew();
            RunOnce();
            watch.Stop();
            encodeMs[r] = watch.Elapsed.TotalMilliseconds;
        }

        // 等价数据量的拷贝时长：把 written 字节从一块搬到另一块，取中位。
        var source = new byte[written];
        var target = new byte[written];
        var copyMs = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            var watch = Stopwatch.StartNew();
            Buffer.BlockCopy(source, 0, target, 0, written);
            watch.Stop();
            copyMs[r] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(encodeMs);
        Array.Sort(copyMs);
        var enc = encodeMs[Rounds / 2];
        var copy = copyMs[Rounds / 2];
        Console.WriteLine($"exr-enc-copy-share.PhotoLike enc={enc:F4} copy={copy:F4} share={100.0 * copy / enc:F2}% size={written}");
        return 0;
    }
}
