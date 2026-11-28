// JPEG 熵段的位读取器：MSB 优先，字级 refill（microform 第四层第 8 条），识别 0xFF00 填充与标记边界。
// 位置跟踪只在重启标记处需要，按「已读入数据字节数」在被查询时从段首重扫，
// 热路径（每符号一次 Consume）不再维护逐字节偏移队列。
using System.Runtime.CompilerServices;

namespace ImgCs.Codecs.Jpeg;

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

    /// <summary>已读入缓冲的数据字节数（不含被跳过的 0x00 填充字节）。</summary>
    private int _dataBytesRead;

    /// <summary>累计消费的位数（含被丢弃的对齐位）。</summary>
    private int _bitsRead;

    public EntropyBitReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _offset = 0;
        _buffer = 0;
        _bitCount = 0;
        _hitMarker = false;
        _dataBytesRead = 0;
        _bitsRead = 0;
    }

    /// <summary>累计消费位数（测试与诊断用）。</summary>
    public readonly int BitsRead => _bitsRead;

    /// <summary>是否已到达标记边界（此后的数据不属于本熵段）。</summary>
    public readonly bool HitMarker => _hitMarker;

    /// <summary>
    /// 下一个未消费数据字节的文件偏移。缓冲为空时等于已读位置。
    /// 只在重启标记定位与诊断时读取，因此按需从段首重扫，不维护逐字节队列。
    /// </summary>
    public readonly int Position
    {
        get
        {
            if (_bitCount == 0) return _offset;

            // 缓冲里仍有 ceil(bitCount / 8) 个数据字节未被消费，其余已消费的字节要跳过（含其后的填充字节）。
            var bufferedBytes = (_bitCount + 7) >> 3;
            var skip = _dataBytesRead - bufferedBytes;
            var offset = 0;
            for (var i = 0; i < skip; i++)
            {
                offset = offset + 1 < _data.Length && _data[offset] == 0xFF && _data[offset + 1] == 0x00
                    ? offset + 2
                    : offset + 1;
            }

            return offset;
        }
    }

    /// <summary>盘上已到达的标记偏移；未遇到标记时为 -1。</summary>
    public readonly int MarkerOffset => _hitMarker ? _offset : -1;

    /// <summary>读取 <paramref name="count"/> 位（0 至 32），返回无符号值。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Consume(int count)
    {
        if (count <= 0) return;

        _buffer <<= count;
        _bitCount -= count;
        _bitsRead += count;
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

    private bool Refill(int need)
    {
        while (_bitCount <= 64 - 8 && _bitCount < need)
        {
            if (_offset >= _data.Length)
            {
                _hitMarker = true;
                return false;
            }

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

            _dataBytesRead++;
            _buffer |= (ulong)value << (64 - 8 - _bitCount);
            _bitCount += 8;
        }

        return _bitCount >= need;
    }
}
