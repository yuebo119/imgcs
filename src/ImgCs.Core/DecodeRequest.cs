namespace ImgCs.Core;

internal readonly ref struct PixelSource
{
    public readonly ReadOnlySpan<byte> Pixels;
    public readonly int Width;
    public readonly int Height;
    public readonly int Stride;

    public PixelSource(ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
        Stride = stride;
    }
}

internal readonly ref struct PixelDestination
{
    public readonly Span<byte> Pixels;
    public readonly int Stride;

    public PixelDestination(Span<byte> pixels, int stride)
    {
        Pixels = pixels;
        Stride = stride;
    }
}

internal enum DecodeMode
{
    InfoOnly,
    DecodeInto,
    DecodeAllocate,
}

internal readonly ref struct DecodeRequest
{
    public readonly ImageFormat Format;
    public readonly ReadOnlySpan<byte> Input;
    public readonly PixelDestination Destination;
    public readonly DecodeOptions Options;
    public readonly DecodeMode Mode;

    public DecodeRequest(ImageFormat format, ReadOnlySpan<byte> input, PixelDestination destination, DecodeOptions options, DecodeMode mode)
    {
        Format = format;
        Input = input;
        Destination = destination;
        Options = options;
        Mode = mode;
    }

    public bool TryPrepare(ImageInfo info, out PixelDestination destination, out byte[]? allocatedRgba, out DecodeError error)
    {
        destination = Destination;
        allocatedRgba = null;
        if (!Options.IsInputLengthValid(Input.Length) || !Options.IsValid(info.Width, info.Height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (Mode == DecodeMode.InfoOnly)
        {
            error = DecodeError.None;
            return true;
        }

        var byteCount = info.RgbaByteCount;
        if (Mode == DecodeMode.DecodeAllocate)
        {
            if (byteCount > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            allocatedRgba = new byte[(int)byteCount];
            destination = new PixelDestination(allocatedRgba, info.Width * 4);
        }

        if (!DestinationGuard.Ensure(destination.Pixels, destination.Stride, info.Width, info.Height, out error)) return false;
        return true;
    }
}

internal readonly struct DecodeResult
{
    public readonly ImageInfo Info;
    public readonly DecodeError Error;
    public readonly byte[]? AllocatedRgba;

    public DecodeResult(ImageInfo info, DecodeError error, byte[]? allocatedRgba)
    {
        Info = info;
        Error = error;
        AllocatedRgba = allocatedRgba;
    }

    public static DecodeResult Failure(DecodeError error) => new(default, error, null);
}
