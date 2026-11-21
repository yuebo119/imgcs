// VP8L 预测器的逐通道运算：SWAR（32 位里并行 4 个字节）与逐通道参考实现必须逐值等价。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
[Trait("Category", "webp")]
public class Vp8lPredictTests
{
    /// <summary>覆盖跨字节进位 / 借位与 0x7F、0x80 边界，这些是 SWAR 掩码写法的易错点。</summary>
    private static readonly uint[] Samples =
    [
        0x00000000u, 0xFFFFFFFFu, 0x7F7F7F7Fu, 0x80808080u,
        0x01020304u, 0xFEFDFCFBu, 0x00FF00FFu, 0xFF00FF00u,
        0x80000001u, 0x7FFFFFFEu, 0x01000000u, 0x000000FFu,
    ];

    [Fact]
    public void AddMatchesPerChannelReference()
    {
        foreach (var a in Samples)
        {
            foreach (var b in Samples)
            {
                Assert.Equal(ReferenceAdd(a, b), ImgCs.Codecs.Webp.Vp8lPredict.Add(a, b));
            }
        }
    }

    [Fact]
    public void SubtractMatchesPerChannelReference()
    {
        foreach (var a in Samples)
        {
            foreach (var b in Samples)
            {
                Assert.Equal(ReferenceSubtract(a, b), ImgCs.Codecs.Webp.Vp8lPredict.Subtract(a, b));
            }
        }
    }

    [Fact]
    public void AveragePairMatchesPerChannelReference()
    {
        // 模式 7 = Average2(left, top)，只依赖两个输入。
        foreach (var a in Samples)
        {
            foreach (var b in Samples)
            {
                Assert.Equal(ReferenceAverage(a, b), ImgCs.Codecs.Webp.Vp8lPredict.Predict(7, a, b, 0xFF000000u, 0xFF000000u));
            }
        }
    }

    private static uint ReferenceAdd(uint a, uint b) =>
        Combine((Channel(a, 3) + Channel(b, 3)) & 0xFF,
                (Channel(a, 2) + Channel(b, 2)) & 0xFF,
                (Channel(a, 1) + Channel(b, 1)) & 0xFF,
                (Channel(a, 0) + Channel(b, 0)) & 0xFF);

    private static uint ReferenceSubtract(uint a, uint b) =>
        Combine((Channel(a, 3) - Channel(b, 3)) & 0xFF,
                (Channel(a, 2) - Channel(b, 2)) & 0xFF,
                (Channel(a, 1) - Channel(b, 1)) & 0xFF,
                (Channel(a, 0) - Channel(b, 0)) & 0xFF);

    private static uint ReferenceAverage(uint a, uint b) =>
        Combine((Channel(a, 3) + Channel(b, 3)) >> 1,
                (Channel(a, 2) + Channel(b, 2)) >> 1,
                (Channel(a, 1) + Channel(b, 1)) >> 1,
                (Channel(a, 0) + Channel(b, 0)) >> 1);

    private static int Channel(uint pixel, int shift) => (int)((pixel >> (shift * 8)) & 0xFF);

    private static uint Combine(int alpha, int red, int green, int blue) =>
        (uint)(alpha << 24 | red << 16 | green << 8 | blue);
}
