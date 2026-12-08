namespace ImgCs;

/// <summary>
/// ICC profile 的 header 摘要读取（ADR-035，IR-10）。只读 128 字节 header 与描述标签，
/// 不做色彩转换、CMM 与完整校验；损坏输入返回 <see cref="IccProfileInfo.Invalid"/> 而不抛异常。
/// </summary>
internal static class IccProfileReader
{
    private const int HeaderSize = 128;

    /// <summary>读取 header 摘要。长度不足、字节序标记或 <c>acsp</c> 签名不符时返回无效。</summary>
    public static IccProfileInfo Read(ReadOnlySpan<byte> profile)
    {
        if (profile.Length < HeaderSize + 4) return IccProfileInfo.Invalid;

        var declared = ReadUInt32(profile, 0);
        if (declared < HeaderSize || declared > profile.Length) return IccProfileInfo.Invalid;
        if (!profile.Slice(36, 4).SequenceEqual("acsp"u8)) return IccProfileInfo.Invalid;

        var colorSpace = profile.Slice(16, 4) switch
        {
            [0x52, 0x47, 0x42, 0x20] => IccColorSpace.Rgb,    // "RGB "
            [0x43, 0x4D, 0x59, 0x4B] => IccColorSpace.Cmyk,   // "CMYK"
            [0x47, 0x52, 0x41, 0x59] => IccColorSpace.Gray,   // "GRAY"
            _ => IccColorSpace.Unknown,
        };

        var description = ReadDescription(profile, (int)declared);
        return new IccProfileInfo(true, colorSpace, description);
    }

    /// <summary>tag 表读取：在 <c>desc</c> 或 <c>mluc</c> 标签中取描述，取不到返回 null。</summary>
    private static string? ReadDescription(ReadOnlySpan<byte> profile, int declaredLength)
    {
        var tagCount = ReadUInt32(profile, HeaderSize);
        if (tagCount == 0 || tagCount > 1024) return null;
        var tableEnd = HeaderSize + 4 + (long)tagCount * 12;
        if (tableEnd > declaredLength) return null;

        for (var i = 0; i < tagCount; i++)
        {
            var entry = HeaderSize + 4 + i * 12;
            var signature = profile.Slice(entry, 4);
            if (!signature.SequenceEqual("desc"u8) && !signature.SequenceEqual("mluc"u8)) continue;

            var offset = ReadUInt32(profile, entry + 4);
            var size = ReadUInt32(profile, entry + 8);
            if (offset < (uint)HeaderSize || size < 8 || offset + (long)size > declaredLength) continue;

            var payload = profile.Slice((int)offset, (int)size);
            return signature.SequenceEqual("desc"u8)
                ? ReadTextDescription(payload)
                : ReadMultiLocalizedDescription(payload);
        }

        return null;
    }

    /// <summary><c>desc</c> 类型：type(4) + reserved(4) + ASCII 计数(4) + 字符串。</summary>
    private static string? ReadTextDescription(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 12) return null;
        var count = ReadUInt32(payload, 8);
        if (count == 0 || 12 + (long)count > payload.Length) return null;
        return TrimAscii(payload.Slice(12, (int)count));
    }

    /// <summary>
    /// <c>mluc</c> 类型：type(4) + reserved(4) + 记录数(4) + 记录大小(4) + 记录表（语言、长度、偏移）。
    /// 取第一条记录；UTF-16BE 文本按基本拉丁区解码，避免引入编码依赖。
    /// </summary>
    private static string? ReadMultiLocalizedDescription(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 16) return null;
        var recordCount = ReadUInt32(payload, 8);
        var recordSize = ReadUInt32(payload, 12);
        if (recordCount == 0 || recordSize < 12 || 16 + (long)recordCount * recordSize > payload.Length) return null;

        var length = ReadUInt32(payload, 20);
        var offset = ReadUInt32(payload, 24);
        if (length == 0 || offset + (long)length > payload.Length) return null;

        var text = payload.Slice((int)offset, (int)length);
        var chars = new char[text.Length / 2];
        var count = 0;
        for (var i = 0; i + 1 < text.Length; i += 2)
        {
            var value = (char)((text[i] << 8) | text[i + 1]);
            if (value == 0) break;
            chars[count++] = value;
        }

        return count == 0 ? null : new string(chars, 0, count);
    }

    private static string? TrimAscii(ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf((byte)0);
        if (end < 0) end = data.Length;
        while (end > 0 && (data[end - 1] == (byte)' ' || data[end - 1] == (byte)'\n' || data[end - 1] == (byte)'\r'))
        {
            end--;
        }

        return end == 0 ? null : System.Text.Encoding.ASCII.GetString(data[..end]);
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];
}
