namespace ImgCs.TestKit;

/// <summary>ICC profile 字节构造（IR-02/IR-10 测试用）：header + desc 标签，可指定总长度。</summary>
public static class IccSample
{
    /// <summary>构造带 desc 描述的 profile。总长度不足时按 header 大小补齐。</summary>
    public static byte[] Build(string colorSpace, string description, int totalLength = 0)
    {
        var desc = System.Text.Encoding.ASCII.GetBytes(description);
        var descPayloadLength = 12 + desc.Length + 1;
        var descOffset = 144;
        var minimum = descOffset + descPayloadLength;
        var total = Math.Max(minimum, totalLength);

        var profile = new byte[total];
        WriteUInt32(profile, 0, total);
        profile[12] = (byte)'m';
        profile[13] = (byte)'n';
        profile[14] = (byte)'t';
        profile[15] = (byte)'r';
        for (var i = 0; i < 4; i++) profile[16 + i] = (byte)colorSpace[i];
        profile[20] = (byte)'X';
        profile[21] = (byte)'Y';
        profile[22] = (byte)'Z';
        profile[23] = (byte)' ';
        profile[36] = (byte)'a';
        profile[37] = (byte)'c';
        profile[38] = (byte)'s';
        profile[39] = (byte)'p';

        WriteUInt32(profile, 128, 1);
        profile[132] = (byte)'d';
        profile[133] = (byte)'e';
        profile[134] = (byte)'s';
        profile[135] = (byte)'c';
        WriteUInt32(profile, 136, descOffset);
        WriteUInt32(profile, 140, descPayloadLength);

        profile[144] = (byte)'d';
        profile[145] = (byte)'e';
        profile[146] = (byte)'s';
        profile[147] = (byte)'c';
        WriteUInt32(profile, 152, desc.Length + 1);
        desc.CopyTo(profile.AsSpan(156));

        // 尾部填充为可压缩的规律字节，避免大 profile 被压缩到失真规模。
        for (var i = minimum; i < total; i++) profile[i] = (byte)(i & 0x3F);
        return profile;
    }

    private static void WriteUInt32(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }
}
