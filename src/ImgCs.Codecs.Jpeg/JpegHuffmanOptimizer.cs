// JPEG 按内容优化的 Huffman 表（ADR-035，IR-13）：从符号频次构造受限码长（≤16）的最优表。
// 算法与 T.81 Annex K.2 的码长生成一致：合并最小频率、限制码长、按 (码长, 符号) 排序。
namespace ImgCs.Codecs.Jpeg;

internal static class JpegHuffmanOptimizer
{
    /// <summary>
    /// 从 256 个符号频次构造 DHT 用的码长表与符号表。无符号时退化为仅 EOB 的合法表。
    /// 合并深度超过 32（退化频率分布）返回 false，调用方回退标准表。
    /// </summary>
    public static bool TryBuild(long[] frequencies, out byte[] counts, out byte[] values)
    {
        Span<long> freq = stackalloc long[257];
        for (var i = 0; i < 256; i++) freq[i] = frequencies[i] > 0 ? frequencies[i] : 0;

        // 伪符号 257 频率置 1：保证没有全 1 码字（JPEG 要求）。
        freq[256] = 1;
        Span<int> codesize = stackalloc int[257];
        Span<int> others = stackalloc int[257];
        others.Fill(-1);

        while (true)
        {
            // 找两个最小频率（经典 O(n²)，n=257 可接受）。
            var c1 = -1;
            long v1 = long.MaxValue;
            for (var i = 0; i <= 256; i++)
            {
                if (freq[i] != 0 && freq[i] <= v1)
                {
                    v1 = freq[i];
                    c1 = i;
                }
            }

            var c2 = -1;
            long v2 = long.MaxValue;
            for (var i = 0; i <= 256; i++)
            {
                if (freq[i] != 0 && freq[i] <= v2 && i != c1)
                {
                    v2 = freq[i];
                    c2 = i;
                }
            }

            if (c2 < 0) break;

            freq[c1] += freq[c2];
            freq[c2] = 0;
            codesize[c1]++;
            while (others[c1] >= 0)
            {
                c1 = others[c1];
                codesize[c1]++;
            }

            others[c1] = c2;
            codesize[c2]++;
            while (others[c2] >= 0)
            {
                c2 = others[c2];
                codesize[c2]++;
            }
        }

        Span<int> bits = stackalloc int[33];
        for (var i = 0; i <= 256; i++)
        {
            if (codesize[i] > 0)
            {
                // 审计修复（2026-12-14）：退化频率分布下合并深度可超过 32，曾直接索引
                // 33 项数组抛越界。超深不钳制（钳制可能破坏 Kraft 合法性），直接回退标准表。
                if (codesize[i] > 32)
                {
                    counts = [];
                    values = [];
                    return false;
                }

                bits[codesize[i]]++;
            }
        }

        // 限制码长 ≤ 16（Annex K.2）：把超长码逐级上移。
        for (var i = 32; i > 16; i--)
        {
            while (bits[i] > 0)
            {
                var j = i - 2;
                while (bits[j] == 0) j--;
                bits[i] -= 2;
                bits[i - 1]++;
                bits[j + 1] += 2;
                bits[j]--;
            }
        }

        // 去掉伪符号占用的一个码位。
        var last = 16;
        while (bits[last] == 0) last--;
        bits[last]--;

        var builtCounts = new byte[16];
        for (var i = 1; i <= 16; i++) builtCounts[i - 1] = (byte)bits[i];

        var builtValues = new List<byte>(256);
        for (var length = 1; length <= 16; length++)
        {
            for (var symbol = 0; symbol < 256; symbol++)
            {
                if (codesize[symbol] == length) builtValues.Add((byte)symbol);
            }
        }

        // 极端情形：无任何符号时给一个 EOB（0）占位，保证表非空。
        if (builtValues.Count == 0)
        {
            builtCounts[0] = 1;
            builtValues.Add(0);
        }

        counts = builtCounts;
        values = builtValues.ToArray();
        return true;
    }
}
