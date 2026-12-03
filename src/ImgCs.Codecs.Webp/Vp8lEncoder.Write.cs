// VP8L 位流写出：子图、码表描述与码长游程编码。
namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lEncoder
{
    /// <summary>写出无头部子图（调色板）：无缓存、单前缀组、五张码表 + 逐像素字面量。</summary>
    private static void WriteSubImage(BitWriter writer, List<uint> paletteDeltas, HuffmanScratch? scratch)
    {
        var tableSize = paletteDeltas.Count;
        var greenFreq = new int[256 + 24];
        var redFreq = new int[256];
        var blueFreq = new int[256];
        var alphaFreq = new int[256];
        foreach (var delta in paletteDeltas)
        {
            greenFreq[(int)((delta >> 8) & 0xFF)]++;
            redFreq[(int)((delta >> 16) & 0xFF)]++;
            blueFreq[(int)(delta & 0xFF)]++;
            alphaFreq[(int)(delta >> 24)]++;
        }
        _ = paletteDeltas;

        var greenCode = CodeTable.Build(greenFreq, 15, scratch);
        var redCode = CodeTable.Build(redFreq, 15, scratch);
        var blueCode = CodeTable.Build(blueFreq, 15, scratch);
        var alphaCode = CodeTable.Build(alphaFreq, 15, scratch);
        // 子图不用距离码，但这张表仍必须是合法的前缀码：全零码长会被严格实现判为空表
        // （外部真值解码器报 "Huffman table size is zero"）。Build 对全零频次返回单符号 0 的简单码。
        var distanceCode = CodeTable.Build(new int[40]);

        writer.WriteBits(0, 1); // 无颜色缓存；子图（allowMeta=false）直接读五张码表，不写单组位

        WriteCode(writer, greenCode, 256 + 24, scratch);
        WriteCode(writer, redCode, 256, scratch);
        WriteCode(writer, blueCode, 256, scratch);
        WriteCode(writer, alphaCode, 256, scratch);
        WriteCode(writer, distanceCode, 40, scratch);

        foreach (var delta in paletteDeltas)
        {
            greenCode.Write(writer, (int)((delta >> 8) & 0xFF));
            redCode.Write(writer, (int)((delta >> 16) & 0xFF));
            blueCode.Write(writer, (int)(delta & 0xFF));
            alphaCode.Write(writer, (int)(delta >> 24));
        }
    }

    private static void WriteCode(BitWriter writer, CodeTable table, int alphabetSize, HuffmanScratch? scratch)
    {
        var lengths = table.Lengths;
        var nonzero = 0;
        var first = -1;
        var second = -1;
        for (var i = 0; i < alphabetSize; i++)
        {
            if (lengths[i] == 0) continue;
            nonzero++;
            if (first < 0) first = i;
            else if (second < 0) second = i;
        }

        // 简单码只支持 0..255 的符号（symbol1 固定 8 位）；超出则走正常码长编码
        var allSmall = first >= 0 && first <= 255 && (second < 0 || second <= 255);
        if (nonzero <= 2 && allSmall)
        {
            // 简单码
            writer.WriteBits(1, 1);
            writer.WriteBits(nonzero <= 1 ? 0 : 1, 1);
            var symbol = Math.Max(0, first);
            var use8 = symbol > 1 ? 1 : 0;
            writer.WriteBits(use8, 1);
            writer.WriteBits(symbol, 1 + 7 * use8);
            if (nonzero == 2)
            {
                writer.WriteBits(second < 0 ? 0 : second, 8);
            }

            return;
        }

        // 普通码：先对码长序列做游程编码
        writer.WriteBits(0, 1);
        var rle = RleCodeLengths(lengths, alphabetSize, scratch is null ? null : scratch.Rle ??= new List<(int, int, int)>());
        var clFreq = new int[19];
        foreach (var symbol in rle) clFreq[symbol.Symbol]++;
        // 码长表的码长字段只有 3 位（0..7），构建时限深 7，超出时平滑频次重试
        var clTable = CodeTable.Build(clFreq, maxCodeLength: 7, scratch);

        writer.WriteBits(19 - 4, 4);
        ReadOnlySpan<int> order = [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
        for (var i = 0; i < 19; i++) writer.WriteBits(clTable.Lengths[order[i]], 3);

        writer.WriteBits(0, 1); // max_symbol = 字母表大小

        foreach (var (symbol, extraBits, extraValue) in rle)
        {
            clTable.Write(writer, symbol);
            if (extraBits > 0) writer.WriteBits(extraValue, extraBits);
        }
    }

    private static List<(int Symbol, int ExtraBits, int ExtraValue)> RleCodeLengths(byte[] lengths, int alphabetSize, List<(int, int, int)>? buffer = null)
    {
        var result = buffer ?? new List<(int, int, int)>();
        result.Clear();
        var index = 0;
        var previousNonZero = 8;
        while (index < alphabetSize)
        {
            var value = lengths[index];
            var run = 1;
            while (index + run < alphabetSize && lengths[index + run] == value) run++;

            if (value == 0)
            {
                var remaining = run;
                while (remaining >= 11)
                {
                    var count = Math.Min(138, remaining);
                    result.Add((18, 7, count - 11));
                    remaining -= count;
                }

                while (remaining >= 3)
                {
                    var count = Math.Min(10, remaining);
                    result.Add((17, 3, count - 3));
                    remaining -= count;
                }

                for (var i = 0; i < remaining; i++) result.Add((0, 0, 0));
            }
            else
            {
                // 首个非零值直接发出，后续相同值用 16 号重复
                result.Add((value, 0, 0));
                previousNonZero = value;
                var remaining = run - 1;
                while (remaining >= 3)
                {
                    var count = Math.Min(6, remaining);
                    result.Add((16, 2, count - 3));
                    remaining -= count;
                }

                for (var i = 0; i < remaining; i++) result.Add((previousNonZero, 0, 0));
            }

            index += run;
        }

        return result;
    }

    /// <summary>指令构成统计与频次遍历合并为一次扫描（2026-11-29 接入）：true 时 instr-scan 不单独遍历。</summary>
    internal static bool FusedScan = true;
}
