// JPEG 段与表结构（T.81 B.2 标记段、B.2.2 帧头、B.2.3 扫描头、B.2.4 表）。
using ImgCs.Core.Huffman;

namespace ImgCs.Codecs.Jpeg;

internal sealed class JpegQuantTable
{
    public bool Defined;
    public int Precision;
    public readonly ushort[] Values = new ushort[64];
}

internal sealed class JpegComponent
{
    public byte Id;
    public byte HorizontalSampling;
    public byte VerticalSampling;
    public byte QuantTableId;

    /// <summary>该分量在当前扫描中的 DC / AC 表。</summary>
    public byte DcTableId;
    public byte AcTableId;

    /// <summary>分量平面尺寸（块数与像素，按采样率计算）。</summary>
    public int BlocksWide;
    public int BlocksHigh;
    public int Width;
    public int Height;
}

internal sealed class JpegFrame
{
    public bool Progressive;
    public int Precision;
    public int Width;
    public int Height;
    public int ComponentCount;
    public JpegComponent[] Components = [];
    public int MaxHorizontalSampling;
    public int MaxVerticalSampling;
    public int McuWidth;
    public int McuHeight;
    public int McuColumns;
    public int McuRows;

    /// <summary>
    /// Adobe APP14 transform 标志：0 = CMYK 直通，2 = YCCK；-1 表示文件未声明。
    /// 4 分量文件缺省按 0 处理（ADR-033）。
    /// </summary>
    public int AdobeTransform = -1;
}

internal struct JpegScanComponent
{
    public int ComponentIndex;
    public byte DcTableId;
    public byte AcTableId;
    public byte ComponentQuantTableId;
}

internal sealed class JpegScan
{
    public JpegScanComponent[] Components = [];
    public int ComponentCount;
    public int SpectralStart;
    public int SpectralEnd;
    public int ApproxHigh;
    public int ApproxLow;

    /// <summary>熵编码数据在输入中的起始与结束偏移（不含标记）。</summary>
    public int EntropyStart;
    public int EntropyEnd;

    /// <summary>本扫描生效的表快照：渐进式会在扫描之间重定义 Huffman 表，必须按扫描取快照。</summary>
    public readonly JpegHuffmanTable?[] DcTables = new JpegHuffmanTable?[4];
    public readonly JpegHuffmanTable?[] AcTables = new JpegHuffmanTable?[4];
    public readonly JpegQuantTable[] QuantTables = [new(), new(), new(), new()];

    /// <summary>本扫描生效的重启间隔。</summary>
    public int RestartInterval;
}

internal sealed class JpegFile
{
    public JpegFrame Frame = new();
    public readonly JpegQuantTable[] QuantTables = [new(), new(), new(), new()];
    public readonly JpegHuffmanTables DcTables = new();
    public readonly JpegHuffmanTables AcTables = new();
    public int RestartInterval;
    public readonly List<JpegScan> Scans = [];

    /// <summary>文件是否读到 EOI。截断输入为 false。</summary>
    public bool SawEndOfImage;
}

/// <summary>四张表槽位：JPEG 允许编号 0 至 3。</summary>
internal sealed class JpegHuffmanTables
{
    private readonly JpegHuffmanTable?[] _slots = new JpegHuffmanTable?[4];

    public JpegHuffmanTable? this[int index]
    {
        get => (uint)index < 4 ? _slots[index] : null;
        set
        {
            if ((uint)index < 4) _slots[index] = value;
        }
    }
}
