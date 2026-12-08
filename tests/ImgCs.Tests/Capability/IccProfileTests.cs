// IR-10（ADR-035）：ICC header 摘要只读色彩空间、描述与有效性，不做色彩转换。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Metadata")]
public class IccProfileTests
{
    [Fact]
    public void RgbProfile_ReadsColorSpaceAndDescription()
    {
        var profile = BuildProfile("RGB ", "sRGB IEC61966-2.1");
        var info = ImageCodec.ReadIccProfileInfo(profile);
        Assert.True(info.IsValid);
        Assert.Equal(IccColorSpace.Rgb, info.ColorSpace);
        Assert.Equal("sRGB IEC61966-2.1", info.Description);
    }

    [Fact]
    public void CmykProfile_ReportsCmyk()
    {
        var info = ImageCodec.ReadIccProfileInfo(BuildProfile("CMYK", "Coated FOGRA39"));
        Assert.True(info.IsValid);
        Assert.Equal(IccColorSpace.Cmyk, info.ColorSpace);
    }

    [Fact]
    public void GrayProfile_ReportsGray()
    {
        var info = ImageCodec.ReadIccProfileInfo(BuildProfile("GRAY", "Gray Gamma 2.2"));
        Assert.True(info.IsValid);
        Assert.Equal(IccColorSpace.Gray, info.ColorSpace);
    }

    [Fact]
    public void UnknownColorSpace_IsValidWithUnknown()
    {
        var info = ImageCodec.ReadIccProfileInfo(BuildProfile("XYZ ", "Lab identity"));
        Assert.True(info.IsValid);
        Assert.Equal(IccColorSpace.Unknown, info.ColorSpace);
    }

    [Fact]
    public void MalformedProfile_ReturnsInvalidWithoutThrowing()
    {
        Assert.Equal(IccProfileInfo.Invalid, ImageCodec.ReadIccProfileInfo([]));
        Assert.Equal(IccProfileInfo.Invalid, ImageCodec.ReadIccProfileInfo(new byte[20]));

        var brokenSignature = BuildProfile("RGB ", "sRGB");
        brokenSignature[36] = (byte)'x';
        Assert.False(ImageCodec.ReadIccProfileInfo(brokenSignature).IsValid);

        var brokenSize = BuildProfile("RGB ", "sRGB");
        brokenSize[0] = 0xFF;
        brokenSize[1] = 0xFF;
        brokenSize[2] = 0xFF;
        brokenSize[3] = 0xFF;
        Assert.False(ImageCodec.ReadIccProfileInfo(brokenSize).IsValid);
    }

    private static byte[] BuildProfile(string colorSpace, string description)
    {
        var desc = System.Text.Encoding.ASCII.GetBytes(description);
        var descPayloadLength = 12 + desc.Length + 1;
        var descOffset = 144;
        var total = descOffset + descPayloadLength;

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

        WriteUInt32(profile, 128, 1); // tag 数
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
