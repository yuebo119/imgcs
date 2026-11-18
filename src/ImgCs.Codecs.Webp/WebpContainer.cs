// WebP 容器解析（RIFF）：VP8 / VP8L / VP8X + ALPH 块分派。
namespace ImgCs.Codecs.Webp;

internal sealed class WebpFile
{
    public bool HasLossless;
    public ReadOnlyMemory<byte> LosslessPayload;
    public ReadOnlyMemory<byte> LossyPayload;
    public ReadOnlyMemory<byte> AlphaPayload;
    public int Width;
    public int Height;
}

internal static class WebpContainer
{
    public static bool TryParse(ReadOnlySpan<byte> data, byte[] owned, out WebpFile file, out DecodeError error)
    {
        file = new WebpFile();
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
            var size = data[position + 4] | data[position + 5] << 8 | data[position + 6] << 16 | data[position + 7] << 24;
            if (size < 0 || position + 8 + size > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var payload = data.Slice(position + 8, size);
            if (fourCc.SequenceEqual("VP8L"u8))
            {
                file.HasLossless = true;
                file.LosslessPayload = payload.ToArray();
            }
            else if (fourCc.SequenceEqual("VP8 "u8))
            {
                file.LossyPayload = payload.ToArray();
            }
            else if (fourCc.SequenceEqual("ALPH"u8))
            {
                file.AlphaPayload = payload.ToArray();
            }
            else if (fourCc.SequenceEqual("VP8X"u8))
            {
                if (size < 10) { error = DecodeError.InvalidData; return false; }
                file.Width = 1 + (payload[4] | payload[5] << 8 | payload[6] << 16);
                file.Height = 1 + (payload[7] | payload[8] << 8 | payload[9] << 16);
            }

            position += 8 + size + (size & 1);
        }

        _ = owned;
        if (!file.HasLossless && file.LossyPayload.Length == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        return true;
    }
}
