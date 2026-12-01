using ImgCs.Core;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class DecodeOptionsTests
{
    [Fact]
    public void Default_UsesDefaultLimitsAndIsSingleton()
    {
        Assert.Same(DecodeOptions.Default, DecodeOptions.Default);
        Assert.Same(DecodeLimits.Default, DecodeOptions.Default.Limits);
    }

    [Fact]
    public void Limits_NullIsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new DecodeOptions { Limits = null! });
    }

    [Fact]
    public void DecodeContext_SnapshotsLimits()
    {
        var options = new DecodeOptions
        {
            Limits = new DecodeLimits { MaxEdge = 100, MaxPixels = 1000, MaxInputBytes = 2048 },
        };

        var context = DecodeContext.From(options);
        Assert.Equal(100, context.MaxEdge);
        Assert.Equal(1000L, context.MaxPixels);
        Assert.Equal(2048L, context.MaxInputBytes);
        Assert.True(context.IsValid(100, 10));
        Assert.False(context.IsValid(101, 1));
        Assert.True(context.IsInputLengthValid(2048));
        Assert.False(context.IsInputLengthValid(2049));
    }

    [Fact]
    public void DecodeContext_NullUsesDefaults()
    {
        var context = DecodeContext.From(null);
        Assert.Equal(ImageLimits.MaxEdge, context.MaxEdge);
        Assert.Equal(ImageLimits.MaxPixels, context.MaxPixels);
        Assert.Equal(int.MaxValue, context.MaxInputBytes);
    }
}
