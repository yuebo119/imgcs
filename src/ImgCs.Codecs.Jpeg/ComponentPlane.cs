using System.Buffers;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Jpeg;

/// <summary>单个分量的条带缓冲：两个槽位（当前/上一 MCU 行）与上一条带的末行（垂直滤波上光晕）。</summary>
internal sealed class ComponentPlane : IDisposable
{
    /// <summary>P4-6（2026-12-15）：渐进路径持有独立整图系数数组，不需要平面自带系数槽；
    /// 传 false 跳过租借，省每分量一份整图系数缓冲。</summary>
    public ComponentPlane(JpegComponent component, int blocksWide, int stripHeight, bool allocateCoefficients = true)
    {
        Component = component;
        BlocksWide = blocksWide;
        StripStride = blocksWide * 8;
        StripHeight = stripHeight;
        Slot0 = BufferPool.Rent(StripStride * StripHeight);
        Slot1 = BufferPool.Rent(StripStride * StripHeight);
        SavedLastRow = BufferPool.Rent(StripStride);
        _coefficients = allocateCoefficients ? ArrayPool<int>.Shared.Rent(blocksWide * stripHeight * 8) : null;
    }

    public JpegComponent Component { get; }

    public int BlocksWide { get; }

    public int StripStride { get; }

    /// <summary>条带覆盖的像素行数：该分量的垂直采样率 × 8。</summary>
    public int StripHeight { get; }

    public byte[] Slot0 { get; }

    public byte[] Slot1 { get; }

    public byte[] SavedLastRow { get; }

    public int[] Coefficients => _coefficients ?? [];

    private readonly int[]? _coefficients;

    public byte[] Slot(int mcuRow) => (mcuRow & 1) == 0 ? Slot0 : Slot1;

    /// <summary>幂等：重复调用只归还一次，避免同一数组两次进池。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        BufferPool.Return(Slot0);
        BufferPool.Return(Slot1);
        BufferPool.Return(SavedLastRow);
        if (_coefficients is not null) ArrayPool<int>.Shared.Return(_coefficients);
    }

    private bool _disposed;
}
