using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Tiff;

/// <summary>
/// TIFF LZW 编码：MSB 优先打包，早切换（early change），与 <c>LzwDecoder</c> 对齐。
/// 码宽 9 至 12 位，Clear 256 / EOI 257，表满 4096 时写 Clear 并重置。
/// </summary>
internal static class TiffLzwEncoder
{
    private const int ClearCode = 256;
    private const int EndCode = 257;
    private const int FirstFreeCode = 258;
    private const int MaxCodes = 4096;

    public static byte[] Encode(ReadOnlySpan<byte> raw, out int length)
    {
        // 最坏情况每输入字节一个码，12 位；2× + 1 KB 足够。
        var buffer = BufferPool.Rent(raw.Length * 2 + 1024);
        var writer = new BitWriter(buffer);
        writer.Write(ClearCode, 9);

        if (raw.Length == 0)
        {
            writer.Write(EndCode, 9);
            writer.Flush();
            length = writer.Position;
            return buffer;
        }

        var table = new Dictionary<int, int>();
        var codeSize = 9;
        var nextCode = FirstFreeCode;
        var current = (int)raw[0];

        for (var i = 1; i < raw.Length; i++)
        {
            var next = raw[i];
            var key = (current << 8) | next;
            if (table.TryGetValue(key, out var code))
            {
                current = code;
                continue;
            }

            writer.Write(current, codeSize);
            if (nextCode < MaxCodes)
            {
                table[key] = nextCode++;
                // 解码器比编码器少一条表项，按 (1<<codeSize)-1 提前切换补偿；
                // 编码器因此用标准阈值 1<<codeSize，二者才能在同一个码上换宽。
                if (nextCode == (1 << codeSize) && codeSize < 12)
                {
                    codeSize++;
                }
            }
            else
            {
                writer.Write(ClearCode, codeSize);
                table.Clear();
                codeSize = 9;
                nextCode = FirstFreeCode;
            }

            current = next;
        }

        writer.Write(current, codeSize);
        writer.Write(EndCode, codeSize);
        writer.Flush();
        length = writer.Position;
        return buffer;
    }

    private struct BitWriter
    {
        private readonly byte[] _buffer;
        private int _bitBuffer;
        private int _bitCount;
        private int _position;

        public BitWriter(byte[] buffer)
        {
            _buffer = buffer;
            _bitBuffer = 0;
            _bitCount = 0;
            _position = 0;
        }

        public readonly int Position => _position;

        public void Write(int code, int bits)
        {
            _bitBuffer = (_bitBuffer << bits) | (code & ((1 << bits) - 1));
            _bitCount += bits;
            while (_bitCount >= 8)
            {
                _bitCount -= 8;
                _buffer[_position++] = (byte)(_bitBuffer >> _bitCount);
                _bitBuffer &= (1 << _bitCount) - 1;
            }
        }

        public void Flush()
        {
            if (_bitCount > 0)
            {
                _buffer[_position++] = (byte)(_bitBuffer << (8 - _bitCount));
                _bitCount = 0;
                _bitBuffer = 0;
            }
        }
    }
}
