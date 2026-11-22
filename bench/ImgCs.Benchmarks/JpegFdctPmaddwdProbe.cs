// FDCT 16 位 pmaddwd 形态沙盒（2026-11-22）。
//
// 现状：第一趟每行 8 次广播 + 8 次 pmulld + 7 次 vpaddd（23 条指令），两趟共 368。
// 候选：矩阵缩到 Q13（46341 >> 2 = 11585，落在 int16 内），把相邻两列系数交错成
// 一个 16 位对向量，一次 pmaddwd 给出 8 个 u 的「两项之和」；每行 4 次广播
// (x0|x1<<16) + 4 次 pmaddwd + 3 次 vpaddd（11 条指令），两趟 176。
//
// 数值：Q13×Q13 的中间值量级与原 Q15.5 版同为 ×2^4.5，舍入点由 14/20 改 12/18。
// 判据：①沙盒 ≥1.3×；②量化后系数差异 ≤1 且不同项占比可接受（JPEG 编码判据是
// PSNR 差 ≤0.5 dB 与体积 ≤1.05×，不要求产物逐字节一致）。
//
// 实测结论（2026-11-22）：**证伪**。白噪 1.00×、平滑 1.00×、混合 1.02×，
// FDCT 的瓶颈不在乘法指令数——省下的 4 条 pmulld 被同样的 8 次广播与
// scratch 的 store/load 往返抵消（这正是「预装载」能生效而「换乘法指令」
// 不能生效的原因）。另本实现移位量与舍入点尚未校准（实测系数差 32×），
// 只作性能对照；复活前必须先修数值并以量化系数零差异为准。
// 登记 BL-37。--kernel jpeg-fdct-pmaddwd
using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class JpegFdctPmaddwdProbe
{
    private static readonly Vector256<short>[] PairCoef = BuildPairCoef();

    public static int Run()
    {
        const int blockCount = 4096;
        var quant = new byte[64];
        for (var i = 0; i < 64; i++) quant[i] = 16; // 与 q85 亮度表同量级

        foreach (var (label, blocks) in BuildBlocks(blockCount))
        {
            var a = blocks.Select(b => b.ToArray()).ToArray();
            var b2 = blocks.Select(b => b.ToArray()).ToArray();
            var scratchA = new int[64];
            var scratchB = new int[64];

            // 正确性：量化系数差异分布
            var hist = new int[8];
            var maxDiff = 0;
            var different = 0;
            for (var i = 0; i < blockCount; i++)
            {
                ForwardDct.Transform(a[i], scratchA, quant);
                TransformPmaddwd(b2[i], scratchB, quant);
                for (var k = 0; k < 64; k++)
                {
                    var diff = Math.Abs(a[i][k] - b2[i][k]);
                    if (diff > maxDiff) maxDiff = diff;
                    if (diff != 0) different++;
                    if (diff < hist.Length) hist[diff]++;
                }
            }

            // 计时：各自独立缓冲，同进程交替
            var ta = Measure(a, scratchA, quant, false);
            var tb = Measure(b2, scratchB, quant, true);

            Console.WriteLine(
                $"{label,-12} | 当前 {ta,7:F3} ms | pmaddwd {tb,7:F3} ms | {ta / tb,5:F2}x | " +
                $"系数最大差 {maxDiff} 不同 {different}/{blockCount * 64}（{(double)different / (blockCount * 64) * 100:F2}%）" +
                $" | 差分布 0:{hist[0]} 1:{hist[1]} 2:{hist[2]} 3:{hist[3]} >3:{hist[4] + hist[5] + hist[6] + hist[7]}");
        }

        return 0;
    }

    private static double Measure(int[][] blocks, int[] scratch, byte[] quant, bool pmaddwd)
    {
        var best = double.MaxValue;
        for (var round = 0; round < 15; round++)
        {
            var watch = Stopwatch.StartNew();
            for (var i = 0; i < blocks.Length; i++)
            {
                if (pmaddwd) TransformPmaddwd(blocks[i], scratch, quant);
                else ForwardDct.Transform(blocks[i], scratch, quant);
            }

            watch.Stop();
            if (round >= 2 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
        }

        return best;
    }

    private static List<(string Label, int[][] Blocks)> BuildBlocks(int count)
    {
        var random = new Random(1234);
        var noise = new int[count][];
        var smooth = new int[count][];
        var mixed = new int[count][];
        for (var i = 0; i < count; i++)
        {
            noise[i] = new int[64];
            smooth[i] = new int[64];
            mixed[i] = new int[64];
            var baseLevel = random.Next(0, 256);
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    noise[i][y * 8 + x] = random.Next(0, 256) - 128;
                    smooth[i][y * 8 + x] = Math.Clamp(baseLevel + x * 3 + y * 2 - 128, -128, 127);
                    mixed[i][y * 8 + x] = Math.Clamp(baseLevel + x * 3 + y * 2 + random.Next(-20, 21) - 128, -128, 127);
                }
            }
        }

        return [("随机(白噪)", noise), ("平滑(渐变)", smooth), ("混合(照片)", mixed)];
    }

    /// <summary>Q13 系数的 16 位对向量：lanes = M[2k][0], M[2k+1][0], M[2k][1], M[2k+1][1], …</summary>
    private static Vector256<short>[] BuildPairCoef()
    {
        var result = new Vector256<short>[4];
        Span<short> lanes = stackalloc short[16];
        for (var k = 0; k < 4; k++)
        {
            for (var u = 0; u < 8; u++)
            {
                lanes[u * 2] = (short)(ForwardDct.Matrix[(2 * k) * 8 + u] >> 2);
                lanes[u * 2 + 1] = (short)(ForwardDct.Matrix[(2 * k + 1) * 8 + u] >> 2);
            }

            result[k] = Vector256.Create<short>(lanes);
        }

        return result;
    }

    private static void TransformPmaddwd(int[] block, int[] scratch, byte[] quant)
    {
        Span<int> lanes = stackalloc int[8];

        // 第一趟：行变换，Q13 后右移 12（原 Q15.5 版为 14）
        for (var y = 0; y < 8; y++)
        {
            var rowBase = y * 8;
            var acc = Avx2.MultiplyAddAdjacent(Vector256.Create(block[rowBase] | (block[rowBase + 1] << 16)).AsInt16(), PairCoef[0]);
            acc = Vector256.Add(acc, Avx2.MultiplyAddAdjacent(Vector256.Create(block[rowBase + 2] | (block[rowBase + 3] << 16)).AsInt16(), PairCoef[1]));
            acc = Vector256.Add(acc, Avx2.MultiplyAddAdjacent(Vector256.Create(block[rowBase + 4] | (block[rowBase + 5] << 16)).AsInt16(), PairCoef[2]));
            acc = Vector256.Add(acc, Avx2.MultiplyAddAdjacent(Vector256.Create(block[rowBase + 6] | (block[rowBase + 7] << 16)).AsInt16(), PairCoef[3]));

            Vector256.StoreUnsafe(acc, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lanes));
            for (var u = 0; u < 8; u++) scratch[rowBase + u] = (lanes[u] + (1 << 11)) >> 12;
        }

        // 第二趟：列收敛，右移 18（原 20）
        for (var v = 0; v < 8; v++)
        {
            var acc = Avx2.MultiplyAddAdjacent(Vector256.Create(scratch[v] | (scratch[8 + v] << 16)).AsInt16(), PairCoef[0]);
            acc = Vector256.Add(acc, Avx2.MultiplyAddAdjacent(Vector256.Create(scratch[16 + v] | (scratch[24 + v] << 16)).AsInt16(), PairCoef[1]));
            acc = Vector256.Add(acc, Avx2.MultiplyAddAdjacent(Vector256.Create(scratch[32 + v] | (scratch[40 + v] << 16)).AsInt16(), PairCoef[2]));
            acc = Vector256.Add(acc, Avx2.MultiplyAddAdjacent(Vector256.Create(scratch[48 + v] | (scratch[56 + v] << 16)).AsInt16(), PairCoef[3]));

            Vector256.StoreUnsafe(acc, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lanes));
            var outputRow = v * 8;
            for (var u = 0; u < 8; u++)
            {
                var coefficient = (lanes[u] + (1 << 17)) >> 18;
                var quantValue = quant[ForwardDct.NaturalToZigZag[outputRow + u]];
                // 与生产的 Quantize 同款：远离零四舍五入
                block[outputRow + u] = coefficient >= 0
                    ? (coefficient + (quantValue / 2)) / quantValue
                    : -((-coefficient + (quantValue / 2)) / quantValue);
            }
        }
    }
}