// JPEG 1/8 DCT 缩放（ADR-019）：尺寸语义、与全解后缩放的近似度、以及不支持情形的显式报错。
using ImgCs.Imaging;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
public class JpegScaledDecodeTests
{
    private static byte[] EncodeJpeg(int width, int height, JpegSampling sampling, ulong seed = 91)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, seed);
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Jpeg)];
        var options = new JpegEncodeOptions { Sampling = sampling, Quality = 90 };
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, jpeg, out var written, out var error), error.ToString());
        return jpeg.AsSpan(0, written).ToArray();
    }

    [Theory]
    [InlineData(64, 48, 8, 8, 6)]
    [InlineData(100, 70, 8, 13, 9)]
    [InlineData(17, 9, 8, 3, 2)]
    [InlineData(8, 8, 8, 1, 1)]
    [InlineData(64, 48, 4, 16, 12)]
    [InlineData(100, 70, 4, 25, 18)]
    [InlineData(17, 9, 4, 5, 3)]
    [InlineData(64, 48, 2, 32, 24)]
    [InlineData(100, 70, 2, 50, 35)]
    [InlineData(17, 9, 2, 9, 5)]
    public void Scaled_ReportsCeilDivByDenom(int width, int height, int denom, int expectedWidth, int expectedHeight)
    {
        var jpeg = EncodeJpeg(width, height, JpegSampling.Ycbcr444);
        var options = new DecodeOptions { ScaleDenom = denom };

        // 头信息也报告缩放后尺寸。
        Assert.True(ImageCodec.TryReadInfo(jpeg, out var info, out var infoError, options), infoError.ToString());
        Assert.Equal(expectedWidth, info.Width);
        Assert.Equal(expectedHeight, info.Height);

        var pixels = new byte[expectedWidth * expectedHeight * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, pixels, expectedWidth * 4, out var outInfo, out var error, options), error.ToString());
        Assert.Equal(expectedWidth, outInfo.Width);
        Assert.Equal(expectedHeight, outInfo.Height);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(2)]
    public void ReducedIdct_CloseToFullDecodeThenResize(int denom)
    {
        // 缩减 IDCT 只取块内左上 N×N 低频系数，等价于矩形窗低通；
        // 全解后 ImageOps.Resize 走 Lanczos3（带负瓣的锐利核）。
        // 两者是不同滤波，平均绝对误差本就明显，不作为精度判据——
        // 矩阵正确性由 ReducedIdct_DcOnlyOutputsDcDivN 的恒等式锁定。
        // 这里只验证「结果与全解内容同量级」，防止极性反了或整体偏移这类粗错。
        const int width = 96;
        const int height = 64;
        var jpeg = EncodeJpeg(width, height, JpegSampling.Ycbcr444);

        var scaledWidth = (width + denom - 1) / denom;
        var scaledHeight = (height + denom - 1) / denom;
        var scaled = new byte[scaledWidth * scaledHeight * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, scaled, scaledWidth * 4, out _, out var e1, new DecodeOptions { ScaleDenom = denom }), e1.ToString());

        Assert.True(ImageCodec.TryDecode(jpeg, out var full, out var fullInfo, out var e2), e2.ToString());
        var resized = new byte[scaledWidth * scaledHeight * 4];
        Assert.True(ImageOps.Resize(
            full, fullInfo.Width, fullInfo.Height, fullInfo.Width * 4,
            resized, scaledWidth, scaledHeight, scaledWidth * 4,
            ResizeOptions.Default, out var e3), e3.ToString());

        // 相关性判据：两个结果同向变化，避免「极性反了」或「整体偏移」这类粗错。
        // 阈值 0.85 的依据：1/4 只保留 4×4 低频（等效低通），Lanczos3 带负瓣更锐利，
        // 两者在细节区域必然分歧；归一化写错时会跌到 0.5 以下，正常实现实测 0.90+。
        long sumScaled = 0;
        long sumResized = 0;
        long sumBoth = 0;
        long sumScaled2 = 0;
        long sumResized2 = 0;
        long count = 0;
        for (var i = 0; i < scaledWidth * scaledHeight; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                long a = scaled[i * 4 + c];
                long b = resized[i * 4 + c];
                sumScaled += a;
                sumResized += b;
                sumBoth += a * b;
                sumScaled2 += a * a;
                sumResized2 += b * b;
                count++;
            }
        }

        var numerator = count * sumBoth - sumScaled * sumResized;
        var denominator = Math.Sqrt((count * sumScaled2 - sumScaled * sumScaled) * (count * sumResized2 - sumResized * sumResized));
        var correlation = denominator > 0 ? numerator / denominator : 1.0;

        Assert.True(correlation > 0.85, $"{denom} 倍缩放与全解后 resize 的相关系数 {correlation:F3} 过低");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void ReducedIdct_DcOnlyOutputsDcDivEight(int size)
    {
        // 矩阵正确性的直接判据：缩放后每个输出像素语义上是「原 8×8 尺度的平均值」，
        // 因此 DC-only 输出必须恒为 DC/8，与 N 无关（与 1/8 档的 DcToPixel 一致）。
        // 归一化写成 √(2/N) 会让 4×4 得 DC/2（放大 4 倍），该用例立即抓住。
        // DC 取 200 使 DC/8 = 25，加 128 后为 153，落在 0..255 内不被 clamp 掩盖。
        var coefficients = new int[64];
        coefficients[0] = 200;
        var plane = new byte[size * size];
        ImgCs.Codecs.Jpeg.JpegReducedIdct.Transform(size, coefficients, plane, 0, size);

        foreach (var value in plane)
        {
            Assert.Equal(25 + 128, value);
        }
    }

    [Fact]
    public void Scaled8_CloseToFullDecodeThenResize()
    {
        // 不承诺逐像素一致（缩放 IDCT 与全解后降采样是不同数学路径），
        // 但平均误差应很小：两者都近似「块平均」。
        const int width = 96;
        const int height = 64;
        var jpeg = EncodeJpeg(width, height, JpegSampling.Ycbcr444);

        var scaledWidth = (width + 7) / 8;
        var scaledHeight = (height + 7) / 8;
        var scaled = new byte[scaledWidth * scaledHeight * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, scaled, scaledWidth * 4, out _, out var e1, new DecodeOptions { ScaleDenom = 8 }), e1.ToString());

        Assert.True(ImageCodec.TryDecode(jpeg, out var full, out var fullInfo, out var e2), e2.ToString());
        var resized = new byte[scaledWidth * scaledHeight * 4];
        Assert.True(ImageOps.Resize(
            full, fullInfo.Width, fullInfo.Height, fullInfo.Width * 4,
            resized, scaledWidth, scaledHeight, scaledWidth * 4,
            ResizeOptions.Default, out var e3), e3.ToString());

        // 计算 RGB 平均绝对误差（跳过 alpha）。
        long totalError = 0;
        long samples = 0;
        for (var i = 0; i < scaledWidth * scaledHeight; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                totalError += Math.Abs(scaled[i * 4 + c] - resized[i * 4 + c]);
                samples++;
            }
        }

        var meanError = (double)totalError / samples;
        Assert.True(meanError < 8.0, $"平均绝对误差 {meanError:F2} 过大（缩放 IDCT 与全解后 resize 应有相近结果）");
    }

    [Fact]
    public void Scaled8_Grayscale_Supported()
    {
        var jpeg = EncodeJpeg(64, 48, JpegSampling.Grayscale);
        var scaled = new byte[8 * 6 * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, scaled, 8 * 4, out var info, out var error, new DecodeOptions { ScaleDenom = 8 }), error.ToString());
        Assert.Equal(8, info.Width);

        // 灰度图的 RGB 三通道应相等。
        for (var i = 0; i < 8 * 6; i++)
        {
            Assert.Equal(scaled[i * 4], scaled[i * 4 + 1]);
            Assert.Equal(scaled[i * 4], scaled[i * 4 + 2]);
            Assert.Equal(255, scaled[i * 4 + 3]);
        }
    }

    [Theory]
    [InlineData(JpegSampling.Ycbcr420)]
    [InlineData(JpegSampling.Ycbcr444)]
    public void Scaled8_SupportsChromaSubsampling(JpegSampling sampling)
    {
        // 1/8 时每块退化为一个 DC 像素，因此任意采样率都成立：
        // 色度平面按各自采样率缩小，再最近邻放大到亮度平面尺寸。
        // 4:2:2 不在本用例内——本库编码器不产 4:2:2（JpegEncoder 显式拒绝），
        // 无法用自产流验证；解码侧逻辑与 4:2:0 共用同一条按采样率分支的路径。
        var jpeg = EncodeJpeg(64, 48, sampling);
        var scaled = new byte[8 * 6 * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, scaled, 8 * 4, out var info, out var error, new DecodeOptions { ScaleDenom = 8 }), $"{sampling}: {error}");
        Assert.Equal(8, info.Width);
        Assert.Equal(6, info.Height);

        // 输出应为不透明的有效像素（非单一色块）。
        var distinct = new HashSet<byte>();
        for (var i = 0; i < 8 * 6; i++) distinct.Add(scaled[i * 4]);
        Assert.True(distinct.Count > 1, $"{sampling}: 缩放结果应包含多于一种亮度值");
    }

    [Fact]
    public void Scaled8_ChromaSubsampling_CloseToFullDecodeThenResize()
    {
        // 4:2:0 的 1/8 与全解后 resize 的平均误差应在与 4:4:4 同量级（色度分辨率更低，容许略大）。
        const int width = 96;
        const int height = 64;
        var jpeg = EncodeJpeg(width, height, JpegSampling.Ycbcr420);

        var scaledWidth = (width + 7) / 8;
        var scaledHeight = (height + 7) / 8;
        var scaled = new byte[scaledWidth * scaledHeight * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, scaled, scaledWidth * 4, out _, out var e1, new DecodeOptions { ScaleDenom = 8 }), e1.ToString());

        Assert.True(ImageCodec.TryDecode(jpeg, out var full, out var fullInfo, out var e2), e2.ToString());
        var resized = new byte[scaledWidth * scaledHeight * 4];
        Assert.True(ImageOps.Resize(
            full, fullInfo.Width, fullInfo.Height, fullInfo.Width * 4,
            resized, scaledWidth, scaledHeight, scaledWidth * 4,
            ResizeOptions.Default, out var e3), e3.ToString());

        long totalError = 0;
        long samples = 0;
        for (var i = 0; i < scaledWidth * scaledHeight; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                totalError += Math.Abs(scaled[i * 4 + c] - resized[i * 4 + c]);
                samples++;
            }
        }

        var meanError = (double)totalError / samples;
        Assert.True(meanError < 12.0, $"4:2:0 平均绝对误差 {meanError:F2} 过大");
    }

    [Fact]
    public void Scaled8_RejectsNonJpeg()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 16, 16, 92);
        var png = new byte[ImageCodec.GetMaxEncodedSize(16, 16, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, 16, 16, 64, PngEncodeOptions.Default, png, out var written, out _));

        // PNG 不实现缩放：按 ADR-019「其它格式忽略该选项」，返回原尺寸。
        // 传入按原尺寸准备的缓冲，验证确实得到 16×16 而非 2×2。
        var fullSize = new byte[16 * 16 * 4];
        Assert.True(ImageCodec.TryDecodeInto(png.AsSpan(0, written), fullSize, 16 * 4, out var info, out var error, new DecodeOptions { ScaleDenom = 8 }), error.ToString());
        Assert.Equal(16, info.Width);
        Assert.Equal(16, info.Height);
    }

    [Fact]
    public void ScaleDenom_RejectsOtherValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { ScaleDenom = 3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { ScaleDenom = 16 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodeOptions { ScaleDenom = 0 });

        // 1、2、4、8 合法（ADR-020 扩到四档）。
        Assert.Equal(1, DecodeOptions.Default.ScaleDenom);
        Assert.Equal(2, new DecodeOptions { ScaleDenom = 2 }.ScaleDenom);
        Assert.Equal(4, new DecodeOptions { ScaleDenom = 4 }.ScaleDenom);
        Assert.Equal(8, new DecodeOptions { ScaleDenom = 8 }.ScaleDenom);
    }

    [Fact]
    public void ScaleDenom1_MatchesDefaultDecode()
    {
        var jpeg = EncodeJpeg(32, 24, JpegSampling.Ycbcr444);
        Assert.True(ImageCodec.TryDecode(jpeg, out var expected, out _, out _));
        Assert.True(ImageCodec.TryDecode(jpeg, out var actual, out _, out _, new DecodeOptions { ScaleDenom = 1 }));
        Assert.Equal(expected, actual);
    }
}
