// VP8 布尔编码与模式树的对拍回归：WriteTree 与 ReadTree 在全部 KfYMode 叶值上必须互逆。
using ImgCs.Codecs.Webp.Vp8;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
public class Vp8RangeCoderTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void KfYModeTree_RoundTripsEachValue(int value)
    {
        var buffer = new byte[64];
        var encoder = new Vp8RangeEncoder(buffer, 0);
        encoder.WriteTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb, value);
        var length = encoder.Flush();

        var decoder = new Vp8BoolDecoder(buffer, 0, length);
        Assert.Equal(value, decoder.ReadTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void BModeTree_RoundTripsEachValue(int value)
    {
        var probabilities = Vp8Tables.KfBModeProb.AsSpan(0, 9);
        var buffer = new byte[64];
        var encoder = new Vp8RangeEncoder(buffer, 0);
        encoder.WriteTree(Vp8Tables.BModeTree, probabilities, value);
        var length = encoder.Flush();

        var decoder = new Vp8BoolDecoder(buffer, 0, length);
        Assert.Equal(value, decoder.ReadTree(Vp8Tables.BModeTree, probabilities));
    }
}
