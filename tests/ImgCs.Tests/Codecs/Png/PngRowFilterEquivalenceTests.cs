// 编码端行滤波的等价性锁定：向量化实现必须与标量参考逐字节、逐分数一致，
// 否则滤波选择会漂移，产物体积与跨版本可比性随之失去依据。
using ImgCs.Codecs.Png.Kernels;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Png")]
[Trait("Category", "png")]
public class PngRowFilterEquivalenceTests
{
    public static TheoryData<int, int> RowShapes => new()
    {
        { 1, 1 },      // 单字节行：全部走标量
        { 1, 31 },     // 小于一个向量的整行
        { 1, 32 },     // 恰好一个向量
        { 1, 240 },    // 1 位调色板行（含行尾残余）
        { 2, 137 },    // 灰度 + alpha，奇数长度
        { 3, 765 },    // RGB 24 位，非 32 倍数
        { 4, 7680 },   // RGBA 1080p 行
        { 4, 33 },     // 一个向量加一字节
    };

    [Theory]
    [MemberData(nameof(RowShapes))]
    public void AllFilters_MatchScalarReference(int bytesPerPixel, int length)
    {
        var current = CreateRow(length, seed: 0x5EED + length);
        var previous = CreateRow(length, seed: 0x1234 + length * 7);
        var expected = new byte[length];
        var actual = new byte[length];

        for (var filter = 0; filter <= 4; filter++)
        {
            var expectedScore = ReferenceFilter(filter, bytesPerPixel, current, previous, expected);
            var actualScore = RowFilter.Apply(filter, bytesPerPixel, current, previous, actual);

            Assert.True(
                expected.AsSpan().SequenceEqual(actual),
                $"filter={filter} bpp={bytesPerPixel} len={length} 残差行不一致（首个差异位置见下）: {FirstDifference(expected, actual)}");
            Assert.True(
                expectedScore == actualScore,
                $"filter={filter} bpp={bytesPerPixel} len={length} 代价不一致: 期望 {expectedScore} 实际 {actualScore}");
        }
    }

    /// <summary>高熵与平坦两类行都要覆盖：白噪让 Paeth 三支全活跃，平坦行让分支集中。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AllFilters_MatchScalarReference_OnFlatAndNoiseRows(int pattern)
    {
        const int Length = 512;
        const int BytesPerPixel = 4;
        var current = new byte[Length];
        var previous = new byte[Length];
        if (pattern == 0)
        {
            Array.Fill(current, (byte)0x7F);
            Array.Fill(previous, (byte)0x80);
        }
        else
        {
            current = CreateRow(Length, seed: 0xC0FFEE);
            previous = CreateRow(Length, seed: 0xBADC0DE);
        }

        var expected = new byte[Length];
        var actual = new byte[Length];
        for (var filter = 0; filter <= 4; filter++)
        {
            var expectedScore = ReferenceFilter(filter, BytesPerPixel, current, previous, expected);
            var actualScore = RowFilter.Apply(filter, BytesPerPixel, current, previous, actual);
            Assert.Equal(expectedScore, actualScore);
            Assert.Equal(expected, actual);
        }
    }

    private static string FirstDifference(byte[] expected, byte[] actual)
    {
        for (var i = 0; i < expected.Length; i++)
        {
            if (expected[i] != actual[i]) return $"index {i}: 期望 {expected[i]} 实际 {actual[i]}";
        }

        return "无";
    }

    private static byte[] CreateRow(int length, int seed)
    {
        var row = new byte[length];
        var state = (uint)seed;
        for (var i = 0; i < length; i++)
        {
            state = state * 1664525 + 1013904223; // 线性同余，保证同参数可复现
            row[i] = (byte)(state >> 24);
        }

        return row;
    }

    /// <summary>改动前的标量实现，语义即判据：残差按有符号字节取绝对值累加。</summary>
    private static long ReferenceFilter(int filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        long score = 0;
        for (var i = 0; i < current.Length; i++)
        {
            var a = i >= bytesPerPixel ? current[i - bytesPerPixel] : 0;
            var b = previous[i];
            var c = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
            var predictor = filter switch
            {
                0 => 0,
                1 => a,
                2 => b,
                3 => (a + b) >> 1,
                _ => Paeth(a, b, c),
            };

            var value = (byte)(current[i] - predictor);
            output[i] = value;
            score += value < 128 ? value : 256 - value;
        }

        return score;
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
