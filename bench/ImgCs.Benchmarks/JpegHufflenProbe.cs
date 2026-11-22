// JPEG 熵解码「实际码长分布」诊断（2026-11-22）。
//
// 台账 R2 记的「9 位快表覆盖 99% 码字空间」是码字空间口径（1<<9 只命中 AC 表 14.2% 的码字），
// 与实际解码符号的使用率是两回事。判定语料 PhotoLike 用标准亮度 AC 表，其中 125 个码字是 16 位。
// 本探针回答：真实熵段里有多少符号落在 9 位之外，分布长什么样。
//
// 做法：复用 `--kernel jpeg-fasttable` 的 9 位可参数化表与 MCU 遍历（同程序集、无生产钩子），
// 顺带统计每个符号实际消费的码长。产量已与该探针的生产基准校验和交叉验证过（逐段一致）。
//
// 用法：--kernel jpeg-hufflen <JPEG 流路径>
using ImgCs.Codecs.Jpeg;
using ImgCs.Core.Huffman;

namespace ImgCs.Benchmarks;

internal static class JpegHufflenProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel jpeg-hufflen <JPEG 流路径>");
            return 1;
        }

        var bytes = File.ReadAllBytes(streamPath);
        if (!JpegParser.TryParse(bytes, out var file, out var error))
        {
            Console.WriteLine($"解析失败：{error}");
            return 1;
        }

        if (file.Scans.Count == 0) return 1;
        var scan = file.Scans[0];
        if (scan.SpectralStart > 0)
        {
            Console.WriteLine("渐进式 AC 段，本探针不覆盖");
            return 1;
        }

        var frame = file.Frame;
        var dcCodes = new List<(int Length, int Code, int Symbol)>[4];
        var acCodes = new List<(int Length, int Code, int Symbol)>[4];
        for (var i = 0; i < 4; i++)
        {
            dcCodes[i] = scan.DcTables[i]?.DumpCodes() ?? [];
            acCodes[i] = scan.AcTables[i]?.DumpCodes() ?? [];
        }

        var dcTables = dcCodes.Select(c => c.Count > 0 ? new VariableFastTable(c, JpegHuffmanTable.FastBits) : null).ToArray();
        var acTables = acCodes.Select(c => c.Count > 0 ? new VariableFastTable(c, JpegHuffmanTable.FastBits) : null).ToArray();

        var histogram = new long[17];
        var entropy = bytes.AsSpan(scan.EntropyStart, scan.EntropyEnd - scan.EntropyStart);
        var (symbols, _) = JpegFastTableProbe.DecodeEntropy(
            entropy, scan, frame, dcTables, acTables, histogram);

        if (symbols == 0)
        {
            Console.WriteLine("未统计到符号");
            return 1;
        }

        long fallbacks = 0;
        var weighted = 0.0;
        for (var length = 1; length < histogram.Length; length++)
        {
            weighted += (double)histogram[length] * length;
            if (length > JpegHuffmanTable.FastBits) fallbacks += histogram[length];
        }

        Console.WriteLine(
            $"{Path.GetFileName(streamPath)} | {frame.Width}x{frame.Height} | MCU {frame.McuColumns}x{frame.McuRows} | "
            + $"分量 {scan.ComponentCount} | 采样 {frame.MaxHorizontalSampling}x{frame.MaxVerticalSampling}");
        Console.WriteLine(
            $"  符号 {symbols:N0} | 平均码长 {weighted / symbols:F2} 位 | "
            + $">9 位回退 {fallbacks:N0}（{100.0 * fallbacks / symbols:F2}%）");
        Console.WriteLine(
            "  实际码长占比: "
            + string.Join(
                " ",
                Enumerable.Range(1, 16)
                    .Where(l => histogram[l] > 0)
                    .Select(l => $"{l}:{100.0 * histogram[l] / symbols:F2}%")));

        return 0;
    }
}