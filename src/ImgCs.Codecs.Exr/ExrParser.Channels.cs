using System.Buffers.Binary;
using System.Text;

namespace ImgCs.Codecs.Exr;

/// <summary>EXR chlist 解析与名称读取；与头部属性解析分文件以保持单文件职责。</summary>
internal static partial class ExrParser
{
    private static bool TryParseChannels(ReadOnlySpan<byte> value, List<ExrChannel> channels, out DecodeError error)
    {
        var position = 0;
        var sawTerminator = false;
        while (position < value.Length)
        {
            if (!TryReadCString(value, ref position, out var name))
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (name.Length == 0)
            {
                sawTerminator = true;
                break;
            }

            if (position + 16 > value.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var pixelType = BinaryPrimitives.ReadInt32LittleEndian(value[position..]);
            position += 4;
            position += 4; // pLinear + reserved
            var xSampling = BinaryPrimitives.ReadInt32LittleEndian(value[position..]);
            var ySampling = BinaryPrimitives.ReadInt32LittleEndian(value[(position + 4)..]);
            position += 8;

            if (pixelType is not (ExrConstants.PixelTypeUint or ExrConstants.PixelTypeHalf or ExrConstants.PixelTypeFloat))
            {
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            if (xSampling != 1 || ySampling != 1)
            {
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            foreach (var existing in channels)
            {
                if (existing.Name == name)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }
            }

            var bytes = pixelType == ExrConstants.PixelTypeHalf ? 2 : 4;
            channels.Add(new ExrChannel(name, pixelType, bytes));
        }

        // 审计修复（2026-12-14）：chlist 必须以空名终止符收尾，截断到载荷末尾曾静默接受。
        if (!sawTerminator)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        error = DecodeError.None;
        return true;
    }

    private static int FindChannel(List<ExrChannel> channels, string name)
    {
        for (var i = 0; i < channels.Count; i++)
        {
            if (channels[i].Name == name)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool TryReadCString(ReadOnlySpan<byte> data, ref int position, out string value)
    {
        var start = position;
        while (position < data.Length && data[position] != 0)
        {
            position++;
            if (position - start > MaxNameLength)
            {
                value = string.Empty;
                return false;
            }
        }

        if (position >= data.Length)
        {
            value = string.Empty;
            return false;
        }

        value = Encoding.ASCII.GetString(data.Slice(start, position - start));
        position++;
        return true;
    }
}
