// JPEG 按内容优化的 Huffman 表（ADR-035，IR-13）：第一遍只统计符号频次，第二遍用新表编码。
// 统计遍复用主循环的块生成与 EncodeBlock（countOnly），不写位流。
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegEncoder
{
    /// <summary>四张 DHT 的码长表与符号表；<see cref="Standard"/> 为 T.81 Annex K 标准表。</summary>
    private readonly record struct HuffmanTableSet(
        byte[] DcLuminanceCounts,
        byte[] DcLuminanceValues,
        byte[] AcLuminanceCounts,
        byte[] AcLuminanceValues,
        byte[] DcChrominanceCounts,
        byte[] DcChrominanceValues,
        byte[] AcChrominanceCounts,
        byte[] AcChrominanceValues)
    {
        public static HuffmanTableSet Standard => new(
            StandardDcLuminanceCounts,
            StandardDcLuminanceValues,
            StandardAcLuminanceCounts,
            StandardAcLuminanceValues,
            StandardDcChrominanceCounts,
            StandardDcChrominanceValues,
            StandardAcChrominanceCounts,
            StandardAcChrominanceValues);
    }

    private static HuffmanTableSet CountAndOptimize(
        ReadOnlySpan<byte> rgba,
        int stride,
        int width,
        int height,
        bool gray,
        int hMax,
        int vMax,
        byte[] luminanceQuant,
        byte[] chrominanceQuant,
        out byte[] yCache,
        out byte[]? cbCache,
        out byte[]? crCache)
    {
        var dcLuminance = new long[256];
        var acLuminance = new long[256];
        var dcChrominance = new long[256];
        var acChrominance = new long[256];

        var standard = HuffmanTableSet.Standard;
        var dcLuminanceTable = HuffmanEncodeTable.Build(standard.DcLuminanceCounts, standard.DcLuminanceValues);
        var acLuminanceTable = HuffmanEncodeTable.Build(standard.AcLuminanceCounts, standard.AcLuminanceValues);
        var dcChrominanceTable = gray ? dcLuminanceTable : HuffmanEncodeTable.Build(standard.DcChrominanceCounts, standard.DcChrominanceValues);
        var acChrominanceTable = gray ? acLuminanceTable : HuffmanEncodeTable.Build(standard.AcChrominanceCounts, standard.AcChrominanceValues);

        var mcuWidth = hMax * 8;
        var mcuHeight = vMax * 8;
        var mcuColumns = (width + mcuWidth - 1) / mcuWidth;
        var mcuRows = (height + mcuHeight - 1) / mcuHeight;

        // P1-1（2026-12-14）：统计遍缓存量化后系数，发射遍直接回放，省掉第二遍采样 + FDCT + 量化。
        // 1080p 4:2:0 缓存约 12.5 MB（Y 8.4 + Cb/Cr 各 2.1），仅优化档（非默认）分配；
        // 走 BufferPool 分级池（ArrayPool.Shared 对超过 1 MB 的块不复用，每轮会新分配）。
        var yBlocksPerMcu = gray ? 1 : hMax * vMax;
        var yBlockCount = mcuColumns * mcuRows * yBlocksPerMcu;
        yCache = BufferPool.Rent(yBlockCount * 64 * sizeof(short));
        cbCache = gray ? null : BufferPool.Rent(mcuColumns * mcuRows * 64 * sizeof(short));
        crCache = gray ? null : BufferPool.Rent(mcuColumns * mcuRows * 64 * sizeof(short));
        var yCacheIndex = 0;
        var cCacheIndex = 0;

        var yBlock = new int[64];
        var cbBlock = new int[64];
        var crBlock = new int[64];
        var scratch = new int[128];
        var dcPredictors = new int[gray ? 1 : 3];
        var writer = new JpegBitWriter(default, 0);

        for (var mcuRow = 0; mcuRow < mcuRows; mcuRow++)
        {
            for (var mcuX = 0; mcuX < mcuColumns; mcuX++)
            {
                if (gray)
                {
                    EncodeLuminanceBlock(rgba, stride, width, height, mcuX * 8, mcuRow * 8, yBlock, luminanceQuant, scratch);
                    StoreBlock(yBlock, yCache, yCacheIndex++);
                    EncodeBlock(ref writer, yBlock, dcLuminanceTable, acLuminanceTable, ref dcPredictors[0], dcLuminance, acLuminance, countOnly: true);
                    continue;
                }

                if (hMax == 1 && vMax == 1
                    && mcuX * 8 + 8 <= width && mcuRow * 8 + 8 <= height
                    && TryEncodeMcu444Triple(rgba, stride, mcuX * 8, mcuRow * 8, yBlock, cbBlock, crBlock, luminanceQuant, chrominanceQuant, scratch))
                {
                    StoreBlock(yBlock, yCache, yCacheIndex++);
                    StoreBlock(cbBlock, cbCache!, cCacheIndex);
                    StoreBlock(crBlock, crCache!, cCacheIndex++);
                    EncodeBlock(ref writer, yBlock, dcLuminanceTable, acLuminanceTable, ref dcPredictors[0], dcLuminance, acLuminance, countOnly: true);
                    EncodeBlock(ref writer, cbBlock, dcChrominanceTable, acChrominanceTable, ref dcPredictors[1], dcChrominance, acChrominance, countOnly: true);
                    EncodeBlock(ref writer, crBlock, dcChrominanceTable, acChrominanceTable, ref dcPredictors[2], dcChrominance, acChrominance, countOnly: true);
                    continue;
                }

                for (var by = 0; by < vMax; by++)
                {
                    for (var bx = 0; bx < hMax; bx++)
                    {
                        EncodeLuminanceBlock(rgba, stride, width, height, mcuX * mcuWidth + bx * 8, mcuRow * mcuHeight + by * 8, yBlock, luminanceQuant, scratch);
                        StoreBlock(yBlock, yCache, yCacheIndex++);
                        EncodeBlock(ref writer, yBlock, dcLuminanceTable, acLuminanceTable, ref dcPredictors[0], dcLuminance, acLuminance, countOnly: true);
                    }
                }

                if ((hMax != 2 || vMax != 2 ||
                    !TryEncodeChromaPair(rgba, stride, width, height, mcuX * mcuWidth, mcuRow * mcuHeight, cbBlock, crBlock, chrominanceQuant, scratch))
                    && (hMax != 1 || vMax != 1 ||
                        !TryEncodeChromaPair444(rgba, stride, width, height, mcuX * mcuWidth, mcuRow * mcuHeight, cbBlock, crBlock, chrominanceQuant, scratch)))
                {
                    EncodeChromaBlock(rgba, stride, width, height, mcuX * mcuWidth, mcuRow * mcuHeight, hMax, vMax, chroma: 0, cbBlock, chrominanceQuant, scratch);
                    EncodeChromaBlock(rgba, stride, width, height, mcuX * mcuWidth, mcuRow * mcuHeight, hMax, vMax, chroma: 1, crBlock, chrominanceQuant, scratch);
                }

                StoreBlock(cbBlock, cbCache!, cCacheIndex);
                StoreBlock(crBlock, crCache!, cCacheIndex++);
                EncodeBlock(ref writer, cbBlock, dcChrominanceTable, acChrominanceTable, ref dcPredictors[1], dcChrominance, acChrominance, countOnly: true);
                EncodeBlock(ref writer, crBlock, dcChrominanceTable, acChrominanceTable, ref dcPredictors[2], dcChrominance, acChrominance, countOnly: true);
            }
        }

        // 审计修复（2026-12-14）：退化频率分布下合并深度可超过 32，超界表不保证 Kraft 合法。
        // 任一张构建失败即整组回退标准表（罕见路径，产物仍合法）。
        if (!JpegHuffmanOptimizer.TryBuild(dcLuminance, out var dcLuminanceCounts, out var dcLuminanceValues) ||
            !JpegHuffmanOptimizer.TryBuild(acLuminance, out var acLuminanceCounts, out var acLuminanceValues))
        {
            return HuffmanTableSet.Standard;
        }

        (byte[] Counts, byte[] Values) dcChrominancePair, acChrominancePair;
        if (gray)
        {
            dcChrominancePair = (dcLuminanceCounts, dcLuminanceValues);
            acChrominancePair = (acLuminanceCounts, acLuminanceValues);
        }
        else
        {
            if (!JpegHuffmanOptimizer.TryBuild(dcChrominance, out var dcChrominanceCounts, out var dcChrominanceValues) ||
                !JpegHuffmanOptimizer.TryBuild(acChrominance, out var acChrominanceCounts, out var acChrominanceValues))
            {
                return HuffmanTableSet.Standard;
            }

            dcChrominancePair = (dcChrominanceCounts, dcChrominanceValues);
            acChrominancePair = (acChrominanceCounts, acChrominanceValues);
        }

        return new HuffmanTableSet(
            dcLuminanceCounts, dcLuminanceValues,
            acLuminanceCounts, acLuminanceValues,
            dcChrominancePair.Counts, dcChrominancePair.Values,
            acChrominancePair.Counts, acChrominancePair.Values);
    }

    /// <summary>把量化后系数块写入缓存（int → short；量化值域在 ±2047 内，short 足够）。</summary>
    private static void StoreBlock(int[] block, byte[] cache, int blockIndex)
    {
        var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(cache.AsSpan());
        var offset = blockIndex * 64;
        for (var i = 0; i < 64; i++) span[offset + i] = (short)block[i];
    }

    /// <summary>从缓存回放一个系数块（short → int）。</summary>
    private static void LoadBlock(byte[] cache, int blockIndex, int[] block)
    {
        var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(cache.AsSpan());
        var offset = blockIndex * 64;
        for (var i = 0; i < 64; i++) block[i] = span[offset + i];
    }
}
