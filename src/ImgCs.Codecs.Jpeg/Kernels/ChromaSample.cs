// 色度采样（RGBA → 8×8 的 Cb/Cr 块，2×2 降采样后逐采样转换再取平均）。
// 与 JpegEncoder.EncodeChromaBlock 的 2×2 路径同构：先对每个采样做整数 BT.601 转换（含舍入），
// 再累加四个采样、整除 4、减 128。这个顺序是产物逐字节一致的前提，不能改成先平均后转换。
// kernel: jpeg.sample.chroma
// falsified: BL-31
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class ChromaSample
{
    private const int Round = 8421376;

    /// <summary>8×8 色度块标量采样（2×2 降采样）。</summary>
    public static void SampleBlock(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block, bool isCr)
    {
        for (var y = 0; y < 8; y++)
        {
            var target = y * 8;
            for (var x = 0; x < 8; x++)
            {
                var accum = 0;
                for (var dy = 0; dy < 2; dy++)
                {
                    var row = (y * 2 + dy) * sourceStride + x * 2 * 4;
                    for (var dx = 0; dx < 2; dx++)
                    {
                        var offset = row + dx * 4;
                        accum += ConvertOne(rgba[offset], rgba[offset + 1], rgba[offset + 2], isCr);
                    }
                }

                block[target + x] = accum / 4 - 128;
            }
        }
    }

    /// <summary>8×8 色度块 Vector128 采样（2×2 降采样）：每行 8 个源像素配对求和后两行合并。</summary>
    public static void SampleBlockVector128(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block, bool isCr)
    {
        // PairSums 用 SSSE3 phaddd：非 X86（含 ARM64）回退标量等价实现。
        if (!Ssse3.IsSupported) { SampleBlock(rgba, sourceStride, block, isCr); return; }

        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var wr = Vector128.Create(isCr ? 32768 : -11056);
        var wg = Vector128.Create(isCr ? -27440 : -21712);
        var wb = Vector128.Create(isCr ? -5328 : 32768);
        var round = Vector128.Create(Round);
        var bias = Vector128.Create(-128);
        ref var blockRef = ref MemoryMarshal.GetReference(block);

        for (var y = 0; y < 8; y++)
        {
            ref var row0 = ref MemoryMarshal.GetReference(rgba.Slice(y * 2 * sourceStride));
            ref var row1 = ref MemoryMarshal.GetReference(rgba.Slice((y * 2 + 1) * sourceStride));
            for (var half = 0; half < 2; half++)
            {
                var offset = half * 32;
                var pair0 = PairSums(
                    Convert4(ref row0, offset, redIndex, greenIndex, blueIndex, wr, wg, wb, round),
                    Convert4(ref row0, offset + 16, redIndex, greenIndex, blueIndex, wr, wg, wb, round));
                var pair1 = PairSums(
                    Convert4(ref row1, offset, redIndex, greenIndex, blueIndex, wr, wg, wb, round),
                    Convert4(ref row1, offset + 16, redIndex, greenIndex, blueIndex, wr, wg, wb, round));
                var total = Vector128.Add(pair0, pair1);
                var scaled = DivideBy4(total);
                Vector128.StoreUnsafe(Vector128.Add(scaled, bias), ref blockRef, (nuint)(y * 8 + half * 4));
            }
        }
    }

    /// <summary>8×8 色度块标量采样（1×1，用于 4:4:4 的对照与回退）。</summary>
    public static void SampleBlock444(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block, bool isCr)
    {
        for (var y = 0; y < 8; y++)
        {
            var row = y * sourceStride;
            var target = y * 8;
            for (var x = 0; x < 8; x++)
            {
                var offset = row + (x * 4);
                block[target + x] = ConvertOne(rgba[offset], rgba[offset + 1], rgba[offset + 2], isCr) - 128;
            }
        }
    }

    /// <summary>8×8 色度块 Vector128 采样（1×1，无降采样，用于 4:4:4）。</summary>
    public static void SampleBlock444Vector128(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block, bool isCr)
    {
        // Convert8/Widen8 用 AVX2 指令（vpshufb 跨 lane + vpmovzxbd）：非 X86 回退标量。
        if (!Avx2.IsSupported) { SampleBlock444(rgba, sourceStride, block, isCr); return; }

        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var wr = Vector128.Create(isCr ? 32768 : -11056);
        var wg = Vector128.Create(isCr ? -27440 : -21712);
        var wb = Vector128.Create(isCr ? -5328 : 32768);
        var round = Vector128.Create(Round);
        var bias = Vector128.Create(-128);
        ref var blockRef = ref MemoryMarshal.GetReference(block);

        // 8 像素一批（W-N23，指令数 -42%）：32 B 一次装载，每通道
        // vpshufb（两 lane 各提取 4 字节）+ vpermq（合并两 lane 的 4 字节到连续 8 字节）
        // + vpmovzxbd（一次到 8 int32），乘加与舍入全程 256 位。
        // 块内 8 列正好一批（SampleBlock444 的块宽 8），无尾部残批；
        // 图边界不完整区域由调用方走标量路径，不触达本内核。
        var redIndex256 = System.Runtime.Intrinsics.Vector256.Create(redIndex, redIndex);
        var greenIndex256 = System.Runtime.Intrinsics.Vector256.Create(greenIndex, greenIndex);
        var blueIndex256 = System.Runtime.Intrinsics.Vector256.Create(blueIndex, blueIndex);
        var wr256 = System.Runtime.Intrinsics.Vector256.Create(wr, wr);
        var wg256 = System.Runtime.Intrinsics.Vector256.Create(wg, wg);
        var wb256 = System.Runtime.Intrinsics.Vector256.Create(wb, wb);
        var round256 = System.Runtime.Intrinsics.Vector256.Create(round, round);
        var bias256 = System.Runtime.Intrinsics.Vector256.Create(bias, bias);

        for (var y = 0; y < 8; y++)
        {
            ref var row = ref MemoryMarshal.GetReference(rgba.Slice(y * sourceStride));
            var value = Convert8(ref row, redIndex256, greenIndex256, blueIndex256, wr256, wg256, wb256, round256);
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(
                System.Runtime.Intrinsics.Vector256.Add(value, bias256), ref blockRef, (nuint)(y * 8));
        }
    }

    /// <summary>
    /// 8 像素一批的 RGB 到 YCbCr 转换（W-N23）：每通道 vpshufb + vpermq + vpmovzxbd
    /// 三级到 8 个 int32（旧 Convert4 两级宽化加 4 像素批，8 像素需两批），
    /// 乘加与舍入 256 位。与两次 Convert4 逐值一致（零扩展与整数乘加语义相同）。
    /// </summary>
    private static System.Runtime.Intrinsics.Vector256<int> Convert8(
        ref byte row, System.Runtime.Intrinsics.Vector256<byte> redIndex, System.Runtime.Intrinsics.Vector256<byte> greenIndex,
        System.Runtime.Intrinsics.Vector256<byte> blueIndex, System.Runtime.Intrinsics.Vector256<int> wr,
        System.Runtime.Intrinsics.Vector256<int> wg, System.Runtime.Intrinsics.Vector256<int> wb,
        System.Runtime.Intrinsics.Vector256<int> round)
    {
        var v = System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref row);
        var r = Widen8(v, redIndex);
        var g = Widen8(v, greenIndex);
        var b = Widen8(v, blueIndex);
        return Modulate8(r, g, b, wr, wg, wb, round);
    }

    /// <summary>乘加与舍入（256 位）：与 Convert8 内联体逐运算一致，dual 版两块共用宽化结果。</summary>
    private static System.Runtime.Intrinsics.Vector256<int> Modulate8(
        System.Runtime.Intrinsics.Vector256<int> r, System.Runtime.Intrinsics.Vector256<int> g, System.Runtime.Intrinsics.Vector256<int> b,
        System.Runtime.Intrinsics.Vector256<int> wr, System.Runtime.Intrinsics.Vector256<int> wg, System.Runtime.Intrinsics.Vector256<int> wb,
        System.Runtime.Intrinsics.Vector256<int> round)
    {
        var sum = System.Runtime.Intrinsics.Vector256.Add(
            System.Runtime.Intrinsics.Vector256.Add(
                System.Runtime.Intrinsics.Vector256.Multiply(r, wr),
                System.Runtime.Intrinsics.Vector256.Multiply(g, wg)),
            System.Runtime.Intrinsics.Vector256.Multiply(b, wb));
        return System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(sum, round), 16);
    }

    /// <summary>
    /// 4:4:4 的 Cb/Cr 双块一次装配（W-N25，2026-11-30）：同一 8×8 区域原被 Cb、Cr 各读一遍
    /// 并各做 8 次 32 B 装载、24 次 shuffle 与 24 次宽化；dual 版装载与 R/G/B 宽化两块共用，
    /// 只把乘加舍入按两套权重各做一次。与两次 <see cref="SampleBlock444Vector128"/> 逐值一致。
    /// </summary>
    /// <summary>
    /// 4:4:4 三路联合采样（JE-N1 沙盒 B，2026-11-30）：一次 32 B 装载与三通道宽化同时产 Y/Cb/Cr，
    /// 省掉 <see cref="LumaSample"/> 独立路径的 2 次 16 B 装载 + 3 次 shuffle + 3 次宽化。
    /// 与 <see cref="SampleBlock444DualVector128"/> + <see cref="LumaSample.SampleBlockAuto"/> 逐值一致。
    /// </summary>
    public static void SampleBlock444TripleVector256(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> yBlock, Span<int> cbBlock, Span<int> crBlock)
    {
        // 本方法直调 Avx2/Sse2（Widen8 内）。Native AOT 在编译期不保证这些指令可用，
        // 运行到该路径会抛 PlatformNotSupportedException（JIT 下 IsSupported 恒为 true，
        // 此前从未暴露）。不支持时退回标量，与本方法注释所述「逐值一致」的分解一致。
        if (!System.Runtime.Intrinsics.X86.Avx2.IsSupported || !System.Runtime.Intrinsics.X86.Sse2.IsSupported)
        {
            LumaSample.SampleBlock(rgba, sourceStride, yBlock);
            SampleBlock444(rgba, sourceStride, cbBlock, isCr: false);
            SampleBlock444(rgba, sourceStride, crBlock, isCr: true);
            return;
        }

        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var redIndex256 = System.Runtime.Intrinsics.Vector256.Create(redIndex, redIndex);
        var greenIndex256 = System.Runtime.Intrinsics.Vector256.Create(greenIndex, greenIndex);
        var blueIndex256 = System.Runtime.Intrinsics.Vector256.Create(blueIndex, blueIndex);
        var wrY = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(19595), Vector128.Create(19595));
        var wgY = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(38470), Vector128.Create(38470));
        var wbY = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(7471), Vector128.Create(7471));
        var wrCb = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-11056), Vector128.Create(-11056));
        var wgCb = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-21712), Vector128.Create(-21712));
        var wbCb = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(32768), Vector128.Create(32768));
        var wrCr = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(32768), Vector128.Create(32768));
        var wgCr = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-27440), Vector128.Create(-27440));
        var wbCr = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-5328), Vector128.Create(-5328));
        var round256 = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(Round), Vector128.Create(Round));
        var lumaRound256 = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(32768), Vector128.Create(32768));
        var bias256 = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-128), Vector128.Create(-128));
        ref var yRef = ref MemoryMarshal.GetReference(yBlock);
        ref var cbRef = ref MemoryMarshal.GetReference(cbBlock);
        ref var crRef = ref MemoryMarshal.GetReference(crBlock);

        for (var y = 0; y < 8; y++)
        {
            ref var row = ref MemoryMarshal.GetReference(rgba.Slice(y * sourceStride));
            var v = System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref row);
            var r = Widen8(v, redIndex256);
            var g = Widen8(v, greenIndex256);
            var b = Widen8(v, blueIndex256);
            // 亮度 round=32768 再减 128 偏置（T.81 亮度权重）；色度 round=8421376 已含偏置
            var luma = Modulate8(r, g, b, wrY, wgY, wbY, lumaRound256);
            var cb = Modulate8(r, g, b, wrCb, wgCb, wbCb, round256);
            var cr = Modulate8(r, g, b, wrCr, wgCr, wbCr, round256);
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(luma + bias256, ref yRef, (nuint)(y * 8));
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(cb + bias256, ref cbRef, (nuint)(y * 8));
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(cr + bias256, ref crRef, (nuint)(y * 8));
        }
    }

    public static void SampleBlock444DualVector128(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> cbBlock, Span<int> crBlock)
    {
        // Convert8/Widen8 用 AVX2 专有指令：非 X86 平台回退到两次单分量标量采样（逐值等价）。
        if (!Avx2.IsSupported)
        {
            SampleBlock444(rgba, sourceStride, cbBlock, isCr: false);
            SampleBlock444(rgba, sourceStride, crBlock, isCr: true);
            return;
        }

        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var redIndex256 = System.Runtime.Intrinsics.Vector256.Create(redIndex, redIndex);
        var greenIndex256 = System.Runtime.Intrinsics.Vector256.Create(greenIndex, greenIndex);
        var blueIndex256 = System.Runtime.Intrinsics.Vector256.Create(blueIndex, blueIndex);
        var wrCb = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-11056), Vector128.Create(-11056));
        var wgCb = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-21712), Vector128.Create(-21712));
        var wbCb = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(32768), Vector128.Create(32768));
        var wrCr = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(32768), Vector128.Create(32768));
        var wgCr = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-27440), Vector128.Create(-27440));
        var wbCr = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-5328), Vector128.Create(-5328));
        var round256 = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(Round), Vector128.Create(Round));
        var bias256 = System.Runtime.Intrinsics.Vector256.Create(Vector128.Create(-128), Vector128.Create(-128));
        ref var cbRef = ref MemoryMarshal.GetReference(cbBlock);
        ref var crRef = ref MemoryMarshal.GetReference(crBlock);

        for (var y = 0; y < 8; y++)
        {
            ref var row = ref MemoryMarshal.GetReference(rgba.Slice(y * sourceStride));
            // 装载与三通道宽化两块共用（W-N25 核心）：每行省 1 次 32 B 装载、3 次 shuffle、3 次宽化
            var v = System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref row);
            var r = Widen8(v, redIndex256);
            var g = Widen8(v, greenIndex256);
            var b = Widen8(v, blueIndex256);
            var cb = Modulate8(r, g, b, wrCb, wgCb, wbCb, round256);
            var cr = Modulate8(r, g, b, wrCr, wgCr, wbCr, round256);
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(
                System.Runtime.Intrinsics.Vector256.Add(cb, bias256), ref cbRef, (nuint)(y * 8));
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(
                System.Runtime.Intrinsics.Vector256.Add(cr, bias256), ref crRef, (nuint)(y * 8));
        }
    }

    /// <summary>vpshufb 每 lane 提取 4 字节 → UnpackLow 合并两 lane 低 4 字节为连续 8 字节
    /// → vpmovzxbd 一次到 8 int32（vpshufb 不跨 lane、vpermq 是整 qword 粒度，
    /// 都无法把两 lane 的 4 字节拼成连续 8 字节；punpckldq 取两操作各低 dword 正好）。</summary>
    private static System.Runtime.Intrinsics.Vector256<int> Widen8(
        System.Runtime.Intrinsics.Vector256<byte> v, System.Runtime.Intrinsics.Vector256<byte> index)
    {
        var shuffled = System.Runtime.Intrinsics.X86.Avx2.Shuffle(v, index);
        var merged = System.Runtime.Intrinsics.X86.Sse2.UnpackLow(shuffled.GetLower().AsInt32(), shuffled.GetUpper().AsInt32());
        return System.Runtime.Intrinsics.X86.Avx2.ConvertToVector256Int32(merged.AsByte());
    }

    /// <summary>
    /// 一次装配 16×16 MCU 区域同时产出 Cb 与 Cr 两个 8×8 块（2×2 降采样）。
    /// 与两次单分量调用逐值等价（同样的「先转换后平均」顺序），但 RGB 的宽化只做一次：
    /// 每 4 像素省 1 次向量装载、3 次 shuffle 与 3 次字节→int32 宽化。
    /// </summary>
    public static void SampleBlockDualVector128(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> cbBlock, Span<int> crBlock)
    {
        // PairSums 用 SSSE3 专有指令：非 X86 平台回退到两次单分量标量采样（注释所述逐值等价）。
        if (!Ssse3.IsSupported)
        {
            SampleBlock(rgba, sourceStride, cbBlock, isCr: false);
            SampleBlock(rgba, sourceStride, crBlock, isCr: true);
            return;
        }

        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var wrCb = Vector128.Create(-11056);
        var wgCb = Vector128.Create(-21712);
        var wbCb = Vector128.Create(32768);
        var wrCr = Vector128.Create(32768);
        var wgCr = Vector128.Create(-27440);
        var wbCr = Vector128.Create(-5328);
        var round = Vector128.Create(Round);
        var bias = Vector128.Create(-128);
        ref var cbRef = ref MemoryMarshal.GetReference(cbBlock);
        ref var crRef = ref MemoryMarshal.GetReference(crBlock);

        for (var y = 0; y < 8; y++)
        {
            ref var row0 = ref MemoryMarshal.GetReference(rgba.Slice(y * 2 * sourceStride));
            ref var row1 = ref MemoryMarshal.GetReference(rgba.Slice((y * 2 + 1) * sourceStride));
            for (var half = 0; half < 2; half++)
            {
                var offset = half * 32;
                Widen4(ref row0, offset, redIndex, greenIndex, blueIndex, out var r00, out var g00, out var b00);
                Widen4(ref row0, offset + 16, redIndex, greenIndex, blueIndex, out var r01, out var g01, out var b01);
                Widen4(ref row1, offset, redIndex, greenIndex, blueIndex, out var r10, out var g10, out var b10);
                Widen4(ref row1, offset + 16, redIndex, greenIndex, blueIndex, out var r11, out var g11, out var b11);

                var cb = Vector128.Add(
                    PairSums(
                        Modulate(r00, g00, b00, wrCb, wgCb, wbCb, round),
                        Modulate(r01, g01, b01, wrCb, wgCb, wbCb, round)),
                    PairSums(
                        Modulate(r10, g10, b10, wrCb, wgCb, wbCb, round),
                        Modulate(r11, g11, b11, wrCb, wgCb, wbCb, round)));
                var cr = Vector128.Add(
                    PairSums(
                        Modulate(r00, g00, b00, wrCr, wgCr, wbCr, round),
                        Modulate(r01, g01, b01, wrCr, wgCr, wbCr, round)),
                    PairSums(
                        Modulate(r10, g10, b10, wrCr, wgCr, wbCr, round),
                        Modulate(r11, g11, b11, wrCr, wgCr, wbCr, round)));

                var lane = (nuint)(y * 8 + half * 4);
                Vector128.StoreUnsafe(Vector128.Add(DivideBy4(cb), bias), ref cbRef, lane);
                Vector128.StoreUnsafe(Vector128.Add(DivideBy4(cr), bias), ref crRef, lane);
            }
        }
    }

    private static void Widen4(
        ref byte row, int byteOffset, Vector128<byte> redIndex, Vector128<byte> greenIndex, Vector128<byte> blueIndex,
        out Vector128<int> r, out Vector128<int> g, out Vector128<int> b)
    {
        var v = Vector128.LoadUnsafe(ref row, (nuint)byteOffset);
        r = WidenToInt32(Vector128.Shuffle(v, redIndex));
        g = WidenToInt32(Vector128.Shuffle(v, greenIndex));
        b = WidenToInt32(Vector128.Shuffle(v, blueIndex));
    }

    private static Vector128<int> Modulate(
        Vector128<int> r, Vector128<int> g, Vector128<int> b,
        Vector128<int> wr, Vector128<int> wg, Vector128<int> wb, Vector128<int> round) =>
        Vector128.ShiftRightArithmetic(
            Vector128.Add(Vector128.Add(Vector128.Add(Vector128.Multiply(r, wr), Vector128.Multiply(g, wg)), Vector128.Multiply(b, wb)), round),
            16);

    private static Vector128<int> Convert4(
        ref byte row, int byteOffset, Vector128<byte> redIndex, Vector128<byte> greenIndex, Vector128<byte> blueIndex,
        Vector128<int> wr, Vector128<int> wg, Vector128<int> wb, Vector128<int> round)
    {
        var v = Vector128.LoadUnsafe(ref row, (nuint)byteOffset);
        var r = WidenToInt32(Vector128.Shuffle(v, redIndex));
        var g = WidenToInt32(Vector128.Shuffle(v, greenIndex));
        var b = WidenToInt32(Vector128.Shuffle(v, blueIndex));
        var sum = Vector128.Add(Vector128.Add(Vector128.Multiply(r, wr), Vector128.Multiply(g, wg)), Vector128.Multiply(b, wb));
        return Vector128.ShiftRightArithmetic(Vector128.Add(sum, round), 16);
    }

    /// <summary>
    /// 两组各 4 个采样的相邻两两相加，输出 [a0+a1, a2+a3, b0+b1, b2+b3]。
    /// 即 phaddd 的语义，一条指令替代「两次 shuffle 配对 + 四次 GetElement 拼接」。
    /// </summary>
    private static Vector128<int> PairSums(Vector128<int> first, Vector128<int> second) =>
        Ssse3.HorizontalAdd(first, second);

    private static Vector128<int> DivideBy4(Vector128<int> value)    {
        var sign = Vector128.ShiftRightArithmetic(value, 31);
        return Vector128.ShiftRightArithmetic(Vector128.Add(value, Vector128.BitwiseAnd(sign, Vector128.Create(3))), 2);
    }

    /// <summary>字节零扩展为 int32。SSE4.1 用单条 vpmovzxbd（与 Y 采样的
    /// SampleBlockVector128Narrow 同形态；旧形态两级 WidenLower 多一条指令），
    /// 否则回退两级宽化。零扩展语义两者一致，产物逐值相同。</summary>
    private static Vector128<int> WidenToInt32(Vector128<byte> bytes) =>
        Sse41.IsSupported
            ? Sse41.ConvertToVector128Int32(bytes)
            : Vector128.WidenLower(Vector128.WidenLower(bytes)).AsInt32();

    private static int ConvertOne(byte r, byte g, byte b, bool isCr) =>
        isCr
            ? (32768 * r - 27440 * g - 5328 * b + Round) >> 16
            : (-11056 * r - 21712 * g + 32768 * b + Round) >> 16;
}
