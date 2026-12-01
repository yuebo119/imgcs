using System.Buffers.Binary;

namespace ImgCs.Codecs.Icon;

/// <summary>
/// ANI（RIFF/ACON）首帧提取。只在 LIST/fram 下找第一个 icon 块，
/// 不实现动画时间轴（requirements §6）。
/// </summary>
internal static class AniParser
{
    public static bool TryExtractFirstIcon(ReadOnlySpan<byte> data, out ReadOnlySpan<byte> ico, out DecodeError error)
    {
        ico = default;

        if (data.Length < 12 || !data[..4].SequenceEqual(Riff) || !data.Slice(8, 4).SequenceEqual(Acon))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        var end = (long)8 + riffSize;
        if (end > data.Length)
        {
            end = data.Length;
        }

        var pos = 12;
        while (pos + 8 <= end)
        {
            var fourCc = data.Slice(pos, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 4)..]);
            if (size > int.MaxValue)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var payload = pos + 8;
            if ((long)payload + size > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            if (fourCc.SequenceEqual(Icon))
            {
                ico = data.Slice(payload, (int)size);
                error = DecodeError.None;
                return true;
            }

            if (fourCc.SequenceEqual(List) && size >= 4 && data.Slice(payload, 4).SequenceEqual(Fram))
            {
                var nested = payload + 4;
                var nestedEnd = payload + (int)size;
                while (nested + 8 <= nestedEnd)
                {
                    var subCc = data.Slice(nested, 4);
                    var subSize = BinaryPrimitives.ReadUInt32LittleEndian(data[(nested + 4)..]);
                    if (subSize > int.MaxValue)
                    {
                        error = DecodeError.Truncated;
                        return false;
                    }

                    var subPayload = nested + 8;
                    if ((long)subPayload + subSize > nestedEnd)
                    {
                        error = DecodeError.Truncated;
                        return false;
                    }

                    if (subCc.SequenceEqual(Icon))
                    {
                        ico = data.Slice(subPayload, (int)subSize);
                        error = DecodeError.None;
                        return true;
                    }

                    nested = subPayload + (int)subSize + ((int)subSize & 1);
                }
            }

            pos = payload + (int)size + ((int)size & 1);
        }

        error = DecodeError.UnsupportedFeature;
        return false;
    }

    private static ReadOnlySpan<byte> Riff => "RIFF"u8;

    private static ReadOnlySpan<byte> Acon => "ACON"u8;

    private static ReadOnlySpan<byte> Icon => "icon"u8;

    private static ReadOnlySpan<byte> List => "LIST"u8;

    private static ReadOnlySpan<byte> Fram => "fram"u8;
}
