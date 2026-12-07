namespace ImgCs;

/// <summary>
/// 动画信息快照（ADR-032）：只读容器头与帧数/循环次数，不解码像素。
/// <para>
/// 静态图返回 <see cref="FrameCount"/> = 1、<see cref="LoopCount"/> = 0；
/// 未知格式由入口返回 <see cref="DecodeError.InvalidSignature"/>。
/// </para>
/// </summary>
public readonly struct AnimationInfo : IEquatable<AnimationInfo>
{
    /// <summary>构造动画信息；负值按 0 归一。</summary>
    public AnimationInfo(ImageFormat format, int width, int height, int frameCount, int loopCount)
    {
        Format = format;
        Width = width;
        Height = height;
        FrameCount = frameCount < 0 ? 0 : frameCount;
        LoopCount = loopCount < 0 ? 0 : loopCount;
    }

    /// <summary>识别出的格式。</summary>
    public ImageFormat Format { get; }

    /// <summary>画布宽度，正整数。</summary>
    public int Width { get; }

    /// <summary>画布高度，正整数。</summary>
    public int Height { get; }

    /// <summary>帧数；静态图为 1。</summary>
    public int FrameCount { get; }

    /// <summary>循环次数：0 表示无限循环；静态图或容器未声明循环为 0。</summary>
    public int LoopCount { get; }

    /// <inheritdoc/>
    public bool Equals(AnimationInfo other) =>
        Format == other.Format && Width == other.Width && Height == other.Height &&
        FrameCount == other.FrameCount && LoopCount == other.LoopCount;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is AnimationInfo other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine((byte)Format, Width, Height, FrameCount, LoopCount);

    /// <summary>逐字段相等。</summary>
    public static bool operator ==(AnimationInfo left, AnimationInfo right) => left.Equals(right);

    /// <summary>逐字段不等。</summary>
    public static bool operator !=(AnimationInfo left, AnimationInfo right) => !left.Equals(right);

    /// <inheritdoc/>
    public override string ToString() =>
        $"{Format} {Width}x{Height} frames={FrameCount} loop={LoopCount}";
}
