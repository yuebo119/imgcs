// 判定口径核查：对照侧的 PNG 解码是否校验 CRC（2026-11-22）。
//
// 背景：本库 PNG 解码稳态 23.45 ms 里 CRC 占 3.42 ms（14.5%），反滤波占 18.55（79%）。
// 若对照侧不校验 CRC，则判定比值里含本库「多做的正确性工作」，需要在阈值表注明口径。
// 做法（合规允许的黑盒对比）：把某个 IDAT 块的 CRC 字段翻转一位，数据本身不动，
// 看两侧解码器是否报错。同时用正确 CRC 的同一流作对照，确认翻转只影响 CRC 判定。
//
// 用法：--kernel png-crc-oracle <流路径>
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace ImgCs.Benchmarks;

internal static class PngCrcOracleProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel png-crc-oracle <PNG 流路径>");
            return 1;
        }

        const int width = 1920;
        const int height = 1080;
        var original = File.ReadAllBytes(streamPath);

        // 找第一个 IDAT 块的 CRC 字段（块起点 + 8 + length）
        var idatCrcOffset = FindFirstIdatCrc(original);
        if (idatCrcOffset < 0)
        {
            Console.WriteLine("未找到 IDAT");
            return 1;
        }

        var corrupted = (byte[])original.Clone();
        corrupted[idatCrcOffset] ^= 0xFF;

        Console.WriteLine($"流 {Path.GetFileName(streamPath)} | 原始 {original.Length} B | 翻转 IDAT CRC 字段偏移 {idatCrcOffset}（数据未动）");

        // 本库
        var destination = new byte[width * height * 4];
        ImgCs.ImageCodec.TryDecodeInto(original, destination, width * 4, out _, out var oursError);
        Console.WriteLine($"本库 | 原始 CRC: err={oursError}");
        ImgCs.ImageCodec.TryDecodeInto(corrupted, destination, width * 4, out _, out var oursCorruptError);
        Console.WriteLine($"本库 | CRC 翻转: err={oursCorruptError}");

        // 对照侧（黑盒：只调公开 API）
        Console.WriteLine($"对照侧 | 原始 CRC: {TryReference(original, width, height)}");
        Console.WriteLine($"对照侧 | CRC 翻转: {TryReference(corrupted, width, height)}");

        return 0;
    }

    private static string TryReference(byte[] stream, int width, int height)
    {
        try
        {
            using var image = Image.Load<Rgba32>(stream);
            return image.Width == width && image.Height == height ? "解码成功（不报错）" : $"解码成功但尺寸 {image.Width}x{image.Height}";
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message.Split('\n')[0]}";
        }
    }

    private static int FindFirstIdatCrc(byte[] stream)
    {
        var position = 8;
        while (position + 12 <= stream.Length)
        {
            var declared = ((uint)stream[position] << 24) | ((uint)stream[position + 1] << 16) | ((uint)stream[position + 2] << 8) | stream[position + 3];
            var type = ((uint)stream[position + 4] << 24) | ((uint)stream[position + 5] << 16) | ((uint)stream[position + 6] << 8) | stream[position + 7];
            if (type == 0x49444154) return position + 8 + (int)declared;
            if (type == 0x49454E44) break;
            position += 12 + (int)declared;
        }

        return -1;
    }
}