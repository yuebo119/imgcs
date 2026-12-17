// JPEG 编解码入口（T-M1-07 基线，T-M1-08 渐进式）。解析（JpegParser）→ 熵解码 → 反量化与 IDCT → 上采样与色彩。
using ImgCs.Core;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegCodec
{
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        var timing = Diagnostics.Timing;
        var parseWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;
        if (!JpegParser.TryParse(request.Input, out var file, out var error, headerOnly: request.Mode == DecodeMode.InfoOnly))
        {
            result = DecodeResult.Failure(error);
            return false;
        }
        parseWatch?.Stop();

        var frame = file.Frame;

        // DCT 缩放（ADR-019/020）：ScaleDenom ∈ {2,4,8} 只解每块左上 N×N 系数。
        if (request.Options.ScaleDenom > 1)
        {
            var scaleDenom = request.Options.ScaleDenom;
            // TP13-a：ScaledDecoder 已支持 1/3/4 B/像素目标布局（与整图 RowWriter 同语义）。
            // 其余 bpp（含 16 位与 BGR/BGRA）继续显式拒绝，由门面中转层处理。
            if (request.OutputBytesPerPixel is not (1 or 3 or 4))
            {
                result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
                return false;
            }

            if (!JpegScaledDecoder.IsSupported(frame))
            {
                result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
                return false;
            }

            var (scaledWidth, scaledHeight) = JpegScaledDecoder.GetScaledSize(frame, scaleDenom);
            // TP13-b：方向与 ICC 在解析阶段由 codec 自填，门面 EnrichInfo 不再重扫。
            var scaledInfo = new ImageInfo(ImageFormat.Jpeg, scaledWidth, scaledHeight, bitsPerChannel: 8, hasAlpha: false, isInterlaced: frame.Progressive,
                orientation: (byte)JpegMetadata.ReadOrientation(request.Input), hasIccProfile: JpegMetadata.HasIccProfile(request.Input), isGrayscale: frame.ComponentCount == 1, isLossless: false, frameCount: 1);
            if (!request.TryPrepare(scaledInfo, out var scaledDestination, out var scaledAllocated, out error))
            {
                result = DecodeResult.Failure(error);
                return false;
            }

            if (request.Mode == DecodeMode.InfoOnly)
            {
                result = new DecodeResult(scaledInfo, DecodeError.None, scaledAllocated);
                return true;
            }

            var scaledDecoded = JpegScaledDecoder.TryDecode(
                file, request.Input, scaledDestination.Pixels, scaledDestination.Stride, scaleDenom, out error, request.OutputBytesPerPixel);
            result = scaledDecoded ? new DecodeResult(scaledInfo, DecodeError.None, scaledAllocated) : DecodeResult.Failure(error);
            return scaledDecoded;
        }

        var info = new ImageInfo(ImageFormat.Jpeg, frame.Width, frame.Height, bitsPerChannel: 8, hasAlpha: false, isInterlaced: frame.Progressive,
            orientation: (byte)JpegMetadata.ReadOrientation(request.Input), hasIccProfile: JpegMetadata.HasIccProfile(request.Input), isGrayscale: frame.ComponentCount == 1, isLossless: false, frameCount: 1);
        if (!request.TryPrepare(info, out var destination, out var allocatedRgba, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, allocatedRgba);
            return true;
        }

        var decoded = frame.Progressive
            ? JpegProgressiveDecoder.TryDecode(file, request.Input, destination.Pixels, destination.Stride, out error, request.Options.CancellationToken, request.OutputBytesPerPixel)
            : JpegBaselineDecoder.TryDecode(file, request.Input, destination.Pixels, destination.Stride, out error, request.Options.CancellationToken, request.OutputBytesPerPixel);
        if (timing)
        {
            var phases = JpegBaselineDecoder.LastPhaseMs;
            JpegBaselineDecoder.LastPhaseMs = (parseWatch!.Elapsed.TotalMilliseconds, phases.EntropyMs, phases.TransformMs, phases.WriteMs);
        }

        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }

    // 编码入口转发：与其余 8 格式「XxxCodec 统一入口」形态对齐（编码实现留在 JpegEncoder）。
    internal static int GetMaxEncodedSize(int width, int height) => JpegEncoder.GetMaxEncodedSize(width, height);

    public static bool TryEncode(in EncodeRequest<JpegEncodeOptions> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var encoded = JpegEncoder.EncodeCore(in request, out var bytesWritten, out error, out var warnings);
        result = new EncodeResult(bytesWritten, error, warnings);
        return encoded;
    }
}
