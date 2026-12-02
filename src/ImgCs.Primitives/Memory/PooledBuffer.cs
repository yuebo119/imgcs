// 池缓冲所有权包装（ADR-003 的租借纪律的编译期载体）：
// ref struct 不可装箱、不可作字段、不可跨 await，把「租借必归还」从人工契约变成 using 作用域。
namespace ImgCs.Primitives.Memory;

/// <summary>
/// 池缓冲的所有权包装。<see cref="Dispose"/> 幂等，重复调用只归还一次。
/// </summary>
/// <remarks>
/// ref struct 仍可在栈上复制给第二个变量，复制后两侧 <see cref="Dispose"/> 会双重归还；
/// 禁止把本类型赋值给第二个变量（DEBUG 池门禁会抛「同一缓冲被重复归还」）。
/// </remarks>
internal ref struct PooledBuffer
{
    private byte[]? _array;
    private readonly int _requestedLength;

    public PooledBuffer(int minimumSize)
    {
        _array = BufferPool.Rent(minimumSize);
        _requestedLength = minimumSize;
    }

    /// <summary>请求长度视图。完整性判据用这个，不用 <see cref="Capacity"/>。</summary>
    public Span<byte> View => _array!.AsSpan(0, _requestedLength);

    /// <summary>池实际容量，可能大于请求长度。仅用于依赖「容量 ≥ 请求」的调用方。</summary>
    public Span<byte> Capacity => _array!;

    public void Dispose()
    {
        var array = _array;
        if (array is null) return;
        _array = null;
        BufferPool.Return(array);
    }
}
