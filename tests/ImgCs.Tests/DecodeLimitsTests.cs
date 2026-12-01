using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class DecodeLimitsTests
{
    [Fact]
    public void Default_MatchesHardLimits()
    {
        var limits = DecodeLimits.Default;
        Assert.Equal(ImageLimits.MaxEdge, limits.MaxEdge);
        Assert.Equal(ImageLimits.MaxPixels, limits.MaxPixels);
        Assert.Equal(int.MaxValue, limits.MaxInputBytes);
    }

    [Fact]
    public void Limits_CanOnlyTightenHardMaximums()
    {
        var limits = new DecodeLimits
        {
            MaxEdge = 4096,
            MaxPixels = 1_000_000,
            MaxInputBytes = 1024,
        };

        Assert.Equal(4096, limits.MaxEdge);
        Assert.Equal(1_000_000, limits.MaxPixels);
        Assert.Equal(1024, limits.MaxInputBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeLimits { MaxEdge = ImageLimits.MaxEdge + 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeLimits { MaxPixels = ImageLimits.MaxPixels + 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeLimits { MaxInputBytes = (long)int.MaxValue + 1 });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Limits_RejectNonPositiveMaximums(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeLimits { MaxEdge = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeLimits { MaxPixels = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeLimits { MaxInputBytes = value });
    }

    [Fact]
    public void IsValid_EnforcesTightenedBoundariesWithoutOverflow()
    {
        var limits = new DecodeLimits { MaxEdge = 100, MaxPixels = 1000 };
        Assert.True(limits.IsValid(100, 10));
        Assert.False(limits.IsValid(101, 1));
        Assert.False(limits.IsValid(100, 11));
        Assert.False(limits.IsValid(0, 1));
        Assert.False(limits.IsValid(int.MaxValue, int.MaxValue));
    }
}
