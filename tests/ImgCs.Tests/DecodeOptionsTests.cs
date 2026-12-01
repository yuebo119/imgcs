using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class DecodeOptionsTests
{
    [Fact]
    public void Default_EqualsDefaultStructAndUsesHardLimits()
    {
        var options = DecodeOptions.Default;
        Assert.Equal(default, options);
        Assert.Equal(ImageLimits.MaxEdge, options.MaxEdge);
        Assert.Equal(ImageLimits.MaxPixels, options.MaxPixels);
        Assert.Equal(int.MaxValue, options.MaxInputBytes);
    }

    [Fact]
    public void Options_CanOnlyTightenHardMaximums()
    {
        var options = new DecodeOptions
        {
            MaxEdge = 4096,
            MaxPixels = 1_000_000,
            MaxInputBytes = 1024,
        };

        Assert.Equal(4096, options.MaxEdge);
        Assert.Equal(1_000_000, options.MaxPixels);
        Assert.Equal(1024, options.MaxInputBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { MaxEdge = ImageLimits.MaxEdge + 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { MaxPixels = ImageLimits.MaxPixels + 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { MaxInputBytes = (long)int.MaxValue + 1 });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Options_RejectNonPositiveMaximums(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { MaxEdge = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { MaxPixels = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { MaxInputBytes = value });
    }

    [Fact]
    public void IsValid_EnforcesTightenedBoundariesWithoutOverflow()
    {
        var options = new DecodeOptions { MaxEdge = 100, MaxPixels = 1000, MaxInputBytes = 2048 };
        Assert.True(options.IsValid(100, 10));
        Assert.False(options.IsValid(101, 1));
        Assert.False(options.IsValid(100, 11));
        Assert.False(options.IsValid(0, 1));
        Assert.False(options.IsValid(int.MaxValue, int.MaxValue));
        Assert.True(options.IsInputLengthValid(2048));
        Assert.False(options.IsInputLengthValid(2049));
    }
}
