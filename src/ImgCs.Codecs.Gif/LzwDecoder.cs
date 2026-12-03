// GIF LZW 解码（LSB 优先打包，码长随字典增长）。三张表合并为 packed int 表（BL-99）。
using System.Runtime.InteropServices;
using ImgCs.Core;

namespace ImgCs.Codecs.Gif;

/// <summary>GIF LZW 解码（LSB 优先打包，码长随字典增长）。</summary>
internal static class LzwDecoder
{
    // LZW 的三张表固定 4096 项、与图像尺寸无关；原为每次解码 new 一次，共约 24 KB，
    // 占 GIF 解码分配基线（33,336 B）的主体。改进程级复用（单线程口径 C-13）。
    // 复用的安全依据：nextCode 每次从 endCode+1 递增，旧槽位只在被写之后才可能被读到。
    // BL-99：prefix(short)/suffix(byte)/first(byte) 三张分散表合并为 packed int 表
    // （bits 0-7 suffix、bits 8-15 first、bits 16-31 prefix），每符号字典写入由三次
    // 分散数组写（三个缓存行）降为一次；walk 链的 suffix 与 prefix 读合并为一次 load。
    [ThreadStatic] private static int[]? _sharedPacked;

    /// <summary>每码串长表（BL-100 同技术迁移到 GIF）：root 码长 1，新条目长 = prefix 长 + 1。供直达写预算倒写位置。</summary>
    [ThreadStatic] private static short[]? _sharedLengths;

    /// <summary>诊断：最近一次 LZW 解码耗时（ms），仅 <see cref="ProfileLzw"/> 为 true 时记录。按线程隔离。</summary>
    [ThreadStatic] internal static double LastLzwMs;

    /// <summary>诊断：最近一次索引平面到 RGBA 的展开耗时（ms），仅 <see cref="ProfileLzw"/> 为 true 时记录。按线程隔离。</summary>
    [ThreadStatic] internal static double LastExpandMs;

    /// <summary>诊断开关：是否记录 LZW 段耗时（供 GIF 解码段归因）。</summary>
    internal static bool ProfileLzw;

    /// <summary>诊断：LZW 段子拆分开关（恒 false；开启后每符号插桩，仅供 --kernel gif-lzw-split 归因用）。</summary>
    internal static bool ProfileSplit;

    /// <summary>诊断：LZW 段子拆分累计（ms）：位读取 / 链回溯 / 写出 / 字典与分支。</summary>
    internal static (double BitsMs, double WalkMs, double WriteMs, double DictMs) LastLzwSplit;

    public static bool TryDecode(ReadOnlySpan<byte> data, int minCodeSize, Span<byte> output, int outputLength, out DecodeError error)
    {
        long startTicks = ProfileLzw ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var result = TryDecodeCore(data, minCodeSize, output, outputLength, out error);
        if (ProfileLzw) LastLzwMs = (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        return result;
    }

    /// <summary>诊断：把计时戳差转成 ms（仅 <see cref="ProfileSplit"/> 为 true 时调用）。</summary>
    private static double SplitTick(long start) => (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private static bool TryDecodeCore(ReadOnlySpan<byte> data, int minCodeSize, Span<byte> output, int outputLength, out DecodeError error)
    {
        error = DecodeError.None;
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;
        var packed = _sharedPacked ??= new int[4096];
        var lengths = _sharedLengths ??= new short[4096];
        var nextCode = endCode + 1;
        var codeSize = minCodeSize + 1;

        for (var i = 0; i < clearCode; i++)
        {
            // 初始码：prefix = -1（0xFFFF 高位）、first = i、suffix = i
            packed[i] = unchecked((int)(0xFFFF0000u | (uint)(i << 8) | (uint)i));
            lengths[i] = 1; // root 码串长 1
        }

        var position = 0;
        var bitBuffer = 0UL;
        var bitCount = 0;
        var previous = -1;
        var written = 0;

        // 输出与字典表的逐字节访问改 ref 直读写（每段一次剩余空间判断，替代每字节边界检查）
        ref var outRef = ref MemoryMarshal.GetReference(output);
        ref var packedRef = ref MemoryMarshal.GetReference(packed.AsSpan());
        ref var lengthsRef = ref MemoryMarshal.GetReference(lengths.AsSpan());

        // 诊断开关每解码读一次（热循环内用本地副本，替代每符号 6 次静态字段读与分支）
        var prof = ProfileSplit;

        while (true)
        {
            var splitStamp = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            while (bitCount < codeSize)
            {
                if (position >= data.Length)
                {
                    if (written == outputLength) return true;
                    error = DecodeError.Truncated;
                    return false;
                }

                if (position + 4 <= data.Length)
                {
                    // GIF 码流无字节填充：4 字节整块读（LSB 优先），一次拼装替代逐字节
                    var chunk = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position, 4));
                    bitBuffer |= (ulong)chunk << bitCount;
                    bitCount += 32;
                    position += 4;
                    continue;
                }

                bitBuffer |= (ulong)data[position++] << bitCount;
                bitCount += 8;
            }

            var code = (int)(bitBuffer & ((1UL << codeSize) - 1));
            bitBuffer >>= codeSize;
            bitCount -= codeSize;

            if (prof) { LastLzwSplit.BitsMs += SplitTick(splitStamp); splitStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

            if (code == clearCode)
            {
                nextCode = endCode + 1;
                codeSize = minCodeSize + 1;
                previous = -1;
                continue;
            }

            if (code == endCode) break;

            if (previous == -1)
            {
                if (code >= clearCode) { error = DecodeError.InvalidData; return false; }
                if (written >= outputLength) { error = DecodeError.InvalidData; return false; }
                System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written++) = (byte)code;
                previous = code;
                continue;
            }

            int current;
            if (code < nextCode)
            {
                current = code;
            }
            else if (code == nextCode)
            {
                current = -1; // 新码：输出前一串 + 首字符
            }
            else
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (prof) { LastLzwSplit.DictMs += SplitTick(splitStamp); splitStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

            var chainWalk = current == -1 ? previous : code;
            var chainBytes = System.Runtime.CompilerServices.Unsafe.Add(ref lengthsRef, chainWalk);
            var totalBytes = current == -1 ? chainBytes + 1 : chainBytes;

            int firstChar;
            if (written + totalBytes <= outputLength)
            {
                // 直达写：lengths 表预算位置，walk 链一趟倒写到 output 尾部，省 stack 中转与逆拷贝
                var pos = written + chainBytes - 1;
                var w = chainWalk;
                while (w >= 0)
                {
                    var entry = System.Runtime.CompilerServices.Unsafe.Add(ref packedRef, w);
                    System.Runtime.CompilerServices.Unsafe.Add(ref outRef, pos--) = (byte)entry;
                    w = entry >> 16;
                }
                firstChar = System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written);
                if (current == -1)
                {
                    System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written + chainBytes) = (byte)firstChar;
                }
                written += totalBytes;
            }
            else
            {
                // 剩余空间放不下整条链（只可能来自截断流）：从 output 尾部倒写，放不下的
                // 链头部丢弃，与原 stack 路径逐字节截断的语义一致。链首字符仍要入字典：
                // walk 结束于 root，其 suffix 即链首字符（与 stack 路径 stack[size-1] 同值）。
                var pos = outputLength - 1;
                var w = chainWalk;
                var remaining = outputLength - written;
                firstChar = 0;
                while (w >= 0)
                {
                    var entry = System.Runtime.CompilerServices.Unsafe.Add(ref packedRef, w);
                    firstChar = (byte)entry;
                    if (remaining > 0)
                    {
                        System.Runtime.CompilerServices.Unsafe.Add(ref outRef, pos--) = (byte)entry;
                        remaining--;
                    }
                    w = entry >> 16;
                }
                written = outputLength;
                if (current == -1)
                {
                    // 新码还要多写一个首字符，已无空间
                    error = DecodeError.InvalidData;
                    return false;
                }
            }

            if (prof) { LastLzwSplit.WriteMs += SplitTick(splitStamp); splitStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
            if (nextCode < 4096)
            {
                // 新条目 = previous 串 + 当前串首字符：suffix = firstChar、first = first[previous]（一次读）、prefix = previous
                var prevEntry = System.Runtime.CompilerServices.Unsafe.Add(ref packedRef, previous);
                System.Runtime.CompilerServices.Unsafe.Add(ref packedRef, nextCode) =
                    (previous << 16) | (((prevEntry >> 8) & 0xFF) << 8) | firstChar;
                System.Runtime.CompilerServices.Unsafe.Add(ref lengthsRef, nextCode) =
                    (short)(System.Runtime.CompilerServices.Unsafe.Add(ref lengthsRef, previous) + 1);
                nextCode++;
                // 与编码端同相：字典条目数到达 2^codeSize 时切换码长（实测对照流按此规则可完整解码）
                if (nextCode == (1 << codeSize) && codeSize < 12) codeSize++;
            }

            previous = code;
            if (prof) { LastLzwSplit.DictMs += SplitTick(splitStamp); }
        }

        if (written != outputLength) { error = DecodeError.Incomplete; return false; }
        return true;
    }
}
