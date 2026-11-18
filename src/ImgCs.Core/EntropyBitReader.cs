// JPEG 熵段的位读取器：MSB 优先，字级 refill（microform 第四层第 8 条），识别 0xFF00 填充与标记边界。
// 位置跟踪按「未消费的数据字节」维护文件偏移队列（InlineArray，无堆分配），供重启标记定位使用。
using System.Runtime.CompilerServices;

namespace ImgCs.Core;

/// <summary>
/// 熵编码数据段的位读取器。数据段内的 0xFF 后必须跟 0x00（字节填充）；
/// 遇到 0xFF 后跟非零字节即为标记，读取器进入饱和状态，后续读取一律失败。
/// </summary>
internal ref struct EntropyBitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _offset;
    private ulong _buffer;
    private int _bitCount;
    private bool _hitMarker;

    /// <summary>未消费数据字节的文件偏移（最多 8 个，缓冲最多容纳 8 字节）。</summary>
    private ByteOffsets _pendingOffsets;
    private int _pendingCount;

    /// <summary>当前前导字节尚未消费的位数（1 至 8）。</summary>
    private int _frontBits;

    /// <summary>累计消费的位数（含被丢弃的对齐位）。</summary>
    private int _bitsRead;

    public EntropyBitReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _offset = 0;
        _buffer = 0;
        _bitCount = 0;
        _hitMarker = false;
        _pendingOffsets = default;
        _pendingCount = 0;
        _frontBits = 0;
        _bitsRead = 0;
    }

    /// <summary>累计消费位数（测试与诊断用）。</summary>
    public readonly int BitsRead => _bitsRead;

    /// <summary>是否已到达标记边界（此后的数据不属于本熵段）。</summary>
    public readonly bool HitMarker => _hitMarker;

    /// <summary>
    /// 下一个未消费数据字节的文件偏移。缓冲为空时等于已读位置。
    /// </summary>
    public readonly int Position => _pendingCount == 0 ? _offset : _pendingOffsets[0];

    /// <summary>盘上已到达的标记偏移；未遇到标记时为 -1。</summary>
    public readonly int MarkerOffset => _hitMarker ? _offset : -1;

    /// <summary>读取 <paramref name="count"/> 位（0 至 32），返回无符号值。</summary>
    public bool TryReadBits(int count, out int value)
    {
        value = 0;
        if (count == 0) return true;
        if (count < 0 || count > 32) return false;

        if (_bitCount < count && !Refill(count)) return false;

        value = (int)(_buffer >> (64 - count));
        Consume(count);
        return true;
    }

    /// <summary>读取一位。</summary>
    public bool TryReadBit(out int value) => TryReadBits(1, out value);

    /// <summary>查看接下来的 <paramref name="count"/> 位但不消费。位不足时失败。</summary>
    public bool TryPeekBits(int count, out int value)
    {
        value = 0;
        if (count == 0) return true;
        if (count < 0 || count > 32) return false;
        if (_bitCount < count && !Refill(count)) return false;

        value = (int)(_buffer >> (64 - count));
        return true;
    }

    /// <summary>丢弃 <paramref name="count"/> 位。调用方须确保位足够（用于快表命中后消费）。</summary>
    public void Consume(int count)
    {
        if (count <= 0) return;

        _buffer <<= count;
        _bitCount -= count;
        _bitsRead += count;

        var remaining = count;
        if (remaining < _frontBits)
        {
            _frontBits -= remaining;
            return;
        }

        remaining -= _frontBits;
        PopOffset();
        while (remaining >= 8)
        {
            remaining -= 8;
            PopOffset();
        }

        _frontBits = _pendingCount == 0 ? 0 : 8 - remaining;
    }

    /// <summary>丢弃当前字节内剩余位（重启标记前与扫描结束前的对齐）。</summary>
    public void AlignToByte()
    {
        var drop = _bitCount % 8;
        Consume(drop);
    }

    /// <summary>对齐到字节边界并返回下一个未消费数据字节的文件偏移（用于定位重启标记）。</summary>
    public int AlignToByteAndGetPosition()
    {
        AlignToByte();
        return Position;
    }

    private void PopOffset()
    {
        if (_pendingCount == 0) return;

        for (var i = 1; i < _pendingCount; i++) _pendingOffsets[i - 1] = _pendingOffsets[i];
        _pendingCount--;
        if (_pendingCount == 0) _frontBits = 0;
    }

    private bool Refill(int need)
    {
        while (_bitCount <= 64 - 8 && _bitCount < need)
        {
            if (_offset >= _data.Length)
            {
                _hitMarker = true;
                return false;
            }

            var fileOffset = _offset;
            var value = _data[_offset];
            if (value == 0xFF)
            {
                if (_offset + 1 >= _data.Length)
                {
                    _hitMarker = true;
                    return false;
                }

                var next = _data[_offset + 1];
                if (next != 0x00)
                {
                    // 标记边界：不再提供位，剩余数据由段解析器处理。
                    _hitMarker = true;
                    return false;
                }

                _offset += 2; // 跳过填充字节 0x00
            }
            else
            {
                _offset++;
            }

            if (_pendingCount == 0) _frontBits = 8;
            _pendingOffsets[_pendingCount++] = fileOffset;
            _buffer |= (ulong)value << (64 - 8 - _bitCount);
            _bitCount += 8;
        }

        return _bitCount >= need;
    }

    /// <summary>最多 8 个偏移的栈内队列，避免每次重启都分配数组。</summary>
    [InlineArray(8)]
    private struct ByteOffsets
    {
        private int _element0;
    }
}
