using ImgCs.Primitives.Pixels;
using Xunit;

namespace ImgCs.Tests;

/// <summary>
/// OrientationTransform 的八方向逐像素锁定：参考映射独立写在测试里（EXIF 2.32 §4.6.4.1.4），
/// 覆盖块转置的边界（非 16 倍数、单像素、多块）与非 4 字节像素。
/// </summary>
[Trait("Category", "Orientation")]
public class OrientationTransformTests
{
    [Theory]
    [InlineData(2, 1, 1, 4)]
    [InlineData(3, 1, 17, 4)]
    [InlineData(4, 17, 1, 4)]
    [InlineData(5, 16, 16, 4)]
    [InlineData(6, 17, 13, 4)]
    [InlineData(7, 31, 7, 4)]
    [InlineData(8, 33, 35, 4)]
    [InlineData(5, 17, 13, 1)]
    [InlineData(6, 17, 13, 3)]
    [InlineData(7, 31, 7, 1)]
    [InlineData(8, 33, 35, 3)]
    public void Apply_MatchesReferenceMapping(int orientation, int width, int height, int bytesPerPixel)
    {
        var source = BuildSource(width, height, bytesPerPixel);
        var swaps = orientation is 5 or 6 or 7 or 8;
        var destinationWidth = swaps ? height : width;
        var destinationHeight = swaps ? width : height;
        var destination = new byte[destinationWidth * destinationHeight * bytesPerPixel];

        OrientationTransform.Apply(
            source, width * bytesPerPixel, destination, destinationWidth * bytesPerPixel,
            width, height, bytesPerPixel, orientation);

        for (var y = 0; y < destinationHeight; y++)
        {
            for (var x = 0; x < destinationWidth; x++)
            {
                var (sourceX, sourceY) = Reference(orientation, x, y, width, height);
                for (var b = 0; b < bytesPerPixel; b++)
                {
                    Assert.Equal(
                        source[(sourceY * width + sourceX) * bytesPerPixel + b],
                        destination[(y * destinationWidth + x) * bytesPerPixel + b]);
                }
            }
        }
    }

    /// <summary>目标 (x,y) 对应的源坐标，直接按 EXIF 定义书写。</summary>
    private static (int X, int Y) Reference(int orientation, int x, int y, int width, int height) => orientation switch
    {
        2 => (width - 1 - x, y),
        3 => (width - 1 - x, height - 1 - y),
        4 => (x, height - 1 - y),
        5 => (y, x),
        6 => (y, height - 1 - x),
        7 => (width - 1 - y, height - 1 - x),
        8 => (width - 1 - y, x),
        _ => (x, y),
    };

    private static byte[] BuildSource(int width, int height, int bytesPerPixel)
    {
        var source = new byte[width * height * bytesPerPixel];
        for (var i = 0; i < source.Length; i++)
        {
            source[i] = (byte)((i * 37 + 11) & 0xFF);
        }

        return source;
    }
}
