// W1-4：编码器的重建帧必须与解码器的重建结果逐字节一致（VP8 重建对偶的核心不变量）。
// 不一致会让后续宏块的预测基准偏离，表现为 PSNR 虚低或隐蔽的块边界错误。
using ImgCs.Codecs.Webp.Vp8;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
public class WebpLossyReconstructionParityTests
{
    [Theory]
    [InlineData(TestCorpusProfile.PhotoLike, 128, 96)]
    [InlineData(TestCorpusProfile.TextLike, 128, 96)]
    [InlineData(TestCorpusProfile.Gradient, 512, 512)]
    [InlineData(TestCorpusProfile.UiLowEntropy, 512, 512)]
    [InlineData(TestCorpusProfile.WhiteNoise, 64, 64)]
    [InlineData(TestCorpusProfile.MixedPanels, 17, 13)]
    public void EncoderReconstruction_MatchesDecoder(TestCorpusProfile profile, int width, int height)
    {
        var rgba = TestCorpus.Build(profile, width, height, 7);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp);
        var destination = new byte[bound];

        var mbColumns = (width + 15) / 16;
        var mbRows = (height + 15) / 16;
        var yStride = (mbColumns * 16) + 2;
        var yHeight = mbRows * 16;
        var planeLength = (yHeight + 2) * yStride;

        var encoderY = new byte[planeLength];
        var decoderY = new byte[planeLength];
        Vp8Encoder.CaptureReconstruction = encoderY;
        try
        {
            var options = new WebpLossyEncodeOptions { Quality = 75 };
            Assert.True(
                ImageCodec.TryEncodeWebpLossy(rgba, width, height, width * 4, options, destination, out var written, out var error),
                error.ToString());

            Vp8Decoder.CaptureYPlane = decoderY;
            try
            {
                var decoded = new byte[width * height * 4];
                Assert.True(
                    ImageCodec.TryDecodeInto(destination.AsSpan(0, written), decoded, width * 4, out _, out var decodeError, DecodeOptions.Default),
                    decodeError.ToString());
            }
            finally
            {
                Vp8Decoder.CaptureYPlane = null;
            }
        }
        finally
        {
            Vp8Encoder.CaptureReconstruction = null;
        }

        var firstMismatch = -1;
        for (var i = 0; i < planeLength; i++)
        {
            if (encoderY[i] != decoderY[i])
            {
                firstMismatch = i;
                break;
            }
        }

        if (firstMismatch >= 0)
        {
            Assert.Fail($"{profile} {width}x{height}: 重建不一致，首个差异在 {firstMismatch}（编码 {encoderY[firstMismatch]} / 解码 {decoderY[firstMismatch]}）");
        }
    }
}
