// PNG 16 位直出（ADR-035，IR-11）：16 位源按 color type 直接写 16 位小端目标，
// 不经 8 位归一化中转。只支持整图、非交错与 16 位目标布局。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Png;

internal static partial class PngDecoder
{
    /// <summary>
    /// PNG 灰度直出入口（ADR-035，IR-06 6b）：目标布局 Gray8，只支持非交错整图。
    /// 取每像素第一个样本（灰度或 R），按位深归一化到 8 位。
    /// </summary>
    public static bool TryDecodeGray8(in DecodeRequest request, out DecodeResult result)
    {
        if (!PngParser.TryParse(request.Input, out var file, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (file.ColorType is not (0 or 2 or 4 or 6) || file.Interlace != 0)
        {
            result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Png, file.Width, file.Height, (byte)file.BitDepth,
            hasAlpha: file.ColorType is 4 or 6 || file.HasTransparency, isInterlaced: false,
            orientation: (byte)PngMetadata.ReadOrientation(request.Input), hasIccProfile: PngMetadata.HasIccProfile(request.Input), isGrayscale: file.ColorType is 0 or 4, isLossless: true, frameCount: 1); // TP13-b

        if (!request.Options.IsInputLengthValid(request.Input.Length) || !request.Options.IsValid(info.Width, info.Height))
        {
            result = DecodeResult.Failure(DecodeError.DimensionTooLarge);
            return false;
        }

        if (!DestinationGuard.Ensure(request.Destination.Pixels, request.Destination.Stride, info.Width, info.Height, bytesPerPixel: 1, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, null);
            return true;
        }

        if (!TryDecodeRows(file, request.Input, request.Destination.Pixels, request.Destination.Stride,
                0, int.MaxValue, out error, request.Options.CancellationToken, PixelFormat.Gray8))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        result = new DecodeResult(info, DecodeError.None, null);
        return true;
    }

    /// <summary>灰度行展开：取每像素首样本并按位深归一化到 8 位。</summary>
    private static bool ExpandRowGray8(PngPlan file, ReadOnlySpan<byte> row, int passWidth, int x0, int xStep, int y, Span<byte> destination, int stride)
    {
        var channels = file.ColorType switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0) return false;

        var destinationRow = destination.Slice(y * stride, file.Width);
        // 8 位单通道灰度（CT0）非交错：像素值与源字节恒等，整行直拷，避开逐像素位深分支。
        if (file.BitDepth == 8 && channels == 1 && x0 == 0 && xStep == 1)
        {
            row[..passWidth].CopyTo(destinationRow);
            return true;
        }

        for (var i = 0; i < passWidth; i++)
        {
            var value = ReadSample(row, i * channels, file.BitDepth);
            destinationRow[x0 + i * xStep] = NormalizeGray(file.BitDepth, value);
        }

        return true;
    }

    /// <summary>
    /// 16 位源直出入口：目标布局为 Gray16 / Rgb48 / Rgba64 之一。
    /// 源位深不是 16 或格式为调色板时返回 <see cref="DecodeError.UnsupportedFeature"/>。
    /// </summary>
    public static bool TryDecode16(in DecodeRequest request, out DecodeResult result)
    {
        if (!PngParser.TryParse(request.Input, out var file, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (file.BitDepth != 16 || file.ColorType is not (0 or 2 or 4 or 6) || file.Interlace != 0)
        {
            // 16 位直出只覆盖非交错整图；交错与调色板走 8 位路径（ADR-022 决策 3 的显式拒绝）。
            result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Png, file.Width, file.Height, bitsPerChannel: 16,
            hasAlpha: file.ColorType is 4 or 6 || file.HasTransparency, isInterlaced: false,
            orientation: (byte)PngMetadata.ReadOrientation(request.Input), hasIccProfile: PngMetadata.HasIccProfile(request.Input), isGrayscale: file.ColorType is 0 or 4, isLossless: true, frameCount: 1); // TP13-b

        var bpp = request.Options.PixelFormat.GetBytesPerPixel();
        if (bpp == 0 || !request.Options.IsInputLengthValid(request.Input.Length) || !request.Options.IsValid(info.Width, info.Height))
        {
            result = DecodeResult.Failure(DecodeError.DimensionTooLarge);
            return false;
        }

        if (!DestinationGuard.Ensure(request.Destination.Pixels, request.Destination.Stride, info.Width, info.Height, bpp, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, null);
            return true;
        }

        if (!PngDecoder.TryDecodeRows(file, request.Input, request.Destination.Pixels, request.Destination.Stride,
                0, int.MaxValue, out error, request.Options.CancellationToken, request.Options.PixelFormat))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        result = new DecodeResult(info, DecodeError.None, null);
        return true;
    }

    /// <summary>16 位行展开：大端样本转小端，按目标布局补齐/丢弃通道。</summary>
    private static bool ExpandRow16(
        PngPlan file,
        ReadOnlySpan<byte> row,
        int passWidth,
        int x0,
        int xStep,
        int y,
        Span<byte> destination,
        int stride,
        PixelFormat format)
    {
        var channels = file.ColorType switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0) return false;

        var bpp = format.GetBytesPerPixel();
        if (bpp == 0) return false;
        var destinationRow = destination.Slice(y * stride, file.Width * bpp);

        for (var i = 0; i < passWidth; i++)
        {
            var source = i * channels * 2;
            var target = (x0 + i * xStep) * bpp;
            switch (format)
            {
                case PixelFormat.Gray16:
                    WriteLittleEndian(destinationRow, target, ReadBigEndian(row, source));
                    break;

                case PixelFormat.Rgb48:
                {
                    var r = ReadBigEndian(row, source);
                    var g = channels >= 3 ? ReadBigEndian(row, source + 2) : r;
                    var b = channels >= 3 ? ReadBigEndian(row, source + 4) : r;
                    WriteLittleEndian(destinationRow, target, r);
                    WriteLittleEndian(destinationRow, target + 2, g);
                    WriteLittleEndian(destinationRow, target + 4, b);
                    break;
                }

                case PixelFormat.Rgba64:
                {
                    var r = ReadBigEndian(row, source);
                    var g = channels >= 3 ? ReadBigEndian(row, source + 2) : r;
                    var b = channels >= 3 ? ReadBigEndian(row, source + 4) : r;
                    var a = channels == 4 ? ReadBigEndian(row, source + 6)
                        : channels == 2 ? ReadBigEndian(row, source + 2)
                        : (ushort)65535;
                    WriteLittleEndian(destinationRow, target, r);
                    WriteLittleEndian(destinationRow, target + 2, g);
                    WriteLittleEndian(destinationRow, target + 4, b);
                    WriteLittleEndian(destinationRow, target + 6, a);
                    break;
                }

                default:
                    return false;
            }
        }

        return true;
    }

    private static ushort ReadBigEndian(ReadOnlySpan<byte> data, int offset) =>
        (ushort)((data[offset] << 8) | data[offset + 1]);

    private static void WriteLittleEndian(Span<byte> target, int offset, ushort value)
    {
        target[offset] = (byte)value;
        target[offset + 1] = (byte)(value >> 8);
    }
}
