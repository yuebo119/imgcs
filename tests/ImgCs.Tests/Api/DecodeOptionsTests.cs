using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class DecodeOptionsTests
{
    [Fact]
    public void PixelFormat_UndefinedValue_ThrowsAtConstruction()
    {
        // 审计修复锁定（2026-12-14）：PixelFormat 曾无 OptionGuard，未定义值延后到门面才拒。
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new DecodeOptions { PixelFormat = (PixelFormat)99 });
    }

    [Fact]
    public void Default_EqualsDefaultStructAndUsesHardLimits()
    {
        var options = DecodeOptions.Default;
        Assert.Equal(default, options);
        Assert.Equal(65535, options.MaxEdge);
        Assert.Equal(100_000_000, options.MaxPixels);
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
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { MaxEdge = DecodeOptions.Default.MaxEdge + 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { MaxInputBytes = (long)int.MaxValue + 1 });

        // ADR-035：MaxPixels 的 init 上限放宽到绝对上限；是否生效由 AllowAboveDefaultPixels 决定。
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { MaxPixels = 500_000_001 });
        var aboveDefault = new DecodeOptions { MaxPixels = 200_000_000 };
        Assert.False(aboveDefault.IsValid(16384, 8192));
        var relaxed = new DecodeOptions { AllowAboveDefaultPixels = true, MaxPixels = 200_000_000 };
        Assert.True(relaxed.IsValid(16384, 8192));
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
