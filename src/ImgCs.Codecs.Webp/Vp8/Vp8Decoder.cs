// VP8 有损解码（RFC 6386）：WebP 静态图恒为关键帧，因此只实现关键帧路径。
// 覆盖：帧头、分段、滤波参数、令牌分区、帧内预测（16x16 与 4x4）、WHT/DCT 逆变换、
// 环路滤波（见 Vp8LoopFilter.cs）、YUV420 输出。不做帧间预测、缩放与多帧状态。
// 按职责分片：Diagnostics / Frame / Coefficients / Reconstruct / Predict / Idct / Output。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    /// <summary>诊断：非 null 时在重建结束后、环路滤波之前拷出 Y 平面。</summary>
    [ThreadStatic]
    internal static byte[]? CaptureYPlane;

    private const int MaxDimension = 16383;
    private const int BModePred = 4;

    private static readonly byte[] Scan = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    /// <summary>
    /// 合并表：低 8 位 = Scan[position]（zigzag 目标），高 8 位 = CoeffBands[position] × 33（概率表行偏移）。
    /// 系数循环每系数一次查找替代两次（BL-87 形态，用户授权累积口径接入）；值与原两表逐项一致。
    /// </summary>
    private static readonly ushort[] ScanBand = BuildScanBand();

    private static ushort[] BuildScanBand()
    {
        var table = new ushort[16];
        for (var position = 0; position < 16; position++)
        {
            table[position] = (ushort)(Scan[position] | (Vp8Tables.CoeffBands[position] * 33 << 8));
        }
        return table;
    }

    private readonly int _width;
    private readonly int _height;
    private readonly int _mbColumns;
    private readonly int _mbRows;
    private readonly int _mbCount;
    private readonly int _yStride;
    private readonly int _yHeight;
    private readonly int _uvStride;
    private readonly int _uvHeight;

    private readonly byte[] _y;
    private readonly byte[] _u;
    private readonly byte[] _v;

    private readonly byte[] _coefficientProbs = new byte[4 * 8 * 3 * 11];
    private readonly sbyte[] _segmentQuantizer = new sbyte[4];
    private readonly sbyte[] _segmentFilter = new sbyte[4];
    private readonly bool[] _segmentFilterUpdated = new bool[4];
    private readonly byte[] _segmentProbs = [255, 255, 255];
    private readonly int[] _refFrameDeltas = new int[4];
    private readonly int[] _modeDeltas = new int[4];
    private readonly int[] _dequant = new int[6];
    private readonly int[] _dequantOffsets = new int[4];
    private readonly int _ydcDelta;
    private readonly int _y2dcDelta;
    private readonly int _y2acDelta;
    private readonly int _uvdcDelta;
    private readonly int _uvacDelta;
    private readonly int _baseQuantizer;

    private readonly bool _segmentationEnabled;
    private readonly bool _updateSegmentationMap;
    private readonly bool _absoluteSegmentMode;
    private readonly bool _filterAdjustment;
    private readonly int _filterLevel;
    private readonly int _sharpness;
    private readonly bool _simpleFilter;

    private readonly int _firstPartitionLength;
    private readonly int _partitionCount;
    private readonly int[] _partitionOffsets;
    private readonly int[] _partitionLengths;

    private readonly bool _mbNoSkipCoeff;
    private readonly int _probSkipFalse;

    private readonly byte[] _mbSegment;
    private readonly bool[] _mbSkip;
    private readonly byte[] _mbYMode;
    private readonly byte[] _mbUvMode;
    private readonly byte[][] _mbSubModes;
    private readonly bool[] _mbHasCoefficients;

    private readonly byte[] _aboveYNonZero;
    private readonly byte[] _aboveUNonZero;
    private readonly byte[] _aboveVNonZero;
    private readonly byte[] _aboveY2NonZero;
    private readonly byte[] _leftYNonZero = new byte[4];
    private readonly byte[] _leftUNonZero = new byte[2];
    private readonly byte[] _leftVNonZero = new byte[2];
    private byte _leftY2NonZero;

    private readonly byte[] _aboveBModes;
    private readonly byte[] _leftBModes = new byte[4];
    private readonly byte[] _bmodeProbScratch = new byte[9];

    private readonly int[] _blocks = new int[25 * 16];
    private readonly int[] _dequantized = new int[16];
    private readonly int[] _wht = new int[16];
    private readonly int[] _idctScratch = new int[16];
    private readonly byte[] _prediction16 = new byte[16 * 16];
    private readonly byte[] _prediction8 = new byte[8 * 8];
    private readonly byte[] _prediction4 = new byte[4 * 4];
    private readonly byte[] _macroblockTopRight = new byte[4];

    private static readonly byte[] EmptyModes = [];

    private readonly Vp8BoolDecoder _headerDecoder;

    private Vp8Decoder(byte[] payload, int offset, int length)
    {
        var tag = payload[offset] | (payload[offset + 1] << 8) | (payload[offset + 2] << 16);
        if ((tag & 1) != 0) throw new InvalidDataException("VP8 interframes not supported");
        _firstPartitionLength = tag >> 5;

        _width = (payload[offset + 6] | (payload[offset + 7] << 8)) & 0x3FFF;
        _height = (payload[offset + 8] | (payload[offset + 9] << 8)) & 0x3FFF;
        if (_width == 0 || _height == 0 || _width > MaxDimension || _height > MaxDimension)
        {
            throw new InvalidDataException("VP8 dimensions");
        }

        var header = new Vp8BoolDecoder(payload, offset + 10, _firstPartitionLength);
        _headerDecoder = header;
        header.ReadBit(128); // color_space：WebP 固定 YCbCr
        header.ReadBit(128); // clamping_type

        _segmentationEnabled = header.ReadBit(128) != 0;
        if (_segmentationEnabled)
        {
            _updateSegmentationMap = header.ReadBit(128) != 0;
            if (header.ReadBit(128) != 0)
            {
                _absoluteSegmentMode = header.ReadBit(128) != 0;
                for (var i = 0; i < 4; i++)
                {
                    if (header.ReadBit(128) == 0) continue;
                    var value = header.ReadLiteral(7);
                    _segmentQuantizer[i] = (sbyte)(header.ReadBit(128) != 0 ? -value : value);
                }

                for (var i = 0; i < 4; i++)
                {
                    if (header.ReadBit(128) == 0) continue;
                    var value = header.ReadLiteral(6);
                    _segmentFilter[i] = (sbyte)(header.ReadBit(128) != 0 ? -value : value);
                    _segmentFilterUpdated[i] = true;
                }
            }

            if (_updateSegmentationMap)
            {
                for (var i = 0; i < 3; i++)
                {
                    if (header.ReadBit(128) != 0) _segmentProbs[i] = (byte)header.ReadLiteral(8);
                }
            }
        }

        _simpleFilter = header.ReadBit(128) != 0;
        _filterLevel = header.ReadLiteral(6);
        _sharpness = header.ReadLiteral(3);

        _filterAdjustment = header.ReadBit(128) != 0;
        if (_filterAdjustment && header.ReadBit(128) != 0)
        {
            for (var i = 0; i < 4; i++)
            {
                if (header.ReadBit(128) == 0) continue;
                var value = header.ReadLiteral(6);
                _refFrameDeltas[i] = header.ReadBit(128) != 0 ? -value : value;
            }

            for (var i = 0; i < 4; i++)
            {
                if (header.ReadBit(128) == 0) continue;
                var value = header.ReadLiteral(6);
                _modeDeltas[i] = header.ReadBit(128) != 0 ? -value : value;
            }
        }

        _partitionCount = 1 << header.ReadLiteral(2);
        _baseQuantizer = header.ReadLiteral(7);
        _ydcDelta = ReadDelta(header);
        _y2dcDelta = ReadDelta(header);
        _y2acDelta = ReadDelta(header);
        _uvdcDelta = ReadDelta(header);
        _uvacDelta = ReadDelta(header);

        header.ReadBit(128); // refresh_entropy_probs

        Array.Copy(Vp8Tables.DefaultCoeffProbs, _coefficientProbs, _coefficientProbs.Length);
        for (var i = 0; i < 4; i++)
        for (var j = 0; j < 8; j++)
        for (var k = 0; k < 3; k++)
        for (var l = 0; l < 11; l++)
        {
            var index = ((i * 8 + j) * 3 + k) * 11 + l;
            if (header.ReadBit(Vp8Tables.CoeffUpdateProbs[index]) != 0)
            {
                var updated = (byte)header.ReadLiteral(8);
                if (!IgnoreCoeffProbUpdates) _coefficientProbs[index] = updated;
            }
        }

        _mbNoSkipCoeff = header.ReadBit(128) != 0;
        _probSkipFalse = _mbNoSkipCoeff ? header.ReadLiteral(8) : 0;
        if (header.Failed) throw new InvalidDataException("VP8 header truncated");

        _mbColumns = (_width + 15) >> 4;
        _mbRows = (_height + 15) >> 4;
        _mbCount = _mbColumns * _mbRows;
        _yStride = _mbColumns * 16 + 2;
        _yHeight = _mbRows * 16;
        _uvStride = _mbColumns * 8 + 2;
        _uvHeight = _mbRows * 8;

        // TP04/P0-G09：先全量校验分区表再租平面。旧顺序先 Rent 三平面后解析分区表，
        // 畸形流抛 InvalidDataException 时构造未完成、finally 只 Dispose 已赋值对象，
        // 三平面泄漏；大图一轮畸形输入泄漏约 1.5× 像素缓冲，可循环触发 OOM。
        _partitionOffsets = new int[_partitionCount];
        _partitionLengths = new int[_partitionCount];
        var partitionStart = offset + 10 + _firstPartitionLength;
        if (partitionStart > offset + length) throw new InvalidDataException("VP8 partition table");
        var cursor = partitionStart;
        var declared = 0;
        for (var i = 0; i < _partitionCount - 1; i++)
        {
            if (cursor + 3 > offset + length) throw new InvalidDataException("VP8 partition table");
            var size = payload[cursor] | (payload[cursor + 1] << 8) | (payload[cursor + 2] << 16);
            _partitionLengths[i] = size;
            declared += size;
            cursor += 3;
        }

        _partitionLengths[_partitionCount - 1] = Math.Max(0, offset + length - cursor - declared);
        for (var i = 0; i < _partitionCount; i++)
        {
            _partitionOffsets[i] = cursor;
            cursor += _partitionLengths[i];
        }

        _y = BufferPool.Rent((_yHeight + 2) * _yStride);
        _u = BufferPool.Rent((_uvHeight + 2) * _uvStride);
        _v = BufferPool.Rent((_uvHeight + 2) * _uvStride);
        ClearPlanes();

        _mbSegment = new byte[_mbCount];
        _mbSkip = new bool[_mbCount];
        _mbYMode = new byte[_mbCount];
        _mbUvMode = new byte[_mbCount];
        _mbHasCoefficients = new bool[_mbCount];
        _mbSubModes = new byte[_mbCount][];
        _aboveYNonZero = new byte[_mbColumns * 4];
        _aboveUNonZero = new byte[_mbColumns * 2];
        _aboveVNonZero = new byte[_mbColumns * 2];
        _aboveY2NonZero = new byte[_mbColumns];
        _aboveBModes = new byte[_mbColumns * 4];
        for (var i = 0; i < _mbCount; i++) _mbSubModes[i] = EmptyModes;

        for (var i = 0; i < 4; i++) _dequantOffsets[i] = i * 8 * 3 * 11;
    }

    private static int ReadDelta(Vp8BoolDecoder header)
    {
        if (header.ReadBit(128) == 0) return 0;
        var value = header.ReadLiteral(4);
        return header.ReadBit(128) != 0 ? -value : value;
    }

    /// <summary>只读未压缩数据块：关键帧标记、同步码与宽高。</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length < 10) return false;
        var tag = data[0] | (data[1] << 8) | (data[2] << 16);
        if ((tag & 1) != 0) return false;
        if (data[3] != 0x9D || data[4] != 0x01 || data[5] != 0x2A) return false;
        width = (data[6] | (data[7] << 8)) & 0x3FFF;
        height = (data[8] | (data[9] << 8)) & 0x3FFF;
        return width > 0 && height > 0;
    }

    private void ClearPlanes()
    {
        // 上边界行 127，左边界列 129，左上角 127（RFC 6386 12.2 与 12.3）
        var yLength = (_yHeight + 2) * _yStride;
        _y.AsSpan(0, yLength).Fill(127);
        for (var row = 0; row < _yHeight + 2; row++) _y[row * _yStride] = 129;
        _y[0] = 127;

        var uvLength = (_uvHeight + 2) * _uvStride;
        _u.AsSpan(0, uvLength).Fill(127);
        _v.AsSpan(0, uvLength).Fill(127);
        for (var row = 0; row < _uvHeight + 2; row++)
        {
            _u[row * _uvStride] = 129;
            _v[row * _uvStride] = 129;
        }

        _u[0] = 127;
        _v[0] = 127;
    }

    /// <summary>前系数为零时的 token 读取（EOB 分支不可能命中，树索引从 2 起）。</summary>
    /// <remarks>AggressiveInlining（2026-11-30 WP-N1，JitDisasm 驱动）：DecodeBlock 汇编
    /// 显示本方法是热路径唯一残留 call（ReadTree 已被 JIT 自动内联），每系数一次；
    /// 内联后与 ReadTree 同形态，同时消 Span 参数的调用边界构造。</remarks>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int ReadTokenWithoutEob(Vp8BoolDecoder tokens, ReadOnlySpan<byte> probabilities)
    {
        var index = 2;
        while (true)
        {
            index = Vp8Tables.CoeffTree[index + tokens.ReadBit(probabilities[index >> 1])];
            if (index <= 0) return -index;
        }
    }

    /// <summary>幅度位读取（Pcat 表逐位）。AggressiveInlining（W-N22，JitDisasm 驱动）：
    /// 反汇编显示 DecodeBlock 内 6 处 ReadExtra 未内联 call，每大 token 一次；内联后
    /// 与 ReadBit（K7 已内联）同链，消调用开销。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int ReadExtra(Vp8BoolDecoder tokens, ReadOnlySpan<byte> probabilities)
    {
        var value = 0;
        foreach (var probability in probabilities) value += value + tokens.ReadBit(probability);
        return value;
    }

    private void ConfigureDequant(int quantizer)
    {
        var yac = Math.Clamp(quantizer, 0, 127);
        var ydc = Math.Clamp(quantizer + _ydcDelta, 0, 127);
        var y2dc = Math.Clamp(quantizer + _y2dcDelta, 0, 127);
        var y2ac = Math.Clamp(quantizer + _y2acDelta, 0, 127);
        var uvdc = Math.Clamp(quantizer + _uvdcDelta, 0, 127);
        var uvac = Math.Clamp(quantizer + _uvacDelta, 0, 127);

        _dequant[0] = 2 * Vp8Tables.DcQlookup[y2dc];
        _dequant[1] = Math.Min(132, Vp8Tables.AcQlookup[y2ac] * 155 / 100);
        _dequant[2] = Vp8Tables.DcQlookup[ydc];
        _dequant[3] = Vp8Tables.AcQlookup[yac];
        _dequant[4] = Math.Min(132, (int)Vp8Tables.DcQlookup[uvdc]);
        _dequant[5] = Math.Min(132, (int)Vp8Tables.AcQlookup[uvac]);
    }
}
