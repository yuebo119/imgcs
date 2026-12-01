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
        if (!SourceGuard.Ensure(Source.Pixels, Source.Stride, Source.Width, Source.Height, out error)) return false;
        if (!DecodeOptions.Default.IsValid(Source.Width, Source.Height))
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

    public EncodeResult(int bytesWrittenOrRequired, EncodeError error)
    {
        BytesWrittenOrRequired = bytesWrittenOrRequired;
        Error = error;
    }

    public static EncodeResult Failure(EncodeError error) => new(0, error);
}

internal readonly struct EmptyEncodeConfig;
