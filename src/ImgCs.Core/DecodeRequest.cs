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
    public readonly ReadOnlySpan<byte> Input;
    public readonly PixelDestination Destination;
    public readonly DecodeOptions Options;
    public readonly DecodeMode Mode;

    /// <summary>
    /// 目标行区间（ADR-018 区域解码）：只写 <c>[RowStart, RowEnd)</c> 的行，其余行跳过。
    /// 默认 <c>0..int.MaxValue</c> 表示整图。反滤波等有行间依赖的阶段仍须处理到 RowEnd，
    /// 但可以跳过 RowStart 之前的展开与写出。
    /// </summary>
    public readonly int RowStart;

    public readonly int RowEnd;

    public DecodeRequest(ReadOnlySpan<byte> input, PixelDestination destination, DecodeOptions options, DecodeMode mode, int rowStart = 0, int rowEnd = int.MaxValue)
    {
        Input = input;
        Destination = destination;
        Options = options;
        Mode = mode;
        RowStart = rowStart;
        RowEnd = rowEnd;
    }

    /// <summary>整图解码（行窗口为全域）。</summary>
    public bool IsFullImage => RowStart <= 0 && RowEnd == int.MaxValue;

    /// <summary>
    /// 把行窗口收窄到整图（供不支持行窗口的格式使用）。调用方在确认格式不支持
    /// 按需行解码后调用，避免越界写。
    /// </summary>
    public DecodeRequest WithFullRows() => new(Input, Destination, Options, Mode);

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

        // 行窗口模式下目标缓冲只容纳窗口内的行，容量校验按窗口高度而非整图高度。
        var requiredRows = IsFullImage ? info.Height : Math.Min(info.Height, RowEnd) - Math.Max(0, RowStart);
        if (requiredRows <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!DestinationGuard.Ensure(destination.Pixels, destination.Stride, info.Width, requiredRows, out error)) return false;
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
