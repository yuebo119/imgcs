// VP8 帧解码：入口、宏块循环编排、宏块头与 B 模式概率。
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    public static bool TryDecode(ReadOnlySpan<byte> data, Span<byte> rgba, int stride, out int width, out int height, out DecodeError error)
    {
        width = 0;
        height = 0;
        error = DecodeError.None;
        if (data.Length < 10)
        {
            error = DecodeError.Truncated;
            return false;
        }

        if (!TryReadSize(data, out width, out height))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!ImageSizeLimits.IsValidAboveDefault(width, height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var payload = BufferPool.Rent(data.Length, out var payloadView);
        Vp8Decoder? decoder = null;
        try
        {
            data.CopyTo(payloadView);
            try
            {
                decoder = new Vp8Decoder(payload, 0, data.Length);
            }
            catch (InvalidDataException)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            width = decoder._width;
            height = decoder._height;
            if (stride < width * 4) { error = DecodeError.DestinationTooSmall; return false; }
            var required = (long)stride * (height - 1) + width * 4L;
            if (rgba.Length < required) { error = DecodeError.DestinationTooSmall; return false; }

            if (!decoder.DecodeFrame(payload)) { error = DecodeError.InvalidData; return false; }
            if (PhaseTrace)
            {
                var emitStart = System.Diagnostics.Stopwatch.GetTimestamp();
                decoder.EmitRgba(rgba, stride);
                var emitMs = (System.Diagnostics.Stopwatch.GetTimestamp() - emitStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                LastPhaseMs = (LastPhaseMs.HeaderMs, LastPhaseMs.CoeffMs, LastPhaseMs.ReconstructMs, emitMs);
            }
            else
            {
                decoder.EmitRgba(rgba, stride);
            }

            return true;
        }
        finally
        {
            decoder?.Dispose();
            BufferPool.Return(payload);
        }
    }

    private bool DecodeFrame(byte[] payload)
    {
        var headers = _headerDecoder;
        var tokens = new Vp8BoolDecoder[_partitionCount];
        for (var i = 0; i < _partitionCount; i++)
        {
            tokens[i] = new Vp8BoolDecoder(payload, _partitionOffsets[i], _partitionLengths[i]);
        }

        if (PhaseTrace && ProbeCapturePartitions)
        {
            ProbePartitions = new byte[_partitionCount][];
            for (var i = 0; i < _partitionCount; i++)
            {
                ProbePartitions[i] = payload.AsSpan(_partitionOffsets[i], _partitionLengths[i]).ToArray();
            }
        }

        long headerTicks = 0;
        long coeffTicks = 0;
        long reconstructTicks = 0;
        var trace = PhaseTrace;
        if (trace)
        {
            BlockBitLog.Clear();
            ProbeMbCoeffs.Clear();
            ProbeMbQuantizers.Clear();
            Array.Clear(TokenHistogram);
            Array.Clear(BlockTokenCountHistogram);
            Array.Clear(ContextHistogram);
            BlocksTotal = 0;
            BigTokenLog.Clear();
            MbBitsLog.Clear();
        }
        for (var mbRow = 0; mbRow < _mbRows; mbRow++)
        {
            Array.Clear(_leftYNonZero);
            Array.Clear(_leftUNonZero);
            Array.Clear(_leftVNonZero);
            Array.Clear(_leftBModes);
            _leftY2NonZero = 0;
            for (var mbColumn = 0; mbColumn < _mbColumns; mbColumn++)
            {
                var mbIndex = mbRow * _mbColumns + mbColumn;
                long stage = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                ReadMacroblockHeader(headers, mbIndex);
                long afterHeader = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                // RFC 6386 9.5 / 20.4：token 分区按宏块行分派（mb_row % num_partitions），不是按宏块序号。
                // 多分区码流（低熵大图常见 2/4/8）下按序号取会让整段 token 错位。
                var tokenDecoder = tokens[mbRow % _partitionCount];
                var readsBefore = trace ? tokenDecoder.ReadCount : 0;
                var hasCoefficients = DecodeMacroblockCoefficients(tokenDecoder, mbIndex);
                _ = hasCoefficients; // TP20/G21：死状态已删，返回值仅为调用契约保留
                if (trace && ProbeCoeffLimit > 0 && mbIndex < ProbeCoeffLimit)
                {
                    // 系数快照：Y2（仅非 B_PRED）、Y×16、U×4、V×4，每块 16 个自然序值。
                    var snapshot = new List<int[]>(hasY2Snapshot(_mbYMode[mbIndex]) ? 25 : 24);
                    if (hasY2Snapshot(_mbYMode[mbIndex])) snapshot.Add(_blocks.AsSpan(0, 16).ToArray());
                    for (var b = 1; b <= 16; b++) snapshot.Add(_blocks.AsSpan(b * 16, 16).ToArray());
                    for (var b = 17; b <= 24; b++) snapshot.Add(_blocks.AsSpan(b * 16, 16).ToArray());
                    ProbeMbCoeffs.Add([.. snapshot]);
                }
                if (trace)
                {
                    MbBitsLog.Add((mbIndex, tokenDecoder.ReadCount - readsBefore, _mbSkip[mbIndex], _mbYMode[mbIndex], _mbUvMode[mbIndex]));
                    ProbeMbQuantizers.Add((mbIndex, MacroblockQuantizer(mbIndex), _mbSegment[mbIndex]));
                }
                long afterCoeff = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                ReconstructMacroblock(mbRow, mbColumn, mbIndex);
                if (trace)
                {
                    var afterReconstruct = System.Diagnostics.Stopwatch.GetTimestamp();
                    headerTicks += afterHeader - stage;
                    coeffTicks += afterCoeff - afterHeader;
                    reconstructTicks += afterReconstruct - afterCoeff;
                }

                if (headers.Failed || tokenDecoder.Failed) return false;
            }
        }

        // 诊断捕获必须在环路滤波之前：编码器的重建是未滤波的，滤波后再比会不一致。
        if (CaptureYPlane is { } captureY)
        {
            var captureLength = (_yHeight + 2) * _yStride;
            _y.AsSpan(0, Math.Min(captureY.Length, captureLength)).CopyTo(captureY);
        }

        // 环路滤波（RFC 6386 第 15 节）：规范要求的后处理，缺失时与独立解码器的
        // 最大误差约 10 LSB（需求 2.4 上限 3 LSB）。在所有宏块重建完成后、输出前执行。
        LoopFilterFrame();

        var ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (trace) LastPhaseMs = (headerTicks * ticksToMs, coeffTicks * ticksToMs, reconstructTicks * ticksToMs, LastPhaseMs.EmitMs);
        if (trace)
        {
            HeaderUsage = (_headerDecoder.BitsConsumed, _firstPartitionLength * 8);
            EobProbs = (_coefficientProbs[0], _coefficientProbs[11], _coefficientProbs[22],
                _coefficientProbs[3 * 264], _coefficientProbs[3 * 264 + 11]);
            if (!ProbeSnapshotReady && _partitionCount == 1)
            {
                ProbeMbModes = new (bool, int, int)[_mbCount];
                for (var i = 0; i < _mbCount; i++) ProbeMbModes[i] = (_mbSkip[i], _mbYMode[i], _mbUvMode[i]);
                ProbeMbSubModes = new byte[_mbCount][];
                for (var i = 0; i < _mbCount; i++) ProbeMbSubModes[i] = _mbSubModes[i];
                ProbeMbColumns = _mbColumns;
                ProbeSnapshotReady = true;
            }

            PartitionUsage = new (int, int, int, bool)[_partitionCount];
            for (var i = 0; i < _partitionCount; i++)
            {
                PartitionUsage[i] = (i, tokens[i].BitsConsumed, _partitionLengths[i] * 8, tokens[i].Failed);
            }
        }
        ReconstructBreakdown = (
            _reconstructPredictTicks * ticksToMs,
            _reconstructTransformTicks * ticksToMs);
        _reconstructPredictTicks = 0;
        _reconstructTransformTicks = 0;
        return true;
    }

    private void ReadMacroblockHeader(Vp8BoolDecoder headers, int mbIndex)
    {
        var mbColumn = mbIndex % _mbColumns;
        byte segment = 0;
        if (_segmentationEnabled && _updateSegmentationMap)
        {
            segment = (byte)headers.ReadTree(Vp8Tables.SegmentTree, _segmentProbs);
        }

        _mbSegment[mbIndex] = segment;
        _mbSkip[mbIndex] = _mbNoSkipCoeff && headers.ReadBit(_probSkipFalse) != 0;

        var yMode = headers.ReadTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb);
        _mbYMode[mbIndex] = (byte)yMode;
        if (yMode == BModePred)
        {
            var modes = new byte[16];
            for (var i = 0; i < 16; i++)
            {
                var above = i >= 4 ? modes[i - 4] : _aboveBModes[mbColumn * 4 + (i & 3)];
                var left = i % 4 == 0 ? _leftBModes[i >> 2] : modes[i - 1];
                modes[i] = (byte)headers.ReadTree(Vp8Tables.BModeTree, BModeProbabilities(above, left));
                if (PhaseTrace) BModeHistogram[modes[i]]++;
            }

            _mbSubModes[mbIndex] = modes;
            _leftBModes[0] = modes[3];
            _leftBModes[1] = modes[7];
            _leftBModes[2] = modes[11];
            _leftBModes[3] = modes[15];
            for (var i = 0; i < 4; i++) _aboveBModes[mbColumn * 4 + i] = modes[12 + i];
        }
        else
        {
            var bMode = yMode switch { 0 => 0, 1 => 2, 2 => 3, _ => 1 };
            for (var i = 0; i < 4; i++)
            {
                _leftBModes[i] = (byte)bMode;
                _aboveBModes[mbColumn * 4 + i] = (byte)bMode;
            }
        }

        _mbUvMode[mbIndex] = (byte)headers.ReadTree(Vp8Tables.UvModeTree, Vp8Tables.KfUvModeProb);

    }

    private ReadOnlySpan<byte> BModeProbabilities(int above, int left)
    {
        for (var i = 0; i < 9; i++) _bmodeProbScratch[i] = Vp8Tables.KfBModeProbability(above, left, i);
        return _bmodeProbScratch;
    }
}
