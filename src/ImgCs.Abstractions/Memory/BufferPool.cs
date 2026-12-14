// 内存基元（ADR-003）：≤1 MB 走 ArrayPool，>1 MB 走分级自管池；池有上限与溢出信号。
// ADR-017：随原语层迁至 ImgCs.Primitives，供 Core、Codecs 与 Imaging 共用。
using System.Buffers;
using System.Collections.Concurrent;

namespace ImgCs.Primitives.Memory;

/// <summary>
/// 两级池。租借必归还，禁止跨调用持有；所有计数为线程安全（NFR-05）。
/// </summary>
internal static class BufferPool
{
    /// <summary>ArrayPool 上限：1 MB（ADR-003 决策 2）。</summary>
    public const int ArrayPoolLimit = 1 << 20;

    /// <summary>自管档位：4 MB、16 MB、64 MB（TP12，吸收原两处 LargePool 64 MiB × 2）。超过最高档走直分配并计入溢出。</summary>
    private static readonly int[] TierSizes = [4 << 20, 16 << 20, 64 << 20];

    private const int MaxBuffersPerTier = 4;

    private static readonly ConcurrentBag<byte[]>[] TierBags = CreateBags();

    /// <summary>
    /// 每个档位「本池拥有的记账块」数（池中 + 借出中；只增不减，超限时回滚）。
    /// 旧实现把计数当「借出记账」并在命中时自减，命中一次后计数转负，后续归还会因 remaining &lt; 0 被丢弃，
    /// 池被清空一次就再也收不回：PNG 解码因此每轮重新分配 5.45 MB（1024×768 Noise）。
    /// </summary>
    private static readonly int[] TierOwned = new int[TierSizes.Length];

    private static long _outstandingBytes;
    private static long _outstandingRentals;
    private static long _overflowRentals;
    private static long _rentals;
    private static long _returns;
    private static long _foreignReturns;

    // ---- 所有权表（D-1，2026-12-14）----
    // 固定开地址表，零逐次分配（ConcurrentDictionary 方案因每租借点节点分配触发 EXR 分配门禁）。
    // 只记录「本池租出且未归还」的数组：插入线性探测，删除留墓碑，容量按并发在借峰设计
    // （解码/编码的在借数组为个位数到几十），1024 槽约 8 KB，一次性静态占用。
    // 表满或探测超限时不登记：归还时按外来数组处理（不入池），方向是安全的一侧。
    private const int OwnedSlotCount = 1024;
    private const int OwnedMaxProbes = 32;
    private static readonly byte[] OwnedTombstone = [];
    private static readonly byte[]?[] OwnedSlots = new byte[]?[OwnedSlotCount];
    private static readonly object OwnedLock = new();

#if DEBUG
    // 仅 DEBUG 记录数组租借状态；Release 不保留该表，也不增加租借/归还开销。
    private const int Rented = 0;
    private const int Returned = 1;
    private const int ForeignReturned = 2;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], RentalState> RentalStates = new();

    private sealed class RentalState
    {
        // 新登记视为已归还；外来数组首次归还记 ForeignReturned。
        public int State = Returned;
    }
#endif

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

    /// <summary>累计「非本池租出的数组被归还」次数（测试与诊断用）。此类数组不入池。</summary>
    public static long ForeignReturns => Interlocked.Read(ref _foreignReturns);

    /// <summary>
    /// 当前池内可复用的档位块总数（测试与诊断用）。
    /// 池命中后此值不变、归还后增加，是「池确实在回收」的直接证据：
    /// 旧记账缺陷下它会在首次清空后永久为 0。
    /// </summary>
    public static int PooledTierBuffers
    {
        get
        {
            var total = 0;
            for (var i = 0; i < TierBags.Length; i++) total += TierBags[i].Count;
            return total;
        }
    }

    /// <summary>
    /// 租借至少 <paramref name="minimumSize"/> 字节的缓冲。返回的数组长度可能更大。
    /// </summary>
    public static byte[] Rent(int minimumSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumSize);

        Interlocked.Increment(ref _rentals);
        var array = minimumSize <= ArrayPoolLimit ? ArrayPool<byte>.Shared.Rent(minimumSize) : RentTier(minimumSize);
#if DEBUG
        var state = RentalStates.GetValue(array, _ => new RentalState());
        var observed = Interlocked.CompareExchange(ref state.State, Rented, Returned);
        if (observed == ForeignReturned)
        {
            observed = Interlocked.CompareExchange(ref state.State, Rented, ForeignReturned);
        }

        if (observed != Returned && observed != ForeignReturned)
        {
            throw new InvalidOperationException("检测到缓冲在未归还时被重复租借。");
        }
#endif
        Interlocked.Add(ref _outstandingBytes, array.Length);
        Interlocked.Increment(ref _outstandingRentals);
        RegisterOwned(array);
        return array;
    }

    /// <summary>
    /// 租借至少 <paramref name="minimumSize"/> 字节的缓冲，并返回仅覆盖请求长度的视图。
    /// 数组仍由调用方负责 <see cref="Return"/>；需要实际池容量的调用方继续使用单参数重载。
    /// </summary>
    public static byte[] Rent(int minimumSize, out Span<byte> requestedView)
    {
        var buffer = Rent(minimumSize);
        requestedView = buffer.AsSpan(0, minimumSize);
        return buffer;
    }

    /// <summary>归还租借的缓冲。非本池租借的数组按其长度同样处理，不抛异常。</summary>
    public static void Return(byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);

#if DEBUG
        var added = false;
        if (!RentalStates.TryGetValue(buffer, out var state))
        {
            try
            {
                RentalStates.Add(buffer, new RentalState { State = ForeignReturned });
                added = true;
            }
            catch (ArgumentException)
            {
                // 并发首次归还：另一个线程已登记，继续走统一状态检查。
                if (!RentalStates.TryGetValue(buffer, out state)) throw;
            }
        }

        if (!added)
        {
            if (state is null) throw new InvalidOperationException("无法登记缓冲归还状态。");
            var observed = Interlocked.Exchange(ref state.State, Returned);
            if (observed != Rented)
            {
                throw new InvalidOperationException("检测到同一缓冲被重复归还。");
            }
        }
#endif
        // 所有权校验先于计数（D-1）：外来数组不入池，也不参与未归还字节与次数记账。
        if (!UnregisterOwned(buffer))
        {
            Interlocked.Increment(ref _foreignReturns);
            return;
        }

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

        // 只有与档位尺寸完全一致的块才是池块；其他长度（超池直分配）交回 GC。
        if (buffer.Length != TierSizes[tier])
        {
            return;
        }

        TierBags[tier].Add(buffer);

        // 池中块数受上限约束：超限的块归还时丢弃，避免池无界增长（它们从不是记账块）。
        if (TierBags[tier].Count > MaxBuffersPerTier && TierBags[tier].TryTake(out _))
        {
            Interlocked.Decrement(ref TierOwned[tier]);
        }
    }

    /// <summary>
    /// 清空自管池（探针与对照测量用）：把每个档位的池块全部取走，模拟「池每轮为空、只能新分配」的旧行为。
    /// 只清本池自管的档位块，ArrayPool 小缓冲不受影响。
    /// </summary>
    internal static void ClearPool()
    {
        for (var i = 0; i < TierBags.Length; i++)
        {
            while (TierBags[i].TryTake(out _))
            {
                Interlocked.Decrement(ref TierOwned[i]);
            }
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

        // 池中优先：记账块数不变（它本来就是本池拥有的）。
        if (TierBags[tier].TryTake(out var buffered))
        {
            return buffered;
        }

        // 池空：本档拥有块数未达上限时新建记账块并 +1，否则直分配（不记账）。
        // 两条路径都返回档位尺寸——调用方存在「返回长度必须 ≥ 请求」的依赖
        // （如 PNG 编码的 MemoryStream(buffer, writable) 不可扩展，压缩输出可达 raw×1.25）。
        // TP12/P1-G01：三路径同权重——命中不变、新建 +1、直分配 0、超限丢弃 -1；
        // 旧实现超限分支先 Increment 再回滚与本路径等价，但与溢出计数口径混在一起，
        // 现统一为「仅新建记账块时计数」单一口径。
        if (Interlocked.Increment(ref TierOwned[tier]) > MaxBuffersPerTier)
        {
            Interlocked.Decrement(ref TierOwned[tier]);
            Interlocked.Increment(ref _overflowRentals);
        }

        return new byte[TierSizes[tier]];
    }

    private static int OwnedSlot(byte[] array) =>
        (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(array) & 0x7FFF_FFFF) % OwnedSlotCount;

    /// <summary>登记在借数组；表满或探测超限时放弃登记（归还按外来数组处理，不入池）。</summary>
    private static void RegisterOwned(byte[] array)
    {
        lock (OwnedLock)
        {
            var start = OwnedSlot(array);
            var insertAt = -1;
            for (var i = 0; i < OwnedMaxProbes; i++)
            {
                var slot = (start + i) % OwnedSlotCount;
                var existing = OwnedSlots[slot];
                if (ReferenceEquals(existing, array)) return;
                if (existing is null)
                {
                    OwnedSlots[insertAt >= 0 ? insertAt : slot] = array;
                    return;
                }

                if (insertAt < 0 && ReferenceEquals(existing, OwnedTombstone)) insertAt = slot;
            }

            if (insertAt >= 0) OwnedSlots[insertAt] = array;
        }
    }

    /// <summary>注销在借数组并返回是否为本池租出；墓碑保持探测链完整。</summary>
    private static bool UnregisterOwned(byte[] array)
    {
        lock (OwnedLock)
        {
            var start = OwnedSlot(array);
            for (var i = 0; i < OwnedMaxProbes; i++)
            {
                var slot = (start + i) % OwnedSlotCount;
                var existing = OwnedSlots[slot];
                if (existing is null) return false;
                if (ReferenceEquals(existing, array))
                {
                    OwnedSlots[slot] = OwnedTombstone;
                    return true;
                }
            }

            return false;
        }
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
