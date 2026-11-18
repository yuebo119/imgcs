// 变异策略：截断三类 + 损坏三类，可组合（T-M0-11）。
using System.Buffers.Binary;

namespace ImgCs.CorpusMutate;

public enum MutationStrategy
{
    TruncateHead,
    TruncateMid,
    TruncateTail,
    FlipByte,
    LengthOutOfRange,
    MagicBreak,
}

public static class Mutations
{
    public static readonly MutationStrategy[] All =
    [
        MutationStrategy.TruncateHead,
        MutationStrategy.TruncateMid,
        MutationStrategy.TruncateTail,
        MutationStrategy.FlipByte,
        MutationStrategy.LengthOutOfRange,
        MutationStrategy.MagicBreak,
    ];

    /// <summary>应用一种策略。返回变异数据与被改动的偏移（截断类没有单点偏移，记 -1）。</summary>
    public static (byte[] Data, int Offset) Apply(MutationStrategy strategy, byte[] source, string format)
    {
        switch (strategy)
        {
            case MutationStrategy.TruncateHead:
                return (source.AsSpan(0, Math.Min(4, source.Length)).ToArray(), -1);

            case MutationStrategy.TruncateMid:
                return (source.AsSpan(0, Math.Max(1, source.Length / 2)).ToArray(), -1);

            case MutationStrategy.TruncateTail:
                return (source.AsSpan(0, Math.Max(1, source.Length - 4)).ToArray(), -1);

            case MutationStrategy.FlipByte:
            {
                var data = (byte[])source.Clone();
                var offset = data.Length / 2;
                data[offset] ^= 0xFF;
                return (data, offset);
            }

            case MutationStrategy.LengthOutOfRange:
            {
                var data = (byte[])source.Clone();
                var offset = LengthFieldOffset(format, data.Length);
                WriteHugeLength(data, offset, format);
                return (data, offset);
            }

            case MutationStrategy.MagicBreak:
            {
                var data = (byte[])source.Clone();
                for (var i = 0; i < Math.Min(4, data.Length); i++) data[i] = 0;
                return (data, 0);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(strategy), strategy, "未定义的变异策略");
        }
    }

    private static int LengthFieldOffset(string format, int length) => format switch
    {
        "bmp" => 2,  // 文件大小（32 位小端）
        "qoi" => 4,  // 宽度（32 位大端）
        "png" => 8,  // 第一个块长度（32 位大端）
        "tiff" => 4, // IFD 偏移（32 位小端）
        "tga" => 12, // 宽度（16 位小端）
        "pbm" => 3,  // 头部的宽度数字
        _ => Math.Min(4, Math.Max(0, length - 1)),
    };

    private static void WriteHugeLength(byte[] data, int offset, string format)
    {
        switch (format)
        {
            case "qoi":
            case "png":
                BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), 0x7FFFFFFF);
                break;

            case "tga":
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), 0xFFFF);
                break;

            case "pbm":
                // 把宽度数字替换为 9，声明与数据段长度不一致。
                if (offset < data.Length) data[offset] = (byte)'9';
                break;

            default:
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), 0x7FFFFFFF);
                break;
        }
    }
}
