// IR-01（ADR-035）：PNG eXIf 与 WebP EXIF 的方向在解码与读头同时生效。
// 期望映射用手工公式构造：8 个方向逐一核对读头尺寸与解码像素。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Metadata")]
public class OrientationPngWebpTests
{
    private const int Width = 4;
    private const int Height = 2;

    public static TheoryData<int> Orientations => new() { 2, 3, 4, 5, 6, 7, 8 };

    [Theory]
    [MemberData(nameof(Orientations))]
    public void Png_Orientation_RotatesPixelsAndHeader(int orientation)
    {
        var png = MetadataSamples.InsertPngChunk(EncodePng(), "eXIf", MetadataSamples.BuildExifTiff(orientation));
        AssertOrientation(png, orientation);
    }

    [Theory]
    [MemberData(nameof(Orientations))]
    public void Webp_Orientation_RotatesPixelsAndHeader(int orientation)
    {
        var webp = MetadataSamples.InsertWebpExif(EncodeWebp(), orientation);
        AssertOrientation(webp, orientation);
    }

    [Fact]
    public void Png_OrientationOne_KeepsBytesAndDimensions()
    {
        var plain = EncodePng();
        var withExif = MetadataSamples.InsertPngChunk(plain, "eXIf", MetadataSamples.BuildExifTiff(1));
        var options = new DecodeOptions { ApplyOrientation = true };
        Assert.True(ImageCodec.TryDecode(withExif, out var rotated, out var rotatedInfo, out var error, options), error.ToString());
        Assert.True(ImageCodec.TryDecode(plain, out var source, out var sourceInfo, out var sourceError), sourceError.ToString());
        Assert.Equal(sourceInfo.Width, rotatedInfo.Width);
        Assert.Equal(sourceInfo.Height, rotatedInfo.Height);
        Assert.True(source.AsSpan().SequenceEqual(rotated));
    }

    [Fact]
    public void Png_LargeIcc_ReadHeaderDoesNotInflateProfile()
    {
        // IR-01 风险项：读头只扫 eXIf，不触发 iCCP 解压；损坏的 iCCP 不应影响方向读取。
        var png = MetadataSamples.InsertPngChunk(EncodePng(), "iCCP", BuildBrokenIccp());
        png = MetadataSamples.InsertPngChunk(png, "eXIf", MetadataSamples.BuildExifTiff(6));
        var options = new DecodeOptions { ApplyOrientation = true };

        Assert.True(ImageCodec.TryReadInfo(png, out var info, out var error, options), error.ToString());
        Assert.Equal(Height, info.Width);
        Assert.Equal(Width, info.Height);

        Assert.True(ImageCodec.TryDecode(png, out var pixels, out var decodedInfo, out var decodeError, options), decodeError.ToString());
        Assert.Equal(Height, decodedInfo.Width);
        Assert.Equal(Width, decodedInfo.Height);
        Assert.Equal(Width * Height * 4, pixels.Length);
    }

    [Fact]
    public void OrientationDisabled_KeepsSourcePixels()
    {
        var png = MetadataSamples.InsertPngChunk(EncodePng(), "eXIf", MetadataSamples.BuildExifTiff(6));
        Assert.True(ImageCodec.TryDecode(png, out var plain, out var plainInfo, out var error), error.ToString());
        Assert.True(ImageCodec.TryDecode(EncodePng(), out var source, out var sourceInfo, out var sourceError), sourceError.ToString());
        Assert.Equal(sourceInfo.Width, plainInfo.Width);
        Assert.Equal(sourceInfo.Height, plainInfo.Height);
        Assert.True(source.AsSpan().SequenceEqual(plain));
    }

    private static void AssertOrientation(byte[] encoded, int orientation)
    {
        var options = new DecodeOptions { ApplyOrientation = true };
        Assert.True(ImageCodec.TryDecode(encoded, out var rotated, out var rotatedInfo, out var error, options), error.ToString());
        Assert.True(ImageCodec.TryReadInfo(encoded, out var headInfo, out var headError, options), headError.ToString());

        var swaps = orientation >= 5;
        var expectedWidth = swaps ? Height : Width;
        var expectedHeight = swaps ? Width : Height;
        Assert.Equal(expectedWidth, rotatedInfo.Width);
        Assert.Equal(expectedHeight, rotatedInfo.Height);
        Assert.Equal(expectedWidth, headInfo.Width);
        Assert.Equal(expectedHeight, headInfo.Height);

        Assert.True(ImageCodec.TryDecode(encoded, out var plain, out var plainInfo, out var plainError), plainError.ToString());
        Assert.Equal(Width, plainInfo.Width);
        Assert.Equal(Height, plainInfo.Height);

        var stride = rotatedInfo.Width * 4;
        var sourceStride = Width * 4;
        for (var y = 0; y < rotatedInfo.Height; y++)
        {
            for (var x = 0; x < rotatedInfo.Width; x++)
            {
                var (sourceX, sourceY) = InverseMap(orientation, x, y);
                var expected = plain.AsSpan(sourceY * sourceStride + sourceX * 4, 4);
                var actual = rotated.AsSpan(y * stride + x * 4, 4);
                Assert.True(expected.SequenceEqual(actual), $"方向 {orientation} 像素 ({x},{y}) 不匹配");
            }
        }
    }

    /// <summary>目标坐标 (x,y) 对应的源坐标。5..8 的目标尺寸已互换。</summary>
    private static (int X, int Y) InverseMap(int orientation, int x, int y) => orientation switch
    {
        1 => (x, y),
        2 => (Width - 1 - x, y),
        3 => (Width - 1 - x, Height - 1 - y),
        4 => (x, Height - 1 - y),
        5 => (y, x),
        6 => (y, Height - 1 - x),
        7 => (Width - 1 - y, Height - 1 - x),
        8 => (Width - 1 - y, x),
        _ => (x, y),
    };

    private static byte[] EncodePng()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 7);
        var png = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, PngEncodeOptions.Default, png, out var written, out var error), error.ToString());
        return png.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeWebp()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 7);
        var webp = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, webp, out var written, out var error), error.ToString());
        return webp.AsSpan(0, written).ToArray();
    }

    /// <summary>iCCP 载荷：profile 名 + 0 + 压缩方法 0 + 非 zlib 数据（解压必失败）。</summary>
    private static byte[] BuildBrokenIccp() =>
        [.. "sRGB"u8, 0, 0, 0x01, 0x02, 0x03, 0x04, 0x05];
}
