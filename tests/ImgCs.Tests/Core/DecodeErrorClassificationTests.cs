// 解码错误分类（任务 O-14）：7 个错误值各有明确归属，扩展方法替代调用方 switch。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
public class DecodeErrorClassificationTests
{
    [Theory]
    [InlineData(DecodeError.InvalidSignature, true, false)]
    [InlineData(DecodeError.Truncated, true, false)]
    [InlineData(DecodeError.InvalidData, true, false)]
    [InlineData(DecodeError.Incomplete, true, false)]
    [InlineData(DecodeError.DimensionTooLarge, false, true)]
    [InlineData(DecodeError.DestinationTooSmall, false, true)]
    [InlineData(DecodeError.UnsupportedFeature, false, false)]
    public void Classification_MatchesTable(DecodeError error, bool isInput, bool isResource)
    {
        Assert.Equal(isInput, error.IsInputError());
        Assert.Equal(isResource, error.IsResourceError());
    }

    [Fact]
    public void None_IsNeitherInputNorResource()
    {
        Assert.False(DecodeError.None.IsInputError());
        Assert.False(DecodeError.None.IsResourceError());
    }
}
