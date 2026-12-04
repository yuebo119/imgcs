using System.Buffers.Binary;

namespace ImgCs.Codecs.Webp;

internal ref struct Vp8lBitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _bytePosition;
    private ulong _buffer;
    private int _bitCount;

    public Vp8lBitReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _bytePosition = 0;
        _buffer = 0;
        _bitCount = 0;
    }

    /// <summary>补足到至少 <paramref name="count"/> 位。bulk 形态一次读入多字节，段尾回退逐字节。</summary>
    /// AggressiveInlining（2026-11-29 汇编级简化）：JitDisasm 显示 TryReadBits 内每次位不足一次 call。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private bool Refill(int count)
    {
        while (_bitCount < count)
        {
            if (_bitCount > 64 - 8)
            {
                break; // 缓冲放不下整字节（count ≤ 24 时不会到达，防御性保留）
            }

            if (_bytePosition + 8 <= _data.Length)
            {
                var chunk = BinaryPrimitives.ReadUInt64LittleEndian(_data.Slice(_bytePosition, 8));
                var takeBytes = (64 - _bitCount) >> 3;
                if (takeBytes == 0)
                {
                    break;
                }

                if (takeBytes > 8)
                {
                    takeBytes = 8;
                }

                var takeBits = takeBytes << 3;
                // takeBits == 64 时 (1UL << 64) 会被 C# 掩成位移 0，掩码须特判
                var mask = takeBits >= 64 ? ulong.MaxValue : (1UL << takeBits) - 1;
                _buffer |= (chunk & mask) << _bitCount;
                _bitCount += takeBits;
                _bytePosition += takeBytes;
                continue;
            }

            if (_bytePosition >= _data.Length) return false;
            _buffer |= (ulong)_data[_bytePosition++] << _bitCount;
            _bitCount += 8;
        }

        return _bitCount >= count;
    }

    public bool TryReadBits(int count, out int value)
    {
        value = 0;
        if (count < 0 || count > 24) return false;
        if (_bitCount < count && !Refill(count)) return false;

        value = (int)(_buffer & ((1UL << count) - 1));
        _buffer >>= count;
        _bitCount -= count;
        return true;
    }

    /// <summary>LSB 序查看低 8 位（不补位不消费；调用方须先用 <see cref="HasBits"/> 确认）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public int PeekLsb8() => (int)(_buffer & 0xFF);

    /// <summary>缓冲中可用位数是否已达 <paramref name="count"/>（不含补位）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public bool HasBits(int count) => _bitCount >= count;

    public int ReadBits(int count) => TryReadBits(count, out var value) ? value : 0;

    /// <summary>查看接下来的 <paramref name="count"/> 位但不消费（LSB 序，最低位是下一位）。</summary>
    public bool TryPeekBits(int count, out int value)
    {
        value = 0;
        if (count < 0 || count > 24) return false;
        if (_bitCount < count && !Refill(count)) return false;

        value = (int)(_buffer & ((1UL << count) - 1));
        return true;
    }

    /// <summary>丢弃 <paramref name="count"/> 位。调用方须先确保位足够（通常紧接一次成功的 TryPeekBits）。</summary>
    public void Consume(int count)
    {
        if (count <= 0) return;
        _buffer >>= count;
        _bitCount -= count;
    }

    public bool TryReadBit(out int bit)
    {
        bit = 0;
        if (_bitCount < 1 && !Refill()) return false;
        bit = (int)(_buffer & 1);
        _buffer >>= 1;
        _bitCount--;
        return true;
    }

    private bool Refill()
    {
        if (_bytePosition >= _data.Length) return false;
        _buffer |= (ulong)_data[_bytePosition++] << _bitCount;
        _bitCount += 8;
        return true;
    }

    public int ReadBit() => TryReadBit(out var bit) ? bit : 0;

    /// <summary>位流与缓冲均已耗尽。解码主循环在像素未满时据此判截断（P0-B03）。</summary>
    public bool AtEnd => _bytePosition >= _data.Length && _bitCount == 0;

    /// <summary>尚未消费的位数（缓冲内 + 未读字节）；用于位流前置校验（P0-F02 组数上限）。</summary>
    public long RemainingBits => (long)(_data.Length - _bytePosition) * 8 + _bitCount;

    public int BitPosition => (_bytePosition * 8) - _bitCount;
}
