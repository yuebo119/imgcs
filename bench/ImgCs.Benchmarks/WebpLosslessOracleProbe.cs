using ImgCs.Core;

namespace ImgCs.Benchmarks;

/// <summary>
/// WebP 无损解码的三方核对：本库 / 项目A（Sdcb）/ 项目B（ImageSharp）。
/// 目的：判定「项目A 快 12.8×」是否真实。
/// 怀疑：矩阵里的 SdcbDecodeCase 用 ImageCodecs.Decode（分配 PixelBuffer），若其像素是惰性物化，
/// 则耗时只含解析；且该用例返回空数组，产物从未被对拍。
/// 做法：①用 TryDecodeInto 写进同一目标缓冲（口径与矩阵一致且能拿到像素）；
/// ②逐字节对拍三方产物；③单独测只读信息（TryReadInfo）的耗时作为「纯解析下界」。
/// </summary>
internal static class WebpLosslessOracleProbe
{
    public static int Run(string streamRoot)
    {
        const int width = 1920;
        const int height = 1080;
        var stride = width * 4;

        foreach (var profile in new[] { "WhiteNoise", "Gradient", "PhotoLike", "UiLowEntropy", "TextLike" })
        {
            var path = Path.Combine(streamRoot, $"WebP-lossless-{profile}-{width}x{height}.bin");
            if (!File.Exists(path))
            {
                Console.WriteLine($"  [skip] {profile}：流不存在");
                continue;
            }

            var stream = File.ReadAllBytes(path);
            var ours = new byte[stride * height];
            var theirs = new byte[stride * height];

            if (!ImgCs.ImageCodec.TryDecodeInto(stream, ours, stride, out _, out var ourErr, DecodeOptions.Default))
            {
                Console.Error.WriteLine($"本库解码失败：{ourErr}");
                return 1;
            }

            // 纯解析下界：只读信息，不碰像素
            var infoMs = CaseRunner.MeasureKernel(new ActionKernelCase($"info.{profile}", () =>
            {
                Sdcb.SimdCodecs.ImageCodecs.TryReadInfo(stream, out var info);
                _ = info;
            }), warmup: 3, iterations: 11);

            // 项目A：TryDecodeInto 写进同一缓冲
            var sdcbOk = true;
            var sdcbMs = CaseRunner.MeasureKernel(new ActionKernelCase($"sdcb.{profile}", () =>
            {
                if (!Sdcb.SimdCodecs.ImageCodecs.TryDecodeInto(
                        stream, theirs, stride, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32, null, default))
                {
                    sdcbOk = false;
                }
            }), warmup: 3, iterations: 11);

            // 项目B：ImageSharp（与矩阵同款公开 API：Image.Load）
            var refMs = CaseRunner.MeasureKernel(new ActionKernelCase($"ref.{profile}", () =>
            {
                using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(stream);
                _ = image.Width;
            }), warmup: 2, iterations: 5);

            // 本库计时
            var oursMs = CaseRunner.MeasureKernel(new ActionKernelCase($"ours.{profile}", () =>
            {
                ImgCs.ImageCodec.TryDecodeInto(stream, ours, stride, out _, out _, DecodeOptions.Default);
            }), warmup: 3, iterations: 11);

            string verdict;
            if (!sdcbOk)
            {
                verdict = "项目A TryDecodeInto 返回 false（该流不支持）";
            }
            else
            {
                var diff = 0;
                var maxDiff = 0;
                for (var i = 0; i < ours.Length; i++)
                {
                    var d = Math.Abs(ours[i] - theirs[i]);
                    if (d != 0) diff++;
                    if (d > maxDiff) maxDiff = d;
                }

                verdict = diff == 0
                    ? "逐字节一致"
                    : $"差异 {diff}/{ours.Length}（{diff * 100.0 / ours.Length:F2}%），最大差 {maxDiff}";
            }

            Console.WriteLine($"{profile,-14} 本库 {oursMs,7:F2} | 项目A {sdcbMs,6:F2} | 项目B {refMs,7:F2} ms | 项目A 只读信息 {infoMs:F2} ms | 产物：{verdict}");
        }

        return 0;
    }
}
