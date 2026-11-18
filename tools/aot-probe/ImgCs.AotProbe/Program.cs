// AOT 发布产物探针（T-M0-16）。被 AOT 链接的程序集必须能在无 JIT 环境跑通本程序。
// 每接入一个格式，把该格式的往返用例加进 RunCases。
using ImgCs;

namespace ImgCs.AotProbe;

public static class Program
{
    public static int Main()
    {
        var failures = RunCases();
        Console.WriteLine(failures == 0 ? "aot-probe: 全部用例通过" : $"aot-probe: 失败 {failures} 项");
        return failures == 0 ? 0 : 1;
    }

    private static int RunCases()
    {
        var failures = 0;

        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        if (ImageCodec.DetectFormat(png) != ImageFormat.Png)
        {
            Console.Error.WriteLine("格式识别失败：PNG 前缀未识别");
            failures++;
        }

        if (!ImageCodec.IsDecodeSupported(ImageFormat.Jpeg) || !ImageCodec.IsEncodeSupported(ImageFormat.Jpeg))
        {
            Console.Error.WriteLine("能力表失败：JPEG 未声明支持");
            failures++;
        }

        var info = new ImageInfo(ImageFormat.Png, 16, 16, bitsPerChannel: 8, hasAlpha: true);
        if (info.RgbaByteCount != 16 * 16 * 4)
        {
            Console.Error.WriteLine("ImageInfo 计算失败");
            failures++;
        }

        return failures;
    }
}
