// JPEG 帧头（SOF）与 Adobe APP14 解析（T.81 B.2.2；ADR-033）。
using ImgCs.Core;

namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegParser
{
    /// <summary>Adobe APP14：识别 "Adobe" 标识并记录 transform 标志（0 = CMYK，2 = YCCK）。</summary>
    private static void ParseApp14(ReadOnlySpan<byte> segment, JpegFile file)
    {
        // 段布局：长度(2) + "Adobe"(5) + version(2) + flags0(2) + flags1(2) + transform(1)。
        if (segment.Length < 14 || !segment.Slice(2, 5).SequenceEqual("Adobe"u8)) return;

        // 记录原始值：4 分量在 Validate 里按 0（CMYK）/2（YCCK）判定，其它值报不支持（ADR-035 IR-19）。
        file.Frame.AdobeTransform = segment[13];
    }

    private static bool ParseSof(ReadOnlySpan<byte> segment, bool progressive, JpegFile file, out DecodeError error)
    {
        error = DecodeError.None;

        // 帧定义只允许出现一次（T.81 B.2.2）：第二个 SOF 若静默覆盖，已有扫描会索引到新平面尺寸。
        if (file.Frame.ComponentCount != 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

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
            error = DecodeError.UnsupportedBitDepth12; // ADR-035 IR-19：12 位精度可区分
            return false;
        }

        if (width <= 0 || height <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!ImageSizeLimits.IsValidAboveDefault(width, height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (componentCount is not (1 or 3 or 4))
        {
            // 0 或 >4 属非法；4 分量按 CMYK/YCCK 处理（ADR-033）。
            error = DecodeError.InvalidData;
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
}
