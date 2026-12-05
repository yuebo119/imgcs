using System.Buffers.Binary;
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Ico")]
[Trait("Category", "ico")]
public class IconMultiSizeTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public void MultiSizeIco_EncodesAllFrames_AndDecodesLargest()
    {
        var source = BuildRgba(32, 32);
        var small = Resize(source, 32, 32, 16, 16);
        var frames = new[]
        {
            new IconFrame(small, 16, 16, 64),
            new IconFrame(source, 32, 32, 128),
        };

        var bound = ImageCodec.GetMaxEncodedSize(frames, ImageFormat.Ico);
        Assert.True(bound > 0);
        var product = new byte[bound];
        Assert.True(ImageCodec.TryEncodeIco(frames, product, out var written, out var error), error.ToString());

        Assert.Equal(ImageFormat.Ico, ImageCodec.DetectFormat(product.AsSpan(0, written)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(product.AsSpan(4)));
        Assert.Equal(16, product[6]);
        Assert.Equal(16, product[7]);
        Assert.Equal(32, product[22]);
        Assert.Equal(32, product[23]);

        var firstOffset = BinaryPrimitives.ReadInt32LittleEndian(product.AsSpan(18));
        var secondOffset = BinaryPrimitives.ReadInt32LittleEndian(product.AsSpan(34));
        Assert.True(product.AsSpan(firstOffset, 8).SequenceEqual(PngSignature));
        Assert.True(product.AsSpan(secondOffset, 8).SequenceEqual(PngSignature));

        Assert.True(ImageCodec.TryDecode(product.AsSpan(0, written), out _, out var info, out var decodeError), decodeError.ToString());
        Assert.Equal(32, info.Width);
        Assert.Equal(32, info.Height);
    }

    [Fact]
    public void MultiSizeCur_WritesPerFrameHotspots()
    {
        var source = BuildRgba(16, 16);
        var frames = new[]
        {
            new IconFrame(source, 8, 8, 32, hotspotX: 1, hotspotY: 2),
            new IconFrame(source, 16, 16, 64, hotspotX: 3, hotspotY: 4),
        };

        var bound = ImageCodec.GetMaxEncodedSize(frames, ImageFormat.Cur);
        Assert.True(bound > 0);
        var product = new byte[bound];
        Assert.True(ImageCodec.TryEncodeCur(frames, product, out var written, out var error), error.ToString());

        Assert.Equal(ImageFormat.Cur, ImageCodec.DetectFormat(product.AsSpan(0, written)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(product.AsSpan(4)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(product.AsSpan(10)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(product.AsSpan(12)));
        Assert.Equal(3, BinaryPrimitives.ReadUInt16LittleEndian(product.AsSpan(26)));
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(product.AsSpan(28)));
    }

    [Fact]
    public void MultiSize_BoundIsExact()
    {
        var source = BuildRgba(16, 16);
        var frames = new[] { new IconFrame(source, 16, 16, 64) };
        var bound = ImageCodec.GetMaxEncodedSize(frames, ImageFormat.Ico);
        Assert.True(bound > 0);

        var product = new byte[bound];
        Assert.True(ImageCodec.TryEncodeIco(frames, product, out var written, out var error), error.ToString());
        Assert.InRange(written, 1, bound);

        var tooSmall = new byte[written - 1];
        Assert.False(ImageCodec.TryEncodeIco(frames, tooSmall, out var required, out var smallError));
        Assert.Equal(EncodeError.DestinationTooSmall, smallError);
        Assert.True(required >= written);
    }

    [Fact]
    public void MultiSize_IsDeterministic()
    {
        var source = BuildRgba(16, 16);
        var frames = new[] { new IconFrame(source, 16, 16, 64) };
        var bound = ImageCodec.GetMaxEncodedSize(frames, ImageFormat.Ico);
        var first = new byte[bound];
        var second = new byte[bound];
        Assert.True(ImageCodec.TryEncodeIco(frames, first, out var firstWritten, out var error), error.ToString());
        Assert.True(ImageCodec.TryEncodeIco(frames, second, out var secondWritten, out error), error.ToString());
        Assert.Equal(firstWritten, secondWritten);
        Assert.Equal(first.AsSpan(0, firstWritten).ToArray(), second.AsSpan(0, secondWritten).ToArray());
    }

    [Fact]
    public void MultiSize_InvalidFrames_AreRejected()
    {
        var source = BuildRgba(16, 16);
        var zeroWidth = new[] { new IconFrame(source, 0, 16, 64) };
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageCodec.GetMaxEncodedSize(zeroWidth, ImageFormat.Ico));
        Assert.False(ImageCodec.TryEncodeIco(zeroWidth, new byte[1024], out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);

        var badStride = new[] { new IconFrame(source, 16, 16, 16) };
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageCodec.GetMaxEncodedSize(badStride, ImageFormat.Ico));
    }

    private static byte[] Resize(byte[] source, int sourceWidth, int sourceHeight, int width, int height)
    {
        var destination = new byte[width * height * 4];
        Assert.True(ImageOps.Resize(new ImageView(source, sourceWidth, sourceHeight, sourceWidth * 4), destination, width, height, width * 4, ResizeOptions.Default, out var error), error.ToString());
        return destination;
    }

    private static byte[] BuildRgba(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = (byte)(i * 11);
            rgba[i * 4 + 1] = (byte)(i * 17);
            rgba[i * 4 + 2] = (byte)(i * 23);
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }
}
