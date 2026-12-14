namespace ImgCs.Core;

internal readonly ref struct EncodeRequest<TConfig> where TConfig : struct
{
    public readonly PixelSource Source;
    public readonly Span<byte> Destination;
    public readonly TConfig Options;

    public EncodeRequest(PixelSource source, Span<byte> destination, TConfig options)
    {
        Source = source;
        Destination = destination;
        Options = options;
    }

    public bool TryPrepare(out EncodeError error)
    {
        var bpp = ImgCs.Primitives.Pixels.PixelFormatInfo.BytesPerPixel(Source.SourceFormat);
        // 审计修复（2026-12-14）：未定义布局曾 fail-open 当 Rgba32，掩盖上游错误。
        if (bpp == 0)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!SourceGuard.Ensure(Source.Pixels, Source.Stride, Source.Width, Source.Height, out error, bpp)) return false;
        if (!ImageSizeLimits.IsValid(Source.Width, Source.Height))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        return true;
    }
}

internal readonly struct EncodeResult
{
    public readonly int BytesWrittenOrRequired;
    public readonly EncodeError Error;

    /// <summary>元数据写入时被跳过或调整的项（ADR-035）；默认 None。</summary>
    public readonly EncodeWarning Warnings;

    public EncodeResult(int bytesWrittenOrRequired, EncodeError error, EncodeWarning warnings = EncodeWarning.None)
    {
        BytesWrittenOrRequired = bytesWrittenOrRequired;
        Error = error;
        Warnings = warnings;
    }

    public static EncodeResult Failure(EncodeError error) => new(0, error);
}

internal readonly struct EmptyEncodeConfig;
