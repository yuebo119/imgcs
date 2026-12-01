// WebP 容器解析（RIFF）：VP8 / VP8L / VP8X + ALPH 块分派。
namespace ImgCs.Codecs.Webp;

/// <summary>
/// 块目录：只记各块在输入缓冲中的偏移与长度，不复制载荷。
/// 旧实现按块 <c>ToArray()</c>，每轮解码复制一份压缩数据（白噪 1920×1080 即 8.29 MB/次），
/// 是 ADR-003 分配预算里剩余的最大项。
/// </summary>
internal readonly struct WebpFile
{
    public readonly bool HasLossless;
    public readonly int LosslessOffset;
    public readonly int LosslessLength;
    public readonly int LossyOffset;
    public readonly int LossyLength;
    public readonly int AlphaOffset;
    public readonly int AlphaLength;
    public readonly int Width;
    public readonly int Height;

    public WebpFile(bool hasLossless, int losslessOffset, int losslessLength, int lossyOffset, int lossyLength, int alphaOffset, int alphaLength, int width, int height)
    {
        HasLossless = hasLossless;
        LosslessOffset = losslessOffset;
        LosslessLength = losslessLength;
        LossyOffset = lossyOffset;
        LossyLength = lossyLength;
        AlphaOffset = alphaOffset;
        AlphaLength = alphaLength;
        Width = width;
        Height = height;
    }
}

internal static class WebpContainer
{
    public static bool TryParse(ReadOnlySpan<byte> data, out WebpFile file, out DecodeError error)
    {
        file = default;
        var hasLossless = false;
        var losslessOffset = 0;
        var losslessLength = 0;
        var lossyOffset = 0;
        var lossyLength = 0;
        var alphaOffset = 0;
        var alphaLength = 0;
        var width = 0;
        var height = 0;
        error = DecodeError.None;

        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var position = 12;
        while (position + 8 <= data.Length)
        {
            var fourCc = data.Slice(position, 4);
            long size = (uint)(data[position + 4] | data[position + 5] << 8 | data[position + 6] << 16 | data[position + 7] << 24);
            if (position + 8L + size > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var chunkSize = (int)size;
            var payloadOffset = position + 8;
            if (fourCc.SequenceEqual("VP8L"u8))
            {
                hasLossless = true;
                losslessOffset = payloadOffset;
                losslessLength = chunkSize;
            }
            else if (fourCc.SequenceEqual("VP8 "u8))
            {
                lossyOffset = payloadOffset;
                lossyLength = chunkSize;
            }
            else if (fourCc.SequenceEqual("ALPH"u8))
            {
                alphaOffset = payloadOffset;
                alphaLength = chunkSize;
            }
            else if (fourCc.SequenceEqual("VP8X"u8))
            {
                if (chunkSize < 10) { error = DecodeError.InvalidData; return false; }
                var payload = data.Slice(payloadOffset, chunkSize);
                width = 1 + (payload[4] | payload[5] << 8 | payload[6] << 16);
                height = 1 + (payload[7] | payload[8] << 8 | payload[9] << 16);
            }

            position = (int)(position + 8L + size + (size & 1));
        }

        if (!hasLossless && lossyLength == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        file = new WebpFile(hasLossless, losslessOffset, losslessLength, lossyOffset, lossyLength, alphaOffset, alphaLength, width, height);
        return true;
    }
}