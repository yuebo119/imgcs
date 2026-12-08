// VP8L 编码主循环：调色板打包或空间预测残差，LZ77 指令流生成，频次统计与位流写出。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lEncoder
{
    private static bool EncodeCore(ReadOnlySpan<byte> rgba, int width, int height, int stride, (uint[] Pixels, bool AlphaUsed, Dictionary<uint, int> ColorToIndex, List<uint> Palette, byte[] Indices)? prepared, Span<byte> destination, bool useMatch, int step, out int bytesWritten, out EncodeError error, out bool usedPredictor, out int[]? selectedModes, int[]? perBlockHint, EncodeScratch? scratch = null, int candidateSet = 0)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        usedPredictor = false;
        selectedModes = null;
        var phaseStamp = ProfilePhase ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

        if (width is < 1 or > 16384 || height is < 1 or > 16384)
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        var allocStart = AllocNow();
        var preparedPixels = prepared ?? PreparePixels(rgba, width, height, stride, scratch);
        AllocMark("prepare(inner)", ref allocStart);
        var pixels = preparedPixels.Pixels;
        var alphaUsed = preparedPixels.AlphaUsed;
        var colorToIndex = preparedPixels.ColorToIndex;
        var palette = preparedPixels.Palette;

        uint[] mainPixels;
        int mainWidth;
        List<uint>? paletteDeltas = null;
        List<uint>? predictorModes = null;
        const int predictorBits = 4;
        if (palette.Count <= 256)
        {
            var tableSize = palette.Count;
            var widthBits = tableSize <= 2 ? 3 : tableSize <= 4 ? 2 : tableSize <= 16 ? 1 : 0;
            var bundle = 1 << widthBits;
            var bitsPerIndex = 8 >> widthBits;
            mainWidth = (width + bundle - 1) / bundle;
            mainPixels = new uint[mainWidth * height];
            if (IndexPrebuildEnabled)
            {
                // T-F09：索引已在 PreparePixels 建表时写好，这里只做打包，无字典查找与除取模。
                // 按 bundle 分四条循环；行尾不足一个 bundle 时逐像素补齐。
                var indices = preparedPixels.Indices;
                for (var y = 0; y < height; y++)
                {
                    var src = indices.AsSpan(y * width, width);
                    var dst = mainPixels.AsSpan(y * mainWidth, mainWidth);
                    var px = 0;
                    switch (bundle)
                    {
                        case 1:
                            for (; px < width; px++) dst[px] = (uint)(src[px] << 8);
                            break;

                        case 2:
                            for (; px + 1 < width; px += 2) dst[px >> 1] |= (uint)(src[px] << 8 | src[px + 1] << 12);
                            break;

                        case 4:
                            for (; px + 3 < width; px += 4)
                            {
                                dst[px >> 2] |= (uint)(src[px] << 8 | src[px + 1] << 10 | src[px + 2] << 12 | src[px + 3] << 14);
                            }

                            break;

                        default:
                            for (; px + 7 < width; px += 8)
                            {
                                dst[px >> 3] |= (uint)(src[px] << 8 | src[px + 1] << 9 | src[px + 2] << 10 | src[px + 3] << 11 |
                                                       src[px + 4] << 12 | src[px + 5] << 13 | src[px + 6] << 14 | src[px + 7] << 15);
                            }

                            break;
                    }

                    for (; px < width; px++)
                    {
                        dst[px >> widthBits] |= (uint)(src[px] << (8 + (px & (bundle - 1)) * bitsPerIndex));
                    }
                }
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    for (var px = 0; px < width; px++)
                    {
                        var index = colorToIndex[pixels[y * width + px]];
                        var packedX = px / bundle;
                        var shift = (px % bundle) * bitsPerIndex;
                        mainPixels[y * mainWidth + packedX] |= (uint)(index << (8 + shift));
                    }
                }
            }

            // 调色板子图按增量存储（解码侧做前缀和）
            paletteDeltas = new List<uint>(tableSize);
            var previous = 0u;
            foreach (var color in palette)
            {
                paletteDeltas.Add(SubtractPixels(color, previous));
                previous = color;
            }
        }
        else
        {
            // >256 色：应用空间预测变换（残差 = 原图 − 预测，逐 16×16 块按搜索形态选模式）
            uint[]? residualBuffer = null;
            if (scratch is not null)
            {
                // 残差缓冲的长度参与输出语义（mainPixels.Length 驱动 LZ77 扫描范围），
                // 不是纯容量缓冲：只有长度精确相等才能复用。判定基准是当前图像素数
                // width*height——scratch.Pixels 本身按「≥」复用（其长度可能是旧图尺寸），
                // 用 pixels.Length 作基准会把旧图残留当当前图数据扫入指令流，小图产物
                // 暴涨越过 BitWriter 缓冲（锁定测试 RoundTrip_SmallAfterLarge_ScratchResidualNotReusedAcrossSizes）。
                var pixelCount = width * height;
                residualBuffer = scratch.Residual is { } cachedResidual && cachedResidual.Length == pixelCount
                    ? cachedResidual
                    : scratch.Residual = new uint[pixelCount];
            }
            mainPixels = BuildPredictorResidual(pixels, width, height, predictorBits, useMatch, step, perBlockHint, out predictorModes, residualBuffer, scratch?.PredictorModes, candidateSet);
            if (ProfilePhase) { LastPhaseSplit.SelectMs += PhaseTick(phaseStamp); phaseStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
            mainWidth = width;
            usedPredictor = true;
            if (scratch is not null)
            {
                selectedModes = scratch.SelectedModes is { } cachedModes && cachedModes.Length >= predictorModes.Count
                    ? cachedModes
                    : scratch.SelectedModes = new int[predictorModes.Count];
            }
            else
            {
                selectedModes = new int[predictorModes.Count];
            }

            for (var i = 0; i < predictorModes.Count; i++)
            {
                var mode = (int)(predictorModes[i] >> 8) & 0xFF;
                selectedModes[i] = mode;
                if (LastPredictorModeGrid is not null && i < LastPredictorModeGrid.Length) LastPredictorModeGrid[i] = mode;
            }
        }

        // 距离 1 的行程匹配：先扫一遍产出「字面量/回溯」指令流，再按指令流建频次
        AllocMark("main-pixels", ref allocStart);
        List<int> instructions;
        if (scratch is null) instructions = new List<int>();
        else instructions = scratch.Instructions ??= new List<int>();
        instructions.Clear(); // 每条 4 项（类型 4 占 8 项）：0=字面量、1=回溯距离 1、2=回溯距离 width、4=回溯任意距离
        var position = 0;
        int[] hashHead = scratch is null
            ? new int[1 << 18] // 4 像素前缀 → 最近位置
            : scratch.HashHead ??= new int[1 << 18];
        Array.Fill(hashHead, -1);
        var specialDistances = Vp8lDistance.BuildLookup(mainWidth); // 坐标码倒排表（解码端按同一宽度映射）
        AllocMark("hash-init", ref allocStart);
        while (position < mainPixels.Length)
        {
            var current = mainPixels[position];
            var run = 1;
            while (position + run < mainPixels.Length && mainPixels[position + run] == current && run < 4096) run++;

            // 上一行同列的回溯（distance = mainWidth，距离码 1 = DistanceMap[0] 的 (0,1)）：
            // 渐变与 UI 类语料跨行高度相似，这一路匹配比距离 1 的行程更省。
            // 注意行宽必须用打包域的 mainWidth（palette 路径下小于原始 width）
            var widthMatch = 0;
            if (position >= mainWidth && mainPixels[position - mainWidth] == current)
            {
                widthMatch = 1;
                while (position + widthMatch < mainPixels.Length && widthMatch < 4096 &&
                       mainPixels[position + widthMatch - mainWidth] == mainPixels[position + widthMatch])
                {
                    widthMatch++;
                }
            }

            // 哈希近距匹配：每个前缀只保留最近位置，直接比较一次。
            var hashMatch = 0;
            var hashDistance = 0;
            if (position + 3 < mainPixels.Length)
            {
                var hash = Hash4(mainPixels[position], mainPixels[position + 1], mainPixels[position + 2], mainPixels[position + 3]);
                var candidate = hashHead[hash];
                hashHead[hash] = position;
                var limit = Math.Min(4096, mainPixels.Length - position);
                // 线性距离码最多表示 1,048,456；超远候选无法安全编码。
                if (candidate >= 0 && candidate < position && position - candidate <= 1_048_456)
                {
                    var length = 0;
                    while (length < limit && mainPixels[candidate + length] == mainPixels[position + length]) length++;
                    hashMatch = length;
                    hashDistance = position - candidate;
                }
            }

            // 通用距离多付出约 10 位额外位，长度需比 width 匹配长 4 以上才划算
            if (hashMatch >= 3 && hashMatch >= widthMatch + 4)
            {
                AppendMatchDistance(instructions, hashMatch, hashDistance, specialDistances);
                position += hashMatch;
                continue;
            }

            if (widthMatch >= 3 && widthMatch >= run)
            {
                AppendMatch(instructions, widthMatch, previousRow: true);
                position += widthMatch;
                continue;
            }

            // 距离 1 的回溯复制的是「前一像素」：只有前一像素等于 current 时才能直接回溯，
            // 否则必须先把首像素写成字面量，再对剩余重复像素回溯（复制刚写出的字面量）。
            if (run >= 2 && position > 0 && mainPixels[position - 1] == current)
            {
                AppendMatch(instructions, run, previousRow: false);
                position += run;
                continue;
            }

            instructions.Add(0);
            instructions.Add((int)current);
            instructions.Add(0);
            instructions.Add(0);
            position++;

            var remaining = run - 1;
            while (remaining >= 2)
            {
                var chunk = Math.Min(remaining, 4096);
                AppendMatch(instructions, chunk, previousRow: false);
                position += chunk;
                remaining -= chunk;
            }

            if (remaining == 1)
            {
                instructions.Add(0);
                instructions.Add((int)current);
                instructions.Add(0);
                instructions.Add(0);
                position++;
            }
        }

        // 指令构成统计（诊断用，见 --kernel webp-stat）
        if (!FusedScan)
        {
            AllocMark("instr-scan", ref allocStart);
            var l = 0; var rn = 0; var w = 0; var h = 0;
            for (var si = 0; si < instructions.Count; si += instructions[si] == 4 ? 8 : 4)
            {
                switch (instructions[si]) { case 0: l++; break; case 1: rn++; break; case 2: w++; break; default: h++; break; }
            }

            LastStats = (l, rn, w, h);
        }

        // 五个字母表的频次与指令构成统计合并为一次遍历（原为两遍：instr-scan 与 freqs 分离，
        // 同一份 instructions 走两遍；106 万条指令的遍历不是小账）
        // G（含长度码）、R、B、A、距离
        if (ProfilePhase) { LastPhaseSplit.MatchMs += PhaseTick(phaseStamp); phaseStamp = System.Diagnostics.Stopwatch.GetTimestamp(); LastInstructionCount = (instructions.Count, mainPixels.Length); }
        var greenFreq = new int[256 + 24];
        var redFreq = new int[256];
        var blueFreq = new int[256];
        var alphaFreq = new int[256];
        var distanceFreq = new int[40];
        var literalCount = 0;
        var runCount = 0;
        var widthCount = 0;
        var hashCount = 0;
        for (var i = 0; i < instructions.Count; i += instructions[i] == 4 ? 8 : 4)
        {
            switch (instructions[i])
            {
                case 0:
                {
                    if (FusedScan) literalCount++;
                    var pixel = (uint)instructions[i + 1];
                    greenFreq[(int)((pixel >> 8) & 0xFF)]++;
                    redFreq[(int)((pixel >> 16) & 0xFF)]++;
                    blueFreq[(int)(pixel & 0xFF)]++;
                    alphaFreq[(int)(pixel >> 24)]++;
                    break;
                }
                case 1:
                {
                    if (FusedScan) runCount++;
                    greenFreq[256 + instructions[i + 1]]++;
                    distanceFreq[13]++; // 距离码 121（prefix 13，5 额外位，extra=24）
                    break;
                }
                case 2:
                {
                    if (FusedScan) widthCount++;
                    greenFreq[256 + instructions[i + 1]]++;
                    distanceFreq[0]++; // 距离码 1（prefix 0，无额外位）→ DistanceMap[0] 的 (0,1) → distance = width
                    break;
                }
                default:
                {
                    if (FusedScan) hashCount++;
                    greenFreq[256 + instructions[i + 1]]++;
                    distanceFreq[instructions[i + 4]]++; // 线性距离码 d+120 的 prefix 码
                    break;
                }
            }
        }

        if (FusedScan) LastStats = (literalCount, runCount, widthCount, hashCount);

        AllocMark("freqs", ref allocStart);
        var greenCode = CodeTable.Build(greenFreq, 15, scratch?.Huffman);
        var redCode = CodeTable.Build(redFreq, 15, scratch?.Huffman);
        var blueFreq2 = blueFreq;
        var blueCode = CodeTable.Build(blueFreq2, 15, scratch?.Huffman);
        var alphaCode = CodeTable.Build(alphaFreq, 15, scratch?.Huffman);
        var distanceCode = CodeTable.Build(distanceFreq, 15, scratch?.Huffman);
        AllocMark("code-tables", ref allocStart);

        var writer = new BitWriter(BufferPool.Rent(width * height * 6 + 1024));
        AllocMark("writer", ref allocStart);
        try
        {
            writer.WriteBits(0x2F, 8);
            writer.WriteBits(width - 1, 14);
            writer.WriteBits(height - 1, 14);
            writer.WriteBits(alphaUsed ? 1 : 0, 1);
            writer.WriteBits(0, 3);

            if (predictorModes is not null)
            {
                // 空间预测变换：类型 0（2 位）、块大小 log2 减 2（3 位）、模式子图（无头部完整图像流）
                writer.WriteBits(1, 1);
                writer.WriteBits(0, 2);
                writer.WriteBits(predictorBits - 2, 3);
                WriteSubImage(writer, predictorModes, scratch?.Huffman);
                writer.WriteBits(0, 1); // 变换列表终止位
            }
            else if (paletteDeltas is not null)
            {
                // 颜色索引变换：类型 3（2 位）、表长（8 位）、调色板子图（无头部的完整图像流）
                writer.WriteBits(1, 1);
                writer.WriteBits(3, 2);
                writer.WriteBits(paletteDeltas.Count - 1, 8);
                WriteSubImage(writer, paletteDeltas, scratch?.Huffman);
                writer.WriteBits(0, 1); // 变换列表终止位（解码器的变换循环在此退出）
            }
            else
            {
                writer.WriteBits(0, 1); // 无变换
            }

            AllocMark("subimage", ref allocStart);
            writer.WriteBits(0, 1); // 无颜色缓存
            writer.WriteBits(0, 1); // 单前缀组

            WriteCode(writer, greenCode, 256 + 24, scratch?.Huffman);
            WriteCode(writer, redCode, 256, scratch?.Huffman);
            WriteCode(writer, blueCode, 256, scratch?.Huffman);
            WriteCode(writer, alphaCode, 256, scratch?.Huffman);
            WriteCode(writer, distanceCode, 40, scratch?.Huffman);
            AllocMark("codewrite", ref allocStart);

            for (var i = 0; i < instructions.Count; i += instructions[i] == 4 ? 8 : 4)
            {
                if (instructions[i] == 0)
                {
                    var pixel = (uint)instructions[i + 1];
                    greenCode.Write(writer, (int)((pixel >> 8) & 0xFF));
                    redCode.Write(writer, (int)((pixel >> 16) & 0xFF));
                    blueCode.Write(writer, (int)(pixel & 0xFF));
                    alphaCode.Write(writer, (int)(pixel >> 24));
                }
                else if (instructions[i] == 4)
                {
                    greenCode.Write(writer, 256 + instructions[i + 1]);
                    if (instructions[i + 2] > 0) writer.WriteBits(instructions[i + 3], instructions[i + 2]);
                    distanceCode.Write(writer, instructions[i + 4]);
                    if (instructions[i + 5] > 0) writer.WriteBits(instructions[i + 6], instructions[i + 5]);
                }
                else if (instructions[i] == 2)
                {
                    greenCode.Write(writer, 256 + instructions[i + 1]);
                    if (instructions[i + 2] > 0) writer.WriteBits(instructions[i + 3], instructions[i + 2]);
                    distanceCode.Write(writer, 0); // 距离码 1 → 上一行同列，无额外位
                }
                else
                {
                    greenCode.Write(writer, 256 + instructions[i + 1]);
                    if (instructions[i + 2] > 0) writer.WriteBits(instructions[i + 3], instructions[i + 2]);
                    distanceCode.Write(writer, 13); // 距离码 121 → 扫描序距离 1
                    writer.WriteBits(24, 5);        // 121 = 96 + 24 + 1
                }
            }

            writer.Flush();
            if (ProfilePhase) LastPhaseSplit.BitMs += PhaseTick(phaseStamp);
            AllocMark("flush", ref allocStart);
            var length = writer.Length;
            if (destination.Length < length)
            {
                bytesWritten = length;
                error = EncodeError.DestinationTooSmall;
                return false;
            }

            writer.Buffer.AsSpan(0, length).CopyTo(destination);
            bytesWritten = length;
            return true;
        }
        finally
        {
            BufferPool.Return(writer.Buffer);
        }
    }

    /// <summary>4 像素前缀哈希（18 位）。</summary>
    private static int Hash4(uint a, uint b, uint c, uint d) =>
        (int)(((a * 0x9E3779B1u) ^ (b * 0x85EBCA6Bu) ^ (c * 0xC2B2AE35u) ^ (d * 0x27D4EB2Fu)) >> 14) & ((1 << 18) - 1);

    /// <summary>长度或距离 → (prefix code, 额外位数, 额外位值)。VP8L 规范 5.2.2 前缀公式。
    /// 长度用 maxCode 24，距离用 40。</summary>
    private static (int Code, int ExtraBits, int ExtraValue) PrefixValue(int value, int maxCode)
    {
        if (value <= 4) return (value - 1, 0, 0);

        // 从 code=4 起找覆盖该值的区间：offset = (2+(c&1))<<((c-2)>>1)，区间宽 1<<extraBits
        for (var code = 4; code < maxCode; code++)
        {
            var extraBits = (code - 2) >> 1;
            var offset = (2 + (code & 1)) << extraBits;
            var range = 1 << extraBits;
            if (value <= offset + range) return (code, extraBits, value - offset - 1);
        }

        var lastCode = maxCode - 1;
        var lastBits = (lastCode - 2) >> 1;
        return (lastCode, lastBits, value - ((2 + (lastCode & 1)) << lastBits) - 1);
    }
}
