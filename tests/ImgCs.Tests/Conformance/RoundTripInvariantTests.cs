// 属性不变量（任务 O-25）：不依赖具体语料，用固定种子与尺寸集合覆盖往返性质。
// 无损格式「解码 → 编码 → 解码」必须逐字节相等；有损格式按 Oracle 的 PSNR 与误差上限判定。
using System.Collections.Generic;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Conformance")]
public class RoundTripInvariantTests
{
    private static readonly (int Width, int Height)[] Sizes = [(1, 1), (7, 5), (32, 17)];

    public static IEnumerable<object[]> LosslessCases()
    {
        var formats = new[]
        {
            ImageFormat.Png,
            ImageFormat.Bmp,
            ImageFormat.Tga,
            ImageFormat.Qoi,
            ImageFormat.Tiff,
            ImageFormat.Webp,
        };

        foreach (var format in formats)
        {
            foreach (var (width, height) in Sizes)
            {
                // 固定种子集合：种子由格式与尺寸派生，不引随机源，失败可复现。
                yield return [format, width, height, (ulong)((int)format * 31 + width * 7 + height)];
            }
        }
    }

    [Theory]
    [MemberData(nameof(LosslessCases))]
    public void Lossless_RoundTrip_IsByteIdentical(ImageFormat format, int width, int height, ulong seed)
    {
        var original = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, seed);
        var encoded = EncodeLossless(format, original, width, height);

        Assert.True(ImageCodec.TryDecode(encoded, out var decoded, out var info, out var error), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(original, decoded);
    }

    [Theory]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Webp)]
    public void Lossy_RoundTrip_MeetsPsnrAndErrorBound(ImageFormat format)
    {
        const int width = 64;
        const int height = 48;
        // TestCorpus 的 profile 是高频合成内容（R 通道每像素锯齿、块值跨 256 跳变），
        // 有损压缩误差天然大；PSNR 判据用平滑低频图，才反映编码器的保真能力。
        var original = BuildSmoothOpaque(width, height);
        var encoded = EncodeLossy(format, original, width, height);

        Assert.True(ImageCodec.TryDecode(encoded, out var decoded, out _, out var error), error.ToString());

        var summary = Oracle.Compare(original, decoded);

        // 门槛按默认质量档的实测值留余量：JPEG q85 实测 46.3 dB，WebP q75 实测 37.9 dB。
        // 两档质量不同，不套用 Oracle 的语料验收线（38 dB）。
        var minPsnr = format switch
        {
            ImageFormat.Jpeg => 40.0,
            ImageFormat.Webp => 34.0,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "非有损样本格式"),
        };
        Assert.True(summary.LengthsMatch && summary.Psnr >= minPsnr,
            $"{format} PSNR {summary.Psnr:F2} dB（门槛 {minPsnr}）、最大误差 {summary.MaxAbsoluteError}、长度一致 {summary.LengthsMatch}");

        // 断言消息里的「最大误差」必须是真判据：编码质量验收除 PSNR 外还要求局部误差有界，
        // 否则单点大误差可被 PSNR 平均掉（requirements 2.5 的质量约束）。
        var maxErrorLimit = format == ImageFormat.Jpeg ? 24 : 30;
        Assert.True(summary.MaxAbsoluteError <= maxErrorLimit,
            $"{format} 最大误差 {summary.MaxAbsoluteError} 超过编码质量上界 {maxErrorLimit} LSB");
    }

    /// <summary>平滑三通道渐变，alpha 恒 255（有损格式不保 alpha，输入必须不透明）。</summary>
    private static byte[] BuildSmoothOpaque(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        var maxX = Math.Max(1, width - 1);
        var maxY = Math.Max(1, height - 1);
        var maxSum = Math.Max(1, width + height - 2);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                rgba[i] = (byte)(x * 255 / maxX);
                rgba[i + 1] = (byte)(y * 255 / maxY);
                rgba[i + 2] = (byte)((x + y) * 255 / maxSum);
                rgba[i + 3] = 255;
            }
        }

        return rgba;
    }

    private static byte[] EncodeLossless(ImageFormat format, byte[] rgba, int width, int height)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, format);
        var output = new byte[bound];
        var stride = width * 4;
        int written;
        EncodeError error;
        var ok = format switch
        {
            ImageFormat.Png => ImageCodec.TryEncodePng(rgba, width, height, stride, PngEncodeOptions.Default, output, out written, out error),
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(rgba, width, height, stride, BmpEncodeOptions.Default, output, out written, out error),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(rgba, width, height, stride, TgaEncodeOptions.Default, output, out written, out error),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(rgba, width, height, stride, output, out written, out error),
            ImageFormat.Tiff => ImageCodec.TryEncodeTiff(rgba, width, height, stride, TiffEncodeOptions.Default, output, out written, out error),
            ImageFormat.Webp => ImageCodec.TryEncodeWebp(rgba, width, height, stride, output, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "非无损样本格式"),
        };

        Assert.True(ok, $"{format} 编码失败：{error}");
        return output.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeLossy(ImageFormat format, byte[] rgba, int width, int height)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, format);
        var output = new byte[bound];
        var stride = width * 4;
        int written;
        EncodeError error;
        var ok = format switch
        {
            ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(rgba, width, height, stride, JpegEncodeOptions.Default, output, out written, out error),
            ImageFormat.Webp => ImageCodec.TryEncodeWebpLossy(rgba, width, height, stride, WebpLossyEncodeOptions.Default, output, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "非有损样本格式"),
        };

        Assert.True(ok, $"{format} 编码失败：{error}");
        return output.AsSpan(0, written).ToArray();
    }
}
