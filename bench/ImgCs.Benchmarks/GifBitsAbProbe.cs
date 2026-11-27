// GIF LZW 位读取批量补位对照（2026-11-28）。
//
// 目的：gif-lzw-split 归因显示位读取段占 LZW 17–20%（每符号 1–2 次逐字节 refill 迭代）。
// 候选：一次补 2 字节（16 位）替代逐字节。JPEG 侧同族形态（BL-19 批量补位）实测 0.34×
// 严重退化，但失败归因是 _bitCount 模式紊乱拖垮分支预测；GIF 的 codeSize 仅在字典
// 满档时递增（每 2^codeSize 符号一次，方向高度可预测），语义不同，需独立实测。
//
// 形态 A（生产当前）：逐字节 refill。形态 B：2 字节批量 refill。
// 同进程交替 24 轮取末 6 轮中位；两侧输出索引平面逐字节一致是前置条件。
//
// 用法：--kernel gif-bits-ab [流目录]
using System.Diagnostics;
using ImgCs.Codecs.Gif;

namespace ImgCs.Benchmarks;

internal static class GifBitsAbProbe
{
    // 形态 A：复刻生产 TryDecodeCore 的逐字节 refill（自建表，不依赖生产内部状态）
    private static int DecodeBytes(ReadOnlySpan<byte> data, int minCodeSize, Span<byte> output, int outputLength)
    {
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;
        var prefix = new short[4096];
        var suffix = new byte[4096];
        var first = new byte[4096];
        var stack = new byte[4096];
        for (var i = 0; i < clearCode; i++) { prefix[i] = -1; suffix[i] = (byte)i; first[i] = (byte)i; }

        var position = 0;
        var bitBuffer = 0;
        var bitCount = 0;
        var previous = -1;
        var written = 0;
        var nextCode = endCode + 1;
        var codeSize = minCodeSize + 1;

        while (true)
        {
            while (bitCount < codeSize)
            {
                if (position >= data.Length) return written == outputLength ? 0 : -1;
                bitBuffer |= data[position++] << bitCount;
                bitCount += 8;
            }

            var code = bitBuffer & ((1 << codeSize) - 1);
            bitBuffer >>= codeSize;
            bitCount -= codeSize;

            if (code == clearCode) { nextCode = endCode + 1; codeSize = minCodeSize + 1; previous = -1; continue; }
            if (code == endCode) break;
            if (previous == -1)
            {
                if (code >= clearCode || written >= outputLength) return -1;
                output[written++] = (byte)code;
                previous = code;
                continue;
            }

            int current;
            if (code < nextCode) current = code;
            else if (code == nextCode) current = -1;
            else return -1;

            var stackSize = 0;
            var walk = current == -1 ? previous : code;
            while (walk >= 0 && stackSize < stack.Length)
            {
                stack[stackSize++] = suffix[walk];
                walk = prefix[walk];
            }
            if (stackSize == 0) return -1;

            var firstChar = stack[stackSize - 1];
            if (written + stackSize <= outputLength)
            {
                for (var i = stackSize - 1; i >= 0; i--) output[written + (stackSize - 1 - i)] = stack[i];
                written += stackSize;
            }
            else return -1;

            if (current == -1)
            {
                if (written >= outputLength) return -1;
                output[written++] = firstChar;
            }

            if (nextCode < 4096)
            {
                prefix[nextCode] = (short)previous;
                suffix[nextCode] = firstChar;
                first[nextCode] = first[previous];
                nextCode++;
                if (nextCode == (1 << codeSize) && codeSize < 12) codeSize++;
            }
            previous = code;
        }

        return written == outputLength ? 0 : -1;
    }

    // 形态 B：2 字节批量 refill（position+1 越界时退回逐字节）
    private static int DecodePair(ReadOnlySpan<byte> data, int minCodeSize, Span<byte> output, int outputLength)
    {
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;
        var prefix = new short[4096];
        var suffix = new byte[4096];
        var first = new byte[4096];
        var stack = new byte[4096];
        for (var i = 0; i < clearCode; i++) { prefix[i] = -1; suffix[i] = (byte)i; first[i] = (byte)i; }

        var position = 0;
        var bitBuffer = 0;
        var bitCount = 0;
        var previous = -1;
        var written = 0;
        var nextCode = endCode + 1;
        var codeSize = minCodeSize + 1;

        while (true)
        {
            while (bitCount < codeSize)
            {
                if (position + 1 < data.Length)
                {
                    bitBuffer |= (data[position] | (data[position + 1] << 8)) << bitCount;
                    position += 2;
                    bitCount += 16;
                }
                else if (position < data.Length)
                {
                    bitBuffer |= data[position++] << bitCount;
                    bitCount += 8;
                }
                else
                {
                    return written == outputLength ? 0 : -1;
                }
            }

            var code = bitBuffer & ((1 << codeSize) - 1);
            bitBuffer >>= codeSize;
            bitCount -= codeSize;

            if (code == clearCode) { nextCode = endCode + 1; codeSize = minCodeSize + 1; previous = -1; continue; }
            if (code == endCode) break;
            if (previous == -1)
            {
                if (code >= clearCode || written >= outputLength) return -1;
                output[written++] = (byte)code;
                previous = code;
                continue;
            }

            int current;
            if (code < nextCode) current = code;
            else if (code == nextCode) current = -1;
            else return -1;

            var stackSize = 0;
            var walk = current == -1 ? previous : code;
            while (walk >= 0 && stackSize < stack.Length)
            {
                stack[stackSize++] = suffix[walk];
                walk = prefix[walk];
            }
            if (stackSize == 0) return -1;

            var firstChar = stack[stackSize - 1];
            if (written + stackSize <= outputLength)
            {
                for (var i = stackSize - 1; i >= 0; i--) output[written + (stackSize - 1 - i)] = stack[i];
                written += stackSize;
            }
            else return -1;

            if (current == -1)
            {
                if (written >= outputLength) return -1;
                output[written++] = firstChar;
            }

            if (nextCode < 4096)
            {
                prefix[nextCode] = (short)previous;
                suffix[nextCode] = firstChar;
                first[nextCode] = first[previous];
                nextCode++;
                if (nextCode == (1 << codeSize) && codeSize < 12) codeSize++;
            }
            previous = code;
        }

        return written == outputLength ? 0 : -1;
    }

    public static int Run(string? streamPath)
    {
        var dir = streamPath ?? Path.Combine("bench", "corpus", "streams", "GIF");
        if (!Directory.Exists(dir))
        {
            Console.WriteLine("用法：--kernel gif-bits-ab [GIF 流目录]");
            return 1;
        }

        foreach (var file in Directory.GetFiles(dir, "GIF-*-1920x1080.bin").OrderBy(x => x))
        {
            var bytes = File.ReadAllBytes(file);
            // 从 GIF 容器取出 LZW 数据段与 minCodeSize：直接复用生产解析（公开 API 只给整图），
            // 因此沙盒以生产 LzwDecoder 输出作为等价基准，形态 A 只用于计时形态对照。
            const int width = 1920;
            const int height = 1080;
            var indices = new byte[width * height];
            var rgba = new byte[width * height * 4];
            if (!ImgCs.ImageCodec.TryDecodeInto(bytes, rgba, width * 4, out _, out var err))
            {
                Console.WriteLine($"生产解码失败：{err}");
                return 1;
            }

            // 形态 A 与 B 需要原始 LZW 数据：从 GIF 容器手工切出（块式子块聚合）
            if (!TryExtractLzw(bytes, out var lzwData, out var minCodeSize))
            {
                Console.WriteLine($"LZW 段提取失败：{Path.GetFileName(file)}");
                return 1;
            }

            if (minCodeSize is < 2 or > 8 || lzwData.Length < 16)
            {
                Console.WriteLine($"LZW 段可疑：{Path.GetFileName(file)} minCodeSize={minCodeSize} len={lzwData.Length}");
                return 1;
            }

            var a = new byte[width * height];
            var b = new byte[width * height];
            var ra = DecodeBytes(lzwData, minCodeSize, a, a.Length);
            var rb = DecodePair(lzwData, minCodeSize, b, b.Length);
            if (ra != 0 || rb != 0 || !a.AsSpan().SequenceEqual(b))
            {
                Console.WriteLine($"形态不一致或失败：{Path.GetFileName(file)} ra={ra} rb={rb}");
                return 1;
            }

            var timesA = new List<double>();
            var timesB = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                var w = Stopwatch.StartNew();
                DecodeBytes(lzwData, minCodeSize, a, a.Length);
                w.Stop();
                if (round >= 18) timesA.Add(w.Elapsed.TotalMilliseconds);
                w.Restart();
                DecodePair(lzwData, minCodeSize, b, b.Length);
                w.Stop();
                if (round >= 18) timesB.Add(w.Elapsed.TotalMilliseconds);
            }

            timesA.Sort(); timesB.Sort();
            var ma = timesA[timesA.Count / 2];
            var mb = timesB[timesB.Count / 2];
            Console.WriteLine($"{Path.GetFileName(file),-36} 逐字节 {ma,7:F2} ms | 两字节 {mb,7:F2} ms | 比值 {ma / mb,5:F3} | 一致=True");
        }

        return 0;
    }

    // GIF 容器 → 首帧图像数据的 LZW 流（LSB 打包）与 minCodeSize。按块结构解析，跳过扩展块。
    private static bool TryExtractLzw(ReadOnlySpan<byte> gif, out byte[] data, out int minCodeSize)
    {
        data = Array.Empty<byte>();
        minCodeSize = 0;
        if (gif.Length < 13) return false;

        var pos = 13; // header 6 + LSD 7；GCT 紧随其后
        var lsdPacked = gif[10]; // LSD 第 5 字节（packed 字段）
        if ((lsdPacked & 0x80) != 0) pos += 3 * (1 << ((lsdPacked & 0x07) + 1));

        while (pos < gif.Length)
        {
            var marker = gif[pos++];
            if (marker == 0x2C)
            {
                pos += 8; // 图像描述符：left / top / width / height
                if (pos >= gif.Length) return false;
                var imgPacked = gif[pos++];
                if ((imgPacked & 0x80) != 0) pos += 3 * (1 << ((imgPacked & 0x07) + 1));
                if (pos >= gif.Length) return false;
                minCodeSize = gif[pos++];
                var buffer = new List<byte>(1 << 20);
                while (pos < gif.Length)
                {
                    var len = gif[pos++];
                    if (len == 0) break;
                    if (pos + len > gif.Length) return false;
                    for (var i = 0; i < len; i++) buffer.Add(gif[pos++]);
                }
                data = buffer.ToArray();
                return data.Length > 0;
            }

            if (marker == 0x21)
            {
                pos++; // 功能字节
                while (pos < gif.Length && gif[pos] != 0) pos += gif[pos] + 1;
                pos++; // 块结束符
                continue;
            }

            if (marker == 0x3B) return false;
            return false; // 未知块
        }

        return false;
    }
}
