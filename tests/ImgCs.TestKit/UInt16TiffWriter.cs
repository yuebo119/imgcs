// 测试侧 16 位 TIFF 构造器（ADR-037）：未压缩单条带、可指定通道数/Photometric/Orientation/Predictor 2。
using System.Buffers.Binary;

namespace ImgCs.TestKit;

/// <summary>生成最小合法 16 位无符号 TIFF，样本交错排列（每像素 SamplesPerPixel 个 ushort）。</summary>
public static class UInt16TiffWriter
{
    public static byte[] Write(
        ushort[] samples,
        int width,
        int height,
        int samplesPerPixel,
        int photometric,
        byte orientation = 1,
        bool predictor2 = false,
        bool associatedAlpha = false)
    {
        if (samples.Length < width * height * samplesPerPixel) throw new ArgumentException("样本缓冲不足", nameof(samples));
        if (orientation is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(orientation));

        var raw = new byte[width * height * samplesPerPixel * 2];
        Span<ushort> previous = stackalloc ushort[4];
        for (var y = 0; y < height; y++)
        {
            previous.Clear();
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < samplesPerPixel; c++)
                {
                    var sourceIndex = (y * width + x) * samplesPerPixel + c;
                    var value = samples[sourceIndex];
                    var stored = predictor2 ? (ushort)(value - previous[c]) : value;
                    previous[c] = value;
                    var offset = sourceIndex * 2;
                    BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(offset, 2), stored);
                }
            }
        }

        var entries = new List<(ushort Tag, ushort Type, int Count, byte[] Payload)>();
        void Short(ushort tag, ushort value)
        {
            var payload = new byte[4];
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), value);
            entries.Add((tag, 3, 1, payload));
        }

        void Long(ushort tag, int value)
        {
            var payload = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(payload, value);
            entries.Add((tag, 4, 1, payload));
        }

        var bits = new byte[samplesPerPixel * 2];
        for (var i = 0; i < samplesPerPixel; i++) BinaryPrimitives.WriteUInt16LittleEndian(bits.AsSpan(i * 2, 2), 16);
        entries.Add((258, 3, samplesPerPixel, bits));
        Short(256, (ushort)width);
        Short(257, (ushort)height);
        Short(259, 1);
        Short(262, (ushort)photometric);
        entries.Add((273, 4, 1, new byte[4])); // StripOffsets 占位
        Short(274, orientation);
        Short(277, (ushort)samplesPerPixel);
        Long(278, height);
        entries.Add((279, 4, 1, new byte[4])); // StripByteCounts 占位
        Short(284, 1);
        if (predictor2) Short(317, 2);
        if (samplesPerPixel is 2 or 4) Short(338, associatedAlpha ? (ushort)1 : (ushort)2);

        entries.Sort((left, right) => left.Tag.CompareTo(right.Tag));

        var ifdOffset = 8;
        var ifdSize = 2 + entries.Count * 12 + 4;
        var extraOffset = ifdOffset + ifdSize;
        var extra = new List<byte>();
        var locations = new int[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var payload = entries[i].Payload;
            if (payload.Length <= 4) continue;
            locations[i] = extraOffset + extra.Count;
            extra.AddRange(payload);
        }

        var pixelOffset = extraOffset + extra.Count;
        var output = new byte[pixelOffset + raw.Length];
        output[0] = (byte)'I';
        output[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(2), 42);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), ifdOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(ifdOffset), (ushort)entries.Count);

        var cursor = ifdOffset + 2;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(cursor), entry.Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(cursor + 2), entry.Type);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(cursor + 4), entry.Count);

            if (entry.Tag == 273)
            {
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(cursor + 8), pixelOffset);
            }
            else if (entry.Tag == 279)
            {
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(cursor + 8), raw.Length);
            }
            else if (entry.Payload.Length <= 4)
            {
                entry.Payload.CopyTo(output.AsSpan(cursor + 8, entry.Payload.Length));
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(cursor + 8), locations[i]);
            }

            cursor += 12;
        }

        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(cursor), 0);
        extra.CopyTo(output, extraOffset);
        raw.CopyTo(output, pixelOffset);
        return output;
    }
}
