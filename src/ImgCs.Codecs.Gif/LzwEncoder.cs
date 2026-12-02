// GIF LZW 编码（LSB 优先打包）。开放寻址表替代 Dictionary，池租借输出缓冲。
using System.Buffers;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Gif;

/// <summary>GIF LZW 编码（LSB 优先打包）。</summary>
internal static class LzwEncoder
{
    private const int MaxCodes = 4096;
    private const int TableSlots = 8192; // 2× 最大码数，开放寻址负载 ≤0.5

    /// <summary>精确长度版（测试与探针用）：内部走池租借，返回裁剪后的独立数组。</summary>
    public static byte[] Encode(byte[] indices, int minCodeSize)
    {
        var buffer = Encode(indices.AsSpan(), minCodeSize, out var length);
        try
        {
            return buffer.AsSpan(0, length).ToArray();
        }
        finally
        {
            BufferPool.Return(buffer);
        }
    }

    /// <summary>池租借版（生产路径）：返回的缓冲由调用方用 BufferPool.Return 归还，<paramref name="length"/> 为有效字节数。</summary>
    internal static byte[] Encode(ReadOnlySpan<byte> indices, int minCodeSize, out int length)
    {
        length = 0;
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;
        var allocStart = GifCodec.AllocNow();
        var output = BufferPool.Rent(indices.Length * 2 + 16);
        GifCodec.AllocMark("lzw-output", ref allocStart);
        var outputLength = 0;
        var bitBuffer = 0;
        var bitCount = 0;
        var codeSize = minCodeSize + 1;
        var nextCode = endCode + 1;
        // 开放寻址表替代 Dictionary<int,int>：每像素一次查找，Dictionary 的哈希与探测占 LZW 编码的大头
        var keys = ArrayPool<int>.Shared.Rent(TableSlots);
        var values = ArrayPool<int>.Shared.Rent(TableSlots);
        Array.Fill(keys, -1, 0, TableSlots);

        try
        {
            void WriteCode(int code)
            {
                bitBuffer |= code << bitCount;
                bitCount += codeSize;
                while (bitCount >= 8)
                {
                    output[outputLength++] = (byte)bitBuffer;
                    bitBuffer >>= 8;
                    bitCount -= 8;
                }
            }

            WriteCode(clearCode);

            // 字典访问保持 Span 索引：改成 ref 直读写实测更慢（13.91 → 14.92 ms），
            // 表长固定为 8192，JIT 已消除边界检查，ref 化只增加参数传递成本
            var current = indices.Length > 0 ? indices[0] : 0;
            for (var i = 1; i < indices.Length; i++)
            {
                var next = indices[i];
                var key = (current << 8) | next;
                // Knuth 乘法哈希（0x9E3779B1）取高 13 位：TableSlots = 8192
                var slot = (int)((uint)key * 0x9E3779B1u >> 19);
                var found = false;
                while (true)
                {
                    var existing = keys[slot];
                    if (existing == key)
                    {
                        current = values[slot];
                        found = true;
                        break;
                    }

                    if (existing < 0) break;
                    slot = (slot + 1) & (TableSlots - 1);
                }

                if (found) continue;

                WriteCode(current);
                if (nextCode < MaxCodes)
                {
                    keys[slot] = key;
                    values[slot] = nextCode++;
                    // 编码端字典比解码端多一条，故在 2^codeSize + 1 处切档；解码端在 2^codeSize 处切档
                    if (nextCode == (1 << codeSize) + 1 && codeSize < 12) codeSize++;
                }
                else
                {
                    WriteCode(clearCode);
                    Array.Fill(keys, -1, 0, TableSlots);
                    nextCode = endCode + 1;
                    codeSize = minCodeSize + 1;
                }

                current = next;
            }

            if (indices.Length > 0) WriteCode(current);
            WriteCode(endCode);
            if (bitCount > 0) output[outputLength++] = (byte)bitBuffer;
            GifCodec.AllocMark("lzw-rest", ref allocStart);
            length = outputLength;
            return output;
        }
        catch
        {
            BufferPool.Return(output);
            throw;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(keys);
            ArrayPool<int>.Shared.Return(values);
        }
    }
}
