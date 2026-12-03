// JPEG 段解析（T-M1-04）：SOF0/SOF1/SOF2、DQT、DHT、DRI、SOS、APPn、COM。
using ImgCs.Core.Huffman;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegMarkers
{
    public const byte Soi = 0xD8;
    public const byte Eoi = 0xD9;
    public const byte Sos = 0xDA;
    public const byte Dqt = 0xDB;
    public const byte Dht = 0xC4;
    public const byte Dri = 0xDD;
    public const byte Sof0 = 0xC0;
    public const byte Sof1 = 0xC1;
    public const byte Sof2 = 0xC2;
    public const byte Sof3 = 0xC3;
    public const byte Sof9 = 0xC9;
    public const byte Sof10 = 0xCA;
    public const byte Sof11 = 0xCB;
    public const byte App0 = 0xE0;
    public const byte Com = 0xFE;
}

internal static class JpegParser
{

    /// <summary>
    /// 解析整个文件结构。返回 false 时写 <paramref name="error"/>。
    /// 解析不做像素重建，只产出帧、表与扫描的熵段范围。
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out JpegFile file, out DecodeError error)
    {
        file = new JpegFile();
        error = DecodeError.None;

        if (data.Length < 2 || data[0] != 0xFF || data[1] != JpegMarkers.Soi)
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var position = 2;
        while (position < data.Length)
        {
            // 标记前允许填充 0xFF。
            if (data[position] != 0xFF)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            while (position < data.Length && data[position] == 0xFF) position++;
            if (position >= data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var marker = data[position++];
            switch (marker)
            {
                case JpegMarkers.Eoi:
                    file.SawEndOfImage = true;
                    return Validate(file, out error);

                case JpegMarkers.Soi:
                    error = DecodeError.InvalidData;
                    return false;

                case JpegMarkers.Dqt:
                    if (!TryReadSegment(data, ref position, out var dqt, out error)) return false;
                    if (!ParseDqt(dqt, file, out error)) return false;
                    break;

                case JpegMarkers.Dht:
                    if (!TryReadSegment(data, ref position, out var dht, out error)) return false;
                    if (!ParseDht(dht, file, out error)) return false;
                    break;

                case JpegMarkers.Dri:
                    if (!TryReadSegment(data, ref position, out var dri, out error)) return false;
                    if (dri.Length < 4)
                    {
                        error = DecodeError.Truncated;
                        return false;
                    }

                    file.RestartInterval = (dri[2] << 8) | dri[3];
                    break;

                case JpegMarkers.Sof0:
                case JpegMarkers.Sof1:
                case JpegMarkers.Sof2:
                    if (!TryReadSegment(data, ref position, out var sof, out error)) return false;
                    if (!ParseSof(sof, marker == JpegMarkers.Sof2, file, out error)) return false;
                    break;

                case JpegMarkers.Sof3:
                case JpegMarkers.Sof9:
                case JpegMarkers.Sof10:
                case JpegMarkers.Sof11:
                    file = new JpegFile();
                    error = DecodeError.UnsupportedFeature; // 无损 / 算术编码熵流，首版不支持
                    return false;

                case JpegMarkers.Sos:
                    if (file.Frame.ComponentCount == 0)
                    {
                        error = DecodeError.InvalidData; // 扫描必须先于帧定义
                        return false;
                    }

                    if (!TryReadScan(data, ref position, file, out error)) return false;
                    break;

                default:
                    if (marker is >= 0xD0 and <= 0xD7)
                    {
                        // 段间出现重启标记属结构错误。
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    if (marker is 0x01 or (>= 0xD0 and <= 0xD9))
                    {
                        // 无长度的独立标记（TEM、RST、SOI/EOI）：跳过。
                        break;
                    }

                    if (!TrySkipSegment(data, ref position, out error)) return false;
                    break;
            }
        }

        // 数据在读到 EOI 前结束。
        error = DecodeError.Truncated;
        return false;
    }

    private static bool Validate(JpegFile file, out DecodeError error)
    {
        error = DecodeError.None;
        if (file.Frame.ComponentCount == 0 || file.Scans.Count == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        return true;
    }

    private static bool TryReadSegment(ReadOnlySpan<byte> data, ref int position, out ReadOnlySpan<byte> payload, out DecodeError error)
    {
        payload = default;
        error = DecodeError.None;

        if (position + 2 > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var length = (data[position] << 8) | data[position + 1];
        if (length < 2)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (position + length > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        payload = data.Slice(position, length);
        position += length;
        return true;
    }

    private static bool TrySkipSegment(ReadOnlySpan<byte> data, ref int position, out DecodeError error)
    {
        error = DecodeError.None;
        if (position + 2 > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var length = (data[position] << 8) | data[position + 1];
        if (length < 2 || position + length > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        position += length;
        return true;
    }

    private static bool ParseDqt(ReadOnlySpan<byte> segment, JpegFile file, out DecodeError error)
    {
        error = DecodeError.None;
        var offset = 2; // 跳过长度
        while (offset < segment.Length)
        {
            var info = segment[offset++];
            var precision = info >> 4;
            var id = info & 0x0F;
            if (precision > 1 || id > 3)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var bytesNeeded = precision == 0 ? 64 : 128;
            if (offset + bytesNeeded > segment.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var table = file.QuantTables[id];
            table.Defined = true;
            table.Precision = precision;
            for (var i = 0; i < 64; i++)
            {
                table.Values[i] = precision == 0
                    ? segment[offset + i]
                    : (ushort)((segment[offset + i * 2] << 8) | segment[offset + i * 2 + 1]);
            }

            offset += bytesNeeded;
        }

        return true;
    }

    private static bool ParseDht(ReadOnlySpan<byte> segment, JpegFile file, out DecodeError error)
    {
        error = DecodeError.None;
        var offset = 2;
        while (offset < segment.Length)
        {
            if (offset + 17 > segment.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var info = segment[offset++];
            var tableClass = info >> 4;
            var id = info & 0x0F;
            if (tableClass > 1 || id > 3)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var counts = segment.Slice(offset, 16);
            offset += 16;

            var total = 0;
            for (var i = 0; i < 16; i++) total += counts[i];
            if (total > 256 || offset + total > segment.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var table = JpegHuffmanTable.TryCreate(counts, segment.Slice(offset, total));
            if (table is null)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (tableClass == 0) file.DcTables[id] = table;
            else file.AcTables[id] = table;

            offset += total;
        }

        return true;
    }

    private static bool ParseSof(ReadOnlySpan<byte> segment, bool progressive, JpegFile file, out DecodeError error)
    {
        error = DecodeError.None;
        if (segment.Length < 8)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var precision = segment[2];
        var height = (segment[3] << 8) | segment[4];
        var width = (segment[5] << 8) | segment[6];
        var componentCount = segment[7];

        if (precision != 8)
        {
            error = DecodeError.UnsupportedFeature; // 12 位
            return false;
        }

        if (width <= 0 || height <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!ImageSizeLimits.IsValid(width, height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (componentCount is not (1 or 3))
        {
            // 4 分量按 CMYK/YCCK 处理，首版不支持；0 或 >4 属非法。
            error = componentCount == 4 ? DecodeError.UnsupportedFeature : DecodeError.InvalidData;
            return false;
        }

        if (segment.Length < 8 + componentCount * 3)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var frame = file.Frame;
        frame.Progressive = progressive;
        frame.Precision = precision;
        frame.Width = width;
        frame.Height = height;
        frame.ComponentCount = componentCount;
        frame.Components = new JpegComponent[componentCount];

        var maxH = 1;
        var maxV = 1;
        for (var i = 0; i < componentCount; i++)
        {
            var offset = 8 + i * 3;
            var component = new JpegComponent
            {
                Id = segment[offset],
                HorizontalSampling = (byte)(segment[offset + 1] >> 4),
                VerticalSampling = (byte)(segment[offset + 1] & 0x0F),
                QuantTableId = segment[offset + 2],
            };

            if (component.HorizontalSampling is < 1 or > 4 || component.VerticalSampling is < 1 or > 4)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (component.QuantTableId > 3)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            frame.Components[i] = component;
            if (component.HorizontalSampling > maxH) maxH = component.HorizontalSampling;
            if (component.VerticalSampling > maxV) maxV = component.VerticalSampling;
        }

        frame.MaxHorizontalSampling = maxH;
        frame.MaxVerticalSampling = maxV;

        // 上采样实现只支持 1×/2×（P0-C03）：4 倍采样与不整除的倍率在水平/垂直上采样处
        // 会按固定 2 倍上采样后越界或静默错像素，按显式拒绝处理。
        if (componentCount > 1)
        {
            foreach (var component in frame.Components)
            {
                if (component.HorizontalSampling > 2 || component.VerticalSampling > 2 ||
                    maxH % component.HorizontalSampling != 0 || maxV % component.VerticalSampling != 0)
                {
                    error = DecodeError.UnsupportedFeature;
                    return false;
                }
            }
        }

        frame.McuWidth = maxH * 8;
        frame.McuHeight = maxV * 8;
        frame.McuColumns = (width + frame.McuWidth - 1) / frame.McuWidth;
        frame.McuRows = (height + frame.McuHeight - 1) / frame.McuHeight;

        foreach (var component in frame.Components)
        {
            // 交错 MCU 解码要求分量平面按 MCU 边界补齐：块数 = MCU 数 × 该分量采样率。
            component.BlocksWide = frame.McuColumns * component.HorizontalSampling;
            component.BlocksHigh = frame.McuRows * component.VerticalSampling;
            component.Width = component.BlocksWide * 8;
            component.Height = component.BlocksHigh * 8;
        }

        return true;
    }

    private static bool TryReadScan(ReadOnlySpan<byte> data, ref int position, JpegFile file, out DecodeError error)
    {
        error = DecodeError.None;

        if (position + 2 > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var length = (data[position] << 8) | data[position + 1];
        if (length < 6)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (position + length > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var segment = data.Slice(position, length);
        position += length;

        var componentCount = segment[2];
        if (componentCount is 0 or > 4 || segment.Length < 6 + componentCount * 2)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var scan = new JpegScan
        {
            ComponentCount = componentCount,
            Components = new JpegScanComponent[componentCount],
        };

        Span<bool> seen = stackalloc bool[4];
        for (var i = 0; i < componentCount; i++)
        {
            var componentId = segment[3 + i * 2];
            var tables = segment[4 + i * 2];
            var index = FindComponent(file.Frame, componentId);
            if (index < 0 || seen[index])
            {
                error = DecodeError.InvalidData; // 未知或重复的分量编号
                return false;
            }

            seen[index] = true;

            var component = file.Frame.Components[index];
            var dcSelector = tables >> 4;
            var acSelector = tables & 0x0F;
            if (dcSelector > 3 || acSelector > 3)
            {
                error = DecodeError.InvalidData; // 表编号只能是 0 至 3
                return false;
            }

            component.DcTableId = (byte)dcSelector;
            component.AcTableId = (byte)acSelector;
            scan.Components[i] = new JpegScanComponent
            {
                ComponentIndex = index,
                DcTableId = (byte)(tables >> 4),
                AcTableId = (byte)(tables & 0x0F),
                ComponentQuantTableId = component.QuantTableId,
            };
        }

        var tail = 3 + componentCount * 2;
        scan.RestartInterval = file.RestartInterval;
        for (var i = 0; i < 4; i++)
        {
            scan.DcTables[i] = file.DcTables[i];
            scan.AcTables[i] = file.AcTables[i];
            var quant = file.QuantTables[i];
            if (quant.Defined)
            {
                scan.QuantTables[i].Defined = true;
                scan.QuantTables[i].Precision = quant.Precision;
                quant.Values.CopyTo(scan.QuantTables[i].Values, 0);
            }
        }

        scan.SpectralStart = segment[tail];
        scan.SpectralEnd = segment[tail + 1];
        scan.ApproxHigh = segment[tail + 2] >> 4;
        scan.ApproxLow = segment[tail + 2] & 0x0F;

        if (scan.SpectralStart > scan.SpectralEnd || scan.SpectralEnd > 63)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        // 定位熵数据：跳过可能的填充 0xFF 后扫描到下一个标记（跳过 RSTn 与 0xFF00）。
        var entropyStart = position;
        var entropyEnd = FindEntropyEnd(data, entropyStart);
        if (entropyEnd < 0)
        {
            error = DecodeError.Truncated;
            return false;
        }

        scan.EntropyStart = entropyStart;
        scan.EntropyEnd = entropyEnd;
        file.Scans.Add(scan);
        position = entropyEnd;
        return true;
    }

    private static int FindComponent(JpegFrame frame, byte id)
    {
        for (var i = 0; i < frame.ComponentCount; i++)
        {
            if (frame.Components[i].Id == id) return i;
        }

        return -1;
    }

    /// <summary>熵数据终点：下一个非 RST、非填充的标记偏移；数据耗尽返回 -1（截断）。</summary>
    internal static int FindEntropyEnd(ReadOnlySpan<byte> data, int start)
    {
        var position = start;
        while (position < data.Length)
        {
            if (data[position] != 0xFF)
            {
                position++;
                continue;
            }

            if (position + 1 >= data.Length) return -1;

            var next = data[position + 1];
            if (next == 0x00 || next == 0xFF)
            {
                position += 2;
                continue;
            }

            if (next is >= 0xD0 and <= 0xD7)
            {
                position += 2;
                continue;
            }

            return position;
        }

        return -1;
    }
}
