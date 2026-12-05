namespace ImgCs;

/// <summary>
/// 动画帧快照（ADR-019）。像素已合成到画布，调用方不需要自己处理 disposal / blend。
/// <para>
/// 每帧都是整画布大小（<see cref="Pixels"/> 长度 = 画布宽 × 高 × 4）。
/// 帧数多的大动图内存开销是「帧数 × 画布」，因此
/// <c>ImageCodec.TryEnumerateFrames</c> 收 <see cref="ICollection{T}"/>，
/// 调用方可传自定义集合实现流式消费。
/// </para>
/// </summary>
public readonly struct AnimationFrame
{
    private readonly ReadOnlyMemory<byte> _pixels;

    /// <summary>构造动画帧；延迟为负时按 0 归一（尺寸不做归一，由调用方保证）。</summary>
    public AnimationFrame(ReadOnlyMemory<byte> pixels, int delayMilliseconds, int left, int top, int width, int height)
    {
        _pixels = pixels;
        DelayMilliseconds = delayMilliseconds < 0 ? 0 : delayMilliseconds;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    /// <summary>已合成到画布的 RGBA8 像素，长度 = 画布宽 × 高 × 4。</summary>
    public ReadOnlyMemory<byte> Pixels => _pixels;

    /// <summary>该帧的显示时长（毫秒）；格式未声明时为 0。</summary>
    public int DelayMilliseconds { get; }

    /// <summary>该帧源区域在画布上的左边界（合成前的区域信息，供诊断用）。</summary>
    public int Left { get; }

    /// <summary>该帧源区域在画布上的上边界。</summary>
    public int Top { get; }

    /// <summary>该帧源区域宽度。</summary>
    public int Width { get; }

    /// <summary>该帧源区域高度。</summary>
    public int Height { get; }
}
