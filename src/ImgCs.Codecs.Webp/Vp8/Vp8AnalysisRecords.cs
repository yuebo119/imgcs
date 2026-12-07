// 「分析一遍 + 令牌回放」的记录缓冲（ADR-026 性能改造）：
// 第一遍只做模式决策、重建与量化，把帧头决策与每个块的量化系数记录下来；
// 第二遍不再重复预测/变换，只按记录写位流。记录走池化，稳态不产生托管分配。
using System.Buffers;
using System.Buffers.Binary;

namespace ImgCs.Codecs.Webp.Vp8;

internal sealed class Vp8AnalysisRecords : IDisposable
{
    private const int MbMetaBytes = 24;
    private const int BlocksPerMb = 25; // I16: Y2 + 16 Y + 8 UV

    private static readonly ArrayPool<byte> MetaPool = ArrayPool<byte>.Create(1 << 26, 2);
    private static readonly ArrayPool<int> CoeffPool = ArrayPool<int>.Create(1 << 24, 2);

    private readonly byte[] _mbMeta;
    private readonly byte[] _blockMeta;
    private readonly int[] _coefficients;

    public readonly byte[] SegmentProbs = new byte[3];

    public int MbCount;
    public int BlockCount;

    public Vp8AnalysisRecords(int mbCount)
    {
        MbCapacity = mbCount;
        _mbMeta = MetaPool.Rent(mbCount * MbMetaBytes);
        _blockMeta = MetaPool.Rent(mbCount * BlocksPerMb * 4);
        _coefficients = CoeffPool.Rent(mbCount * BlocksPerMb * 16);
    }

    public int MbCapacity { get; }

    public ReadOnlySpan<byte> BModeRow(int mbIndex) =>
        _mbMeta.AsSpan(mbIndex * MbMetaBytes + 3, 16);

    public byte MbMetaByte(int mbIndex, int field) => _mbMeta[(mbIndex * MbMetaBytes) + field];

    public int StartBlock(int mbIndex) =>
        BinaryPrimitives.ReadInt32LittleEndian(_mbMeta.AsSpan(mbIndex * MbMetaBytes + 20, 4));

    public void AddMb(int segment, int yMode, int uvMode, ReadOnlySpan<byte> bModes, int startBlock)
    {
        var offset = MbCount * MbMetaBytes;
        var span = _mbMeta.AsSpan(offset, MbMetaBytes);
        span[0] = (byte)segment;
        span[1] = (byte)yMode;
        span[2] = (byte)uvMode;
        if (bModes.Length > 0)
        {
            bModes[..Math.Min(16, bModes.Length)].CopyTo(span[3..]);
        }

        BinaryPrimitives.WriteInt32LittleEndian(span[20..], startBlock);
        MbCount++;
    }

    public void SetUvMode(int mbIndex, int uvMode) => _mbMeta[mbIndex * MbMetaBytes + 2] = (byte)uvMode;

    public int AddBlock(int plane, int firstCoefficient, int context, bool hasNonZero, ReadOnlySpan<int> block)
    {
        var metaOffset = BlockCount * 4;
        _blockMeta[metaOffset] = (byte)plane;
        _blockMeta[metaOffset + 1] = (byte)firstCoefficient;
        _blockMeta[metaOffset + 2] = (byte)context;
        _blockMeta[metaOffset + 3] = hasNonZero ? (byte)1 : (byte)0;

        block[..16].CopyTo(_coefficients.AsSpan(BlockCount * 16, 16));
        return BlockCount++;
    }

    public ReadOnlySpan<int> Block(int index) => _coefficients.AsSpan(index * 16, 16);

    public void BlockMeta(int index, out int plane, out int firstCoefficient, out int context, out bool hasNonZero)
    {
        var offset = index * 4;
        plane = _blockMeta[offset];
        firstCoefficient = _blockMeta[offset + 1];
        context = _blockMeta[offset + 2];
        hasNonZero = _blockMeta[offset + 3] != 0;
    }

    public void Dispose()
    {
        MetaPool.Return(_mbMeta);
        MetaPool.Return(_blockMeta);
        CoeffPool.Return(_coefficients);
    }
}
