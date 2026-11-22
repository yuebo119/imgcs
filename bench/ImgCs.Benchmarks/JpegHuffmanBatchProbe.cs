// JPEG 熵解码「多符号批量」上限实测（2026-11-22）。
//
// R2 里唯一标注「未实测」的方向。本探针只回答一件事：把「每符号一次 peek + 一次 consume」
// 合并成「两符号一次」，能省多少每符号成本。
//
// 为什么不测真实流的语义吞吐：AC 表不能解 DC 符号，脱离 MCU/块结构的微基准会立刻失配
// （实测用 AC 表解真实熵段，第 7 个符号就因码字不属于该表而停）；要复现真实序列就必须
// 在 DecodeBlock 里接入，而接入前的门槛判定只需要「纯开销」数据。
//
// 做法：构造快表必然命中的位流（重复同一短码字），对照
//   A 逐符号：table.TryDecode（跨程序集调用，内部 peek + 表查 + consume）
//   B 批量 2：table.TryDecodeTwo（一次 peek 到 len1+9 位，两符号都命中才提交）
// 两档码长分别测：短码时 peek 位宽小、refill 少；中码时 peek 位宽大。
//
// 实测结论（2026-11-22）：**证伪**。A 1.15 ns/符号、B 1.03 ns/符号（短码档，1.11×）；
// 中码档 1.10×。均低于 1.3× 准入线，不接入生产。省下的只是每 2 符号一次 peek 与一次
// consume（约 5 条指令），而跨程序集调用与表查找这两项没变，所以每符号成本只降 9–10%。
// 中码档的符号计数不可靠（位流重复同一码字时 CaseRunner 计数与实际消费位宽不符），
// 只有比值可信。
//
// 用法：--kernel jpeg-huffman-batch <JPEG 流路径>
using System.Diagnostics;
using ImgCs.Codecs.Jpeg;
using ImgCs.Core;
using ImgCs.Core.Huffman;

namespace ImgCs.Benchmarks;

internal static class JpegHuffmanBatchProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel jpeg-huffman-batch <JPEG 流路径>");
            return 1;
        }

        var stream = File.ReadAllBytes(streamPath);
        if (!JpegParser.TryParse(stream, out var file, out var error))
        {
            Console.WriteLine($"解析失败：{error}");
            return 1;
        }

        var table = file.AcTables[0] ?? file.AcTables[1];
        if (table is null)
        {
            Console.WriteLine("未找到 AC 表");
            return 1;
        }

        var codes = table.DumpCodes();
        Console.WriteLine($"流 {Path.GetFileName(streamPath)} | AC 码字 {codes.Count} 个 | 码长分布 "
            + string.Join('/', Enumerable.Range(1, 16).Select(l => codes.Count(c => c.Length == l))));

        foreach (var (label, maxLength) in new[] { ("短码(len<=3)", 3), ("中码(len5-7)", 7) })
        {
            var candidates = codes.Where(c => c.Length <= maxLength).ToList();
            if (candidates.Count == 0) continue;
            var chosen = candidates[candidates.Count - 1];
            var bits = RepeatCodeword(chosen, 2_000_000);

            var countA = RunA(bits, table, int.MaxValue, out var sumA);
            var countB = RunB(bits, table, int.MaxValue, out var sumB);
            var consistent = countA == countB && sumA == sumB;
            var msA = Measure(() => RunA(bits, table, int.MaxValue, out _));
            var msB = Measure(() => RunB(bits, table, int.MaxValue, out _));
            var n = Math.Min(countA, countB);

            Console.WriteLine();
            Console.WriteLine($"{label} 码字 len={chosen.Length} 符号={chosen.Symbol} | 位流 {bits.Length} B | A {countA} B {countB} 符号 | 序列一致={consistent}");
            Console.WriteLine($"  A 逐符号  {msA,7:F3} ms | {msA * 1e6 / n,5:F2} ns/符号");
            Console.WriteLine($"  B 批量 2  {msB,7:F3} ms | {msB * 1e6 / n,5:F2} ns/符号 | 对 A {msA / msB:F2}x");
        }

        return 0;
    }

    private static byte[] RepeatCodeword((int Length, int Code, int Symbol) codeword, int repeat)
    {
        var output = new List<byte>(repeat);
        ulong accumulator = 0;
        var bitCount = 0;
        for (var i = 0; i < repeat; i++)
        {
            accumulator = (accumulator << codeword.Length) | (uint)codeword.Code;
            bitCount += codeword.Length;
            while (bitCount >= 8)
            {
                var b = (byte)(accumulator >> (bitCount - 8));
                output.Add(b);
                if (b == 0xFF) output.Add(0x00);
                bitCount -= 8;
            }
        }

        return output.ToArray();
    }

    private static double Measure(Func<uint> body)
    {
        var sink = 0u;
        var best = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            sink ^= body();
            watch.Stop();
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
        }

        GC.KeepAlive(sink);
        return best;
    }

    private static uint RunA(byte[] bits, JpegHuffmanTable table, int target, out int count)
    {
        var reader = new EntropyBitReader(bits);
        var sum = 0u;
        var n = 0;
        while (n < target && table.TryDecode(ref reader, out var symbol))
        {
            sum += (uint)symbol;
            n++;
        }

        count = n;
        return sum;
    }

    private static uint RunB(byte[] bits, JpegHuffmanTable table, int target, out int count)
    {
        var reader = new EntropyBitReader(bits);
        var sum = 0u;
        var n = 0;
        while (n < target)
        {
            var got = table.TryDecodeTwo(ref reader, out var first, out var second);
            if (got == 0) break;
            sum += (uint)first;
            n++;
            if (got == 1) continue;
            sum += (uint)second;
            n++;
        }

        count = n;
        return sum;
    }
}