using ImgCs.TestKit;
using TinyEXR;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Exr")]
[Trait("Category", "exr")]
public class ExrTiledTests
{
    private const int Width = 8;
    private const int Height = 6;

    [Theory]
    [InlineData(ExrCompression.None)]
    [InlineData(ExrCompression.Rle)]
    [InlineData(ExrCompression.Zips)]
    [InlineData(ExrCompression.Zip)]
    public void Half_Tiled_RoundTrips(ExrCompression compression)
    {
        var source = BuildSource();
        var encoded = TiledExrWriter.Write(source, Width, Height, Width * 4, ExrPixelType.Half, compression, 4, 3);

        Assert.True(ImageCodec.TryDecodeFloat(encoded, out var decoded, out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Exr, info.Format);
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
        Assert.Equal(16, info.BitsPerChannel);
        Assert.True(info.HasAlpha);

        for (var i = 0; i < source.Length; i++)
        {
            Assert.Equal(RoundToHalf(source[i]), decoded[i]);
        }
    }

    [Theory]
    [InlineData(ExrCompression.None)]
    [InlineData(ExrCompression.Rle)]
    [InlineData(ExrCompression.Zips)]
    [InlineData(ExrCompression.Zip)]
    public void Float_Tiled_WithPartialEdgeTiles_RoundTrips(ExrCompression compression)
    {
        // 8×6 配 4×4：横向整除、纵向边缘 tile 只有 2 行，覆盖裁剪分支。
        var source = BuildSource();
        var encoded = TiledExrWriter.Write(source, Width, Height, Width * 4, ExrPixelType.Float, compression, 4, 4);

        Assert.True(ImageCodec.TryDecodeFloat(encoded, out var decoded, out var info, out var error), error.ToString());
        Assert.Equal(32, info.BitsPerChannel);
        Assert.Equal(source, decoded);
    }

    [Fact]
    public void Tiled_RgbWithoutAlpha_SetsOpaqueAlpha()
    {
        var source = BuildSource();
        var encoded = TiledExrWriter.Write(
            source, Width, Height, Width * 4, ExrPixelType.Float, ExrCompression.Zips, 4, 3, includeAlpha: false);

        Assert.True(ImageCodec.TryDecodeFloat(encoded, out var decoded, out var info, out var error), error.ToString());
        Assert.False(info.HasAlpha);

        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(source[i * 4], decoded[i * 4]);
            Assert.Equal(source[i * 4 + 1], decoded[i * 4 + 1]);
            Assert.Equal(source[i * 4 + 2], decoded[i * 4 + 2]);
            Assert.Equal(1f, decoded[i * 4 + 3]);
        }
    }

    [Fact]
    public void Tiled_TryReadInfo_ReportsWindow()
    {
        var encoded = TiledExrWriter.Write(
            BuildSource(), Width, Height, Width * 4, ExrPixelType.Half, ExrCompression.Zip, 4, 3);

        Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(ImageFormat.Exr, info.Format);
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
        Assert.Equal(16, info.BitsPerChannel);
    }

    [Fact]
    public void Tiled_MipmapLevels_Unsupported()
    {
        var encoded = TiledExrWriter.Write(
            BuildSource(), Width, Height, Width * 4, ExrPixelType.Half, ExrCompression.Zips, 4, 3, levelMode: 1);

        Assert.False(ImageCodec.TryDecodeFloat(encoded, out _, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void Tiled_TileCoordinateOutOfRange_Invalid()
    {
        var encoded = TiledExrWriter.Write(
            BuildSource(), Width, Height, Width * 4, ExrPixelType.Half, ExrCompression.None, 4, 3, firstTileXOverride: 7);

        Assert.False(ImageCodec.TryDecodeFloat(encoded, out _, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void Tiled_Truncated_FailsWithoutThrowing()
    {
        var encoded = TiledExrWriter.Write(
            BuildSource(), Width, Height, Width * 4, ExrPixelType.Float, ExrCompression.Zip, 4, 3);

        foreach (var cut in new[] { 8, encoded.Length / 2, encoded.Length - 1 })
        {
            Assert.False(ImageCodec.TryDecodeFloat(encoded.AsSpan(0, cut), out _, out _, out var error));
            Assert.NotEqual(DecodeError.None, error);
        }
    }

    /// <summary>
    /// 手工构造的 tiled 流结构须被独立实现接受：oracle 读取成功即证明 tiles 属性、
    /// 块表与块内布局符合公开格式说明，而不是只与本库解码器自洽。
    /// </summary>
    [Fact]
    public void TiledStream_IsReadableByOracle()
    {
        var source = BuildSource();
        var encoded = TiledExrWriter.Write(
            source, Width, Height, Width * 4, ExrPixelType.Float, ExrCompression.Zip, 4, 3);

        var result = Exr.LoadEXRFromMemory(encoded, out var decoded, out var width, out var height);
        Assert.Equal(ExrResult.Success, result);
        Assert.Equal(Width, width);
        Assert.Equal(Height, height);
        Assert.Equal(source, decoded);
    }

    private static float[] BuildSource()
    {
        var rgba = new float[Width * Height * 4];
        for (var i = 0; i < Width * Height; i++)
        {
            rgba[i * 4] = (i % 16) * 0.25f - 1f;
            rgba[i * 4 + 1] = (i % 8) * 0.5f;
            rgba[i * 4 + 2] = (i % 4) * 0.125f;
            rgba[i * 4 + 3] = 1f;
        }

        return rgba;
    }

    private static float RoundToHalf(float value) =>
        (float)BitConverter.Int16BitsToHalf(BitConverter.HalfToInt16Bits((Half)value));
}
