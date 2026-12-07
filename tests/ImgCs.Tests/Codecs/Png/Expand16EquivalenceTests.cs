// 16 位展开内核（BL-144）与标量归一化的等价性：全值域归一化公式 + 随机行逐字节对拍。
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Png.Kernels;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Png")]
public class Expand16EquivalenceTests
{
    // 与内核守卫一致：x64 走 SSSE3，ARM64 走 AdvSimd。
    private static bool SimdSupported => Ssse3.IsSupported || AdvSimd.IsSupported;

    [Fact]
    public void Divide65535ShiftForm_MatchesIntegerDivisionOverFullDomain()
    {
        // (n + (n>>16) + 1) >> 16 == n / 65535，n = v*255+32767，v 覆盖全部 65536 个 16 位样本。
        for (var v = 0; v < 65536; v++)
        {
            var n = v * 255 + 32767;
            var expected = n / 65535;
            var actual = (n + (n >> 16) + 1) >> 16;
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(1921)] // 含尾像素（非 8 倍数）
    [InlineData(1920)]
    [InlineData(8)]
    [InlineData(7)]
    public void Rgb48ToRgba_MatchesScalarReference(int width)
    {
        var random = new Random(0xBEEF);
        var source = new byte[width * 6];
        random.NextBytes(source);
        // 边界样本：全 0、全 1、0x7FFF、0x8000、0xFFFF 覆盖被写入行首
        for (var k = 0; k < 5 && k * 6 + 5 < source.Length; k++)
        {
            var sample = k switch { 0 => 0x0000, 1 => 0x0001, 2 => 0x7FFF, 3 => 0x8000, _ => 0xFFFF };
            source[k * 6] = (byte)(sample >> 8);
            source[k * 6 + 1] = (byte)sample;
        }

        var destination = new byte[width * 4];
        var handled = Expand16.Rgb48ToRgba(source, width, destination);

        // 内核用通用 Vector128.Shuffle（x64 映射 pshufb、ARM64 映射 tbl）实现；
        // 无 SIMD 的平台按契约返回 0，由调用方走标量。断言的是内核能力契约：
        // 有 SIMD 时处理完整 8 像素批，否则不处理任何像素。
        Assert.Equal(SimdSupported ? width - width % 8 : 0, handled);
        for (var i = 0; i < handled; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                var value = (source[i * 6 + c * 2] << 8) | source[i * 6 + c * 2 + 1];
                var expected = (byte)((value * 255 + 32767) / 65535);
                Assert.Equal(expected, destination[i * 4 + c]);
            }

            Assert.Equal(255, destination[i * 4 + 3]);
        }
    }

    [Theory]
    [InlineData(1921)]
    [InlineData(64)]
    [InlineData(5)]
    public void Gray16ToRgba_MatchesScalarReference(int width)
    {
        var random = new Random(0x5EED);
        var source = new byte[width * 2];
        random.NextBytes(source);
        var destination = new byte[width * 4];

        var handled = Expand16.Gray16ToRgba(source, width, destination);

        // 同 Rgb48：无 SIMD 时内核返回 0（调用方走标量），有 SIMD 时处理完整 8 像素批。
        Assert.Equal(SimdSupported ? width - width % 8 : 0, handled);
        for (var i = 0; i < handled; i++)
        {
            var value = (source[i * 2] << 8) | source[i * 2 + 1];
            var expected = (byte)((value * 255 + 32767) / 65535);
            Assert.Equal(expected, destination[i * 4]);
            Assert.Equal(expected, destination[i * 4 + 1]);
            Assert.Equal(expected, destination[i * 4 + 2]);
            Assert.Equal(255, destination[i * 4 + 3]);
        }
    }
}
