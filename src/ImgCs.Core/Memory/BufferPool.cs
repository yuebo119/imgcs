// 内存基元（ADR-003）：≤1 MB 走 ArrayPool，>1 MB 走分级自管池；池有上限与溢出信号。
using System.Buffers;
using System.Collections.Concurrent;

namespace ImgCs.Core.Memory;

/// <summary>
/// 两级池。租借必归还，禁止跨调用持有；所有计数为线程安全（NFR-05）。
/// </summary>
internal static class BufferPool
{
    /// <summary>ArrayPool 上限：1 MB（ADR-003 决策 2）。</summary>
    public const int ArrayPoolLimit = 1 << 20;

    /// <summary>自管档位：4 MB、16 MB。超过最高档走直分配并计入溢出。</summary>
    private static readonly int[] TierSizes = [4 << 20, 16 << 20];

    private const int MaxBuffersPerTier = 4;

    private static readonly ConcurrentBag<byte[]>[] TierBags = CreateBags();
    private static readonly int[] TierCounts = new int[TierSizes.Length];

    private static long _outstandingBytes;
    private static long _outstandingRentals;
    private static long _overflowRentals;
    private static long _rentals;
    private static long _returns;

    /// <summary>当前未归还的字节数（测试用）。</summary>
    public static long OutstandingBytes => Interlocked.Read(ref _outstandingBytes);

    /// <summary>当前未归还的租借次数。</summary>
    public static long OutstandingRentals => Interlocked.Read(ref _outstandingRentals);

    /// <summary>因池满或超过最高档而直接分配的累计次数。</summary>
    public static long OverflowRentals => Interlocked.Read(ref _overflowRentals);

    /// <summary>累计租借次数。</summary>
    public static long Rentals => Interlocked.Read(ref _rentals);

    /// <summary>累计归还次数。</summary>
    public static long Returns => Interlocked.Read(ref _returns);

    /// <summary>
    /// 租借至少 <paramref name="minimumSize"/> 字节的缓冲。返回的数组长度可能更大。
    /// </summary>
    public static byte[] Rent(int minimumSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumSize);

        Interlocked.Increment(ref _rentals);
        var array = minimumSize <= ArrayPoolLimit ? ArrayPool<byte>.Shared.Rent(minimumSize) : RentTier(minimumSize);
        Interlocked.Add(ref _outstandingBytes, array.Length);
        Interlocked.Increment(ref _outstandingRentals);
        return array;
    }

    /// <summary>归还租借的缓冲。非本池租借的数组按其长度同样处理，不抛异常。</summary>
    public static void Return(byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        Interlocked.Increment(ref _returns);
        Interlocked.Add(ref _outstandingBytes, -buffer.Length);
        Interlocked.Decrement(ref _outstandingRentals);

        if (buffer.Length <= ArrayPoolLimit)
        {
            ArrayPool<byte>.Shared.Return(buffer);
            return;
        }

        var tier = TierIndex(buffer.Length);
        if (tier < 0)
        {
            return; // 超池直分配，交回 GC
        }

        // 只回收本池记过账的缓冲：计数值在租借时增加，归还时减少。
        var remaining = Interlocked.Decrement(ref TierCounts[tier]);
        if (remaining >= 0)
        {
            TierBags[tier].Add(buffer);
        }
        else
        {
            Interlocked.Increment(ref TierCounts[tier]);
        }
    }

    private static byte[] RentTier(int minimumSize)
    {
        var tier = TierIndex(minimumSize);
        if (tier < 0)
        {
            Interlocked.Increment(ref _overflowRentals);
            return new byte[minimumSize];
        }

        if (TierBags[tier].TryTake(out var buffered))
        {
            Interlocked.Decrement(ref TierCounts[tier]);
            return buffered;
        }

        if (Interlocked.Increment(ref TierCounts[tier]) > MaxBuffersPerTier)
        {
            // 该档位已满：不计入池，直接分配并记溢出。
            Interlocked.Decrement(ref TierCounts[tier]);
            Interlocked.Increment(ref _overflowRentals);
        }

        return new byte[TierSizes[tier]];
    }

    private static int TierIndex(int size)
    {
        for (var i = 0; i < TierSizes.Length; i++)
        {
            if (size <= TierSizes[i]) return i;
        }

        return -1;
    }

    private static ConcurrentBag<byte[]>[] CreateBags()
    {
        var bags = new ConcurrentBag<byte[]>[TierSizes.Length];
        for (var i = 0; i < bags.Length; i++) bags[i] = [];
        return bags;
    }
}
