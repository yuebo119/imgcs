namespace ImgCs.Core;

internal readonly ref struct PixelSource
{
    public readonly ReadOnlySpan<byte> Pixels;
    public readonly int Width;
    public readonly int Height;
    public readonly int Stride;

    /// <summary>归一化后的源布局（ADR-035，IR-11）：8 位入口一律 Rgba32；PNG 16 位源保留原布局。</summary>
    public readonly PixelFormat SourceFormat;

    public PixelSource(ReadOnlySpan<byte> pixels, int width, int height, int stride, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
        Stride = stride;
        SourceFormat = sourceFormat;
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

/// <summary>
/// 输出域（ADR-022 决策 2）。两种域由同一个请求结构承载，不再各开一套入口；
/// 16 位布局走 8 位解码后升位的门面路径（16 位源请求由门面显式拒绝），不占用独立输出域。
/// </summary>
internal enum OutputDomain : byte
{
    Bytes8,
    Float32,
}

internal readonly ref struct DecodeRequest
{
    public readonly ReadOnlySpan<byte> Input;
    public readonly PixelDestination Destination;

    /// <summary>float 域目标（<see cref="Domain"/> 为 <see cref="OutputDomain.Float32"/> 时有效）。</summary>
    public readonly Span<float> FloatDestination;

    /// <summary>float 域行跨度，以 float 个数计。</summary>
    public readonly int FloatStride;

    public readonly OutputDomain Domain;
    public readonly DecodeOptions Options;
    public readonly DecodeMode Mode;

    /// <summary>
    /// 目标行区间（ADR-018 区域解码）：只写 <c>[RowStart, RowEnd)</c> 的行，其余行跳过。
    /// 默认 <c>0..int.MaxValue</c> 表示整图。反滤波等有行间依赖的阶段仍须处理到 RowEnd，
    /// 但可以跳过 RowStart 之前的展开与写出。
    /// </summary>
    public readonly int RowStart;

    public readonly int RowEnd;

    /// <summary>
    /// 解码器实际写出的每像素字节数（ADR-035，IR-06 6b）：默认 4（RGBA8 中转或直写）。
    /// 门面直写 Gray8 时传 1，codec 按该值写单通道；<see cref="TryPrepare"/> 的容量校验也用它。
    /// </summary>
    public readonly int OutputBytesPerPixel;

    /// <summary>byte 域请求（现有 codec 调用点保持此构造）。</summary>
    public DecodeRequest(
        ReadOnlySpan<byte> input,
        PixelDestination destination,
        DecodeOptions options,
        DecodeMode mode,
        int rowStart = 0,
        int rowEnd = int.MaxValue,
        int outputBytesPerPixel = 4)
        : this(input, destination, default, 0, OutputDomain.Bytes8, options, mode, rowStart, rowEnd, outputBytesPerPixel)
    {
    }

    /// <summary>float 域请求。</summary>
    public DecodeRequest(
        ReadOnlySpan<byte> input,
        Span<float> floatDestination,
        int floatStride,
        DecodeOptions options,
        DecodeMode mode)
        : this(input, default, floatDestination, floatStride, OutputDomain.Float32, options, mode, 0, int.MaxValue, 4)
    {
    }

    private DecodeRequest(
        ReadOnlySpan<byte> input,
        PixelDestination destination,
        Span<float> floatDestination,
        int floatStride,
        OutputDomain domain,
        DecodeOptions options,
        DecodeMode mode,
        int rowStart,
        int rowEnd,
        int outputBytesPerPixel)
    {
        Input = input;
        Destination = destination;
        FloatDestination = floatDestination;
        FloatStride = floatStride;
        Domain = domain;
        Options = options;
        Mode = mode;
        RowStart = rowStart;
        RowEnd = rowEnd;
        OutputBytesPerPixel = outputBytesPerPixel;
    }

    /// <summary>整图解码（行窗口为全域）。</summary>
    public bool IsFullImage => RowStart <= 0 && RowEnd == int.MaxValue;

    /// <summary>调用方是否已请求取消（ADR-035，IR-21）。解码器在行级或块级边界检查。</summary>
    public bool IsCancellationRequested => Options.CancellationToken.IsCancellationRequested;

    public bool TryPrepare(ImageInfo info, out PixelDestination destination, out byte[]? allocatedRgba, out DecodeError error)
    {
        destination = Destination;
        allocatedRgba = null;
        if (OutputBytesPerPixel <= 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!Options.IsInputLengthValid(Input.Length) || !Options.IsValid(info.Width, info.Height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        // 工作集预算（ADR-035，IR-15）：分配前按实际输出布局估算（TP13-c），超过预算直接拒绝。
        var outputByteCount = (long)info.Width * info.Height * OutputBytesPerPixel;
        if (Options.MaxWorkingSetBytes > 0 && outputByteCount > Options.MaxWorkingSetBytes)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (Mode == DecodeMode.InfoOnly)
        {
            error = DecodeError.None;
            return true;
        }

        if (Mode == DecodeMode.DecodeAllocate)
        {
            if (outputByteCount > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            // 解码器按 OutputBytesPerPixel 写满整幅（全写不变量由 DecodeOverwriteTests 锁定），免去零初始化。
            allocatedRgba = GC.AllocateUninitializedArray<byte>((int)outputByteCount);
            destination = new PixelDestination(allocatedRgba, info.Width * OutputBytesPerPixel);
        }

        // 行窗口模式下目标缓冲只容纳窗口内的行，容量校验按窗口高度而非整图高度。
        var requiredRows = IsFullImage ? info.Height : Math.Min(info.Height, RowEnd) - Math.Max(0, RowStart);
        if (requiredRows <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!DestinationGuard.Ensure(destination.Pixels, destination.Stride, info.Width, requiredRows, OutputBytesPerPixel, out error)) return false;
        return true;
    }

    /// <summary>
    /// float 域的就绪：与 <see cref="TryPrepare"/> 共用输入与尺寸上限，
    /// 目标按 float 个数校验（每像素 4 个 float，RGBA）。
    /// </summary>
    public bool TryPrepareFloat(ImageInfo info, out Span<float> destination, out int strideFloats, out float[]? allocatedFloats, out DecodeError error)
    {
        destination = FloatDestination;
        strideFloats = FloatStride;
        allocatedFloats = null;
        if (!Options.IsInputLengthValid(Input.Length) || !Options.IsValid(info.Width, info.Height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        // TP10/T-G12：float 域补 MaxWorkingSetBytes（与 byte 域同一估算口径：像素缓冲字节数）。
        if (Options.MaxWorkingSetBytes > 0)
        {
            var workingSet = (long)info.Width * info.Height * 16;
            if (workingSet > Options.MaxWorkingSetBytes)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }
        }

        if (Mode == DecodeMode.InfoOnly)
        {
            error = DecodeError.None;
            return true;
        }

        var floatCount = (long)info.Width * info.Height * 4;
        if (Mode == DecodeMode.DecodeAllocate)
        {
            if (floatCount > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            // 浮点解码器写满整幅 RGBA float（见 DecodeOverwriteTests），免去零初始化。
            allocatedFloats = GC.AllocateUninitializedArray<float>((int)floatCount);
            destination = allocatedFloats;
            strideFloats = info.Width * 4;
        }

        if (strideFloats < info.Width * 4 ||
            destination.Length < (long)strideFloats * (info.Height - 1) + (long)info.Width * 4)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        error = DecodeError.None;
        return true;
    }
}

internal readonly struct DecodeResult
{
    public readonly ImageInfo Info;
    public readonly DecodeError Error;
    public readonly byte[]? AllocatedRgba;
    public readonly float[]? AllocatedFloats;

    public DecodeResult(ImageInfo info, DecodeError error, byte[]? allocatedRgba, float[]? allocatedFloats = null)
    {
        Info = info;
        Error = error;
        AllocatedRgba = allocatedRgba;
        AllocatedFloats = allocatedFloats;
    }

    public static DecodeResult Failure(DecodeError error) => new(default, error, null);
}
