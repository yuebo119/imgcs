// 发射遍：只按 Vp8AnalysisRecords 写帧头与 token 分区，不做预测/变换/IDCT。
namespace ImgCs.Codecs.Webp.Vp8;

internal static partial class Vp8Encoder
{
    private static bool EmitPass(
        Vp8AnalysisRecords records,
        int width,
        int height,
        int quantizer,
        byte[] coeffProbs,
        byte[] headerBytes,
        byte[] tokenBytes,
        out int headerLength,
        out int tokenLength,
        out EncodeError error)
    {
        headerLength = 0;
        tokenLength = 0;
        error = EncodeError.None;

        var mbColumns = (width + 15) >> 4;
        const int segmentDelta = 8;
        var header = new Vp8RangeEncoder(headerBytes, 0);
        var tokens = new Vp8RangeEncoder(tokenBytes, 0);
        WriteHeader(header, quantizer, segmentDelta, coeffProbs);

        var aboveBModes = new byte[mbColumns * 4];
        var leftBModes = new byte[4];
        Span<byte> bModeRow = stackalloc byte[16];

        for (var mbIndex = 0; mbIndex < records.MbCount; mbIndex++)
        {
            var segment = records.MbMetaByte(mbIndex, 0);
            var yMode = records.MbMetaByte(mbIndex, 1);
            var uvMode = records.MbMetaByte(mbIndex, 2);
            var mbColumn = mbIndex % mbColumns;
            if (mbColumn == 0)
            {
                leftBModes.AsSpan().Clear();
            }

            header.WriteTree(Vp8Tables.SegmentTree, records.SegmentProbs, segment);
            header.WriteTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb, yMode);

            if (yMode != 4)
            {
                var i16BMode = yMode switch { 0 => 0, 1 => 2, 2 => 3, _ => 1 };
                leftBModes.AsSpan().Fill((byte)i16BMode);
                for (var i = 0; i < 4; i++)
                {
                    aboveBModes[mbColumn * 4 + i] = (byte)i16BMode;
                }
            }
            else
            {
                records.BModeRow(mbIndex).CopyTo(bModeRow);
                for (var b = 0; b < 16; b++)
                {
                    var aboveMode = b >= 4 ? bModeRow[b - 4] : aboveBModes[mbColumn * 4 + (b & 3)];
                    var leftMode = b % 4 == 0 ? leftBModes[b >> 2] : bModeRow[b - 1];
                    header.WriteTree(
                        Vp8Tables.BModeTree,
                        Vp8Tables.KfBModeProb.AsSpan((aboveMode * 10 + leftMode) * 9, 9),
                        bModeRow[b]);
                }

                for (var b = 0; b < 16; b++)
                {
                    aboveBModes[mbColumn * 4 + (b & 3)] = bModeRow[b];
                    leftBModes[b >> 2] = bModeRow[b];
                }
            }

            var startBlock = records.StartBlock(mbIndex);
            var endBlock = mbIndex + 1 < records.MbCount ? records.StartBlock(mbIndex + 1) : records.BlockCount;
            for (var block = startBlock; block < endBlock; block++)
            {
                records.BlockMeta(block, out var plane, out var firstCoefficient, out var context, out var hasNonZero);
                WriteBlock(tokens, plane, firstCoefficient, context, records.Block(block), hasNonZero, coeffProbs, null);
            }

            header.WriteTree(Vp8Tables.UvModeTree, Vp8Tables.KfUvModeProb, uvMode);
        }

        headerLength = header.Flush();
        tokenLength = tokens.Flush();
        if (header.Overflowed || tokens.Overflowed)
        {
            error = EncodeError.DestinationTooSmall;
            return false;
        }

        return true;
    }
}
