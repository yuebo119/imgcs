// TP10（P0-G07、P1-G04/G05、T-G12/G19/G21）：尺寸口径一次对齐的锁定用例。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class Tp10SizeConsistencyTests
{
    [Theory]
    [InlineData(ImageFormat.Tga)]
    [InlineData(ImageFormat.Bmp)]
    [InlineData(ImageFormat.Qoi)]
    [InlineData(ImageFormat.Pbm)]
    [InlineData(ImageFormat.Gif)]
    public void GetMaxEncodedSize_LargeDimensions_DoesNotWrapNegative(ImageFormat format)
    {
        // 默认上限 1 亿像素内取 10000x10000（1 亿像素）：
        // 旧 int 公式在此尺寸已回绕为负，新 long 公式应返回正上限。
        var size = ImageCodec.GetMaxEncodedSize(10000, 10000, format);
        Assert.True(size > 0, $"{format} 上界回绕为负：{size}");
    }

    [Fact]
    public void GetMaxEncodedSize_AboveDefaultPixels_Throws()
    {
        // D4：1 亿~5 亿像素区间与 TryEncode 同口径拒绝（上界不提供不可用承诺）。
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageCodec.GetMaxEncodedSize(20000, 10000, ImageFormat.Png));
    }

    [Fact]
    public void DecodeOptions_EffectiveValueEquality()
    {
        var explicitEdge = new DecodeOptions { MaxEdge = 65535 };
        Assert.True(DecodeOptions.Default.Equals(explicitEdge));
        Assert.Equal(DecodeOptions.Default.GetHashCode(), explicitEdge.GetHashCode());

        var explicitInput = new DecodeOptions { MaxInputBytes = int.MaxValue };
        Assert.True(DecodeOptions.Default.Equals(explicitInput));
        Assert.Equal(DecodeOptions.Default.GetHashCode(), explicitInput.GetHashCode());

        var tighter = new DecodeOptions { MaxEdge = 1024 };
        Assert.False(DecodeOptions.Default.Equals(tighter));
    }

    [Fact]
    public void DecodeFloat_WorkingSetBudget_RejectsOversize()
    {
        // T-G12：float 域工作集预算（16 B/像素估算）低于需求时拒绝。
        var rgba = new float[4 * 4 * 4];
        for (var i = 0; i < rgba.Length; i++) rgba[i] = 0.5f;
        var buffer = new byte[ImageCodec.GetMaxEncodedSizeFloat(4, 4, ImageFormat.Tiff)];
        Assert.True(ImageCodec.TryEncodeFloat(rgba, 4, 4, 16, TiffFloatEncodeOptions.Default, buffer, out var written, out var error), error.ToString());

        var options = new DecodeOptions { MaxWorkingSetBytes = 8 };
        Assert.False(ImageCodec.TryDecodeFloat(buffer.AsSpan(0, written), out _, out _, out var decodeError, options));
        Assert.Equal(DecodeError.DimensionTooLarge, decodeError);
    }
}
