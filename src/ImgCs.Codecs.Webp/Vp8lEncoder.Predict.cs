// VP8L 空间预测：逐 16×16 块在四个候选模式中选成本最低者，并产出残差图。
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lEncoder
{
    /// <summary>逐块选预测模式并产出残差图。成本按圆周绝对差（残差模 256），每块抽样 1/4 像素试候选模式。
    /// 模式存绿色通道（解码端取 (mode >> 8) &amp; 0xFF）与规范一致。</summary>
    private static uint[] BuildPredictorResidual(uint[] pixels, int width, int height, int bits, bool useMatch, int step, int[]? perBlockHint, out List<uint> modes, uint[]? residualBuffer = null, List<uint>? modesBuffer = null, int candidateSet = 0)
    {
        var blockSize = 1 << bits;
        var blocksWide = (width + blockSize - 1) >> bits;
        var blocksHigh = (height + blockSize - 1) >> bits;
        modes = modesBuffer ?? new List<uint>(blocksWide * blocksHigh);
        modes.Clear();
        // 缓冲长度按当前图像素数定：pixels 可能是跨调用复用的更长数组，其 Length 不是当前图尺寸。
        // 每个块的 apply 段都逐像素写满，不存在未覆盖槽位，因此复用缓冲不会读到上一遍的残差。
        var residual = residualBuffer ?? new uint[width * height];
        Span<int> candidates = stackalloc int[14]; // 候选集按 effort：默认四模式 / 仅 L / 全 14 模式
        var baseCandidateCount = 4;
        if (candidateSet == 2)
        {
            for (var i = 0; i < 14; i++) candidates[i] = i;
            baseCandidateCount = 14;
        }
        else
        {
            candidates[0] = 1;
            candidates[1] = 2;
            candidates[2] = 7;
            candidates[3] = 11;
            if (candidateSet == 1) baseCandidateCount = 1;
        }

        Span<uint> previous = stackalloc uint[blockSize]; // 块宽上限 16，循环外分配（CA2014）
        // 残差缓存：只有全像素遍（step=1，稠密遍）能缓存——抽样遍（step=2）只算偶数行，
        // 写残差会漏奇数行。L 恒为首位候选（candidates[0]=1），其 delta 在第一遍已经算过，
        // 直接写进残差缓冲；L 获胜时跳过第二遍整块重算。
        // 依据：--kernel webp-stat 实测获胜模式 L 占 82.0%（UiLow）/ 89.5%（PhotoLike），
        // 且第二遍残差（46.8 / 39.4 ms 插桩态）比模式选择段（22.2 ms）大 1.8-2.1 倍。
        var cacheResidual = CacheResidual && step == 1;
        var useCostSimd = CostSimd && SimdCaps.Ssse3;

        var selectWatch = Diagnostics.Timing ? System.Diagnostics.Stopwatch.StartNew() : null;
        for (var by = 0; by < blocksHigh; by++)
        {
            var y0 = by * blockSize;
            var y1 = Math.Min(height, y0 + blockSize);
            for (var bx = 0; bx < blocksWide; bx++)
            {
                var x0 = bx * blockSize;
                var x1 = Math.Min(width, x0 + blockSize);
                var bestMode = 1;
                var bestCost = long.MaxValue;
                var bestUnmatchable = int.MaxValue;
                var candidateCount = baseCandidateCount;
                if (perBlockHint is not null)
                {
                    // 逐块提示（双形态第二遍）：候选收窄为 [L, 稀疏遍该块赢家]——L 恒在首位作
                    // 剪枝锚，对手只有稀疏赢家一个，成本约为全候选的一半以下；稀疏赢家恰为 L
                    // 时退化为单模式，与抽样版成本相当
                    var winner = perBlockHint[by * blocksWide + bx];
                    candidates[0] = 1;
                    candidateCount = 1;
                    if (winner != 1) candidates[candidateCount++] = winner;
                }

                // 全像素试候选（不做跳行抽样）：匹配判据必须看到每一行——T 类预测的失败行
                // 紧贴随机行的下一行，与随机行奇偶相差 1，按固定步长跳行会系统性漏看
                // （UiLow 抽样步长 2 全部落在偶数行，T 失败行全在奇数行，非零计数失明）。
                // 字典序比较：不可匹配非零数优先。体积由指令流构成决定，残差只有走不进
                // 三条匹配路径（距离 1 行程 = 与左残差相同、宽度匹配 = 与上行同列残差相同、
                // 哈希链 = 行前缀重复，前两条可精确判）且非零时才成为字面量：
                // UiLow 撕裂残差与左与上都不同（计入，L 胜）；PhotoLike 的 Avg 行内常数残差
                // 与左相同（不计，7 胜）；L 的周期噪声注入点与左与上都不同（计入）。
                for (var ci = 0; ci < candidateCount; ci++)
                {
                    var mode = candidates[ci];
                    var unmatchable = 0;
                    var cost = 0L;
                    var pruned = false;
                    // L 遍（首位候选）顺带把 delta 写进残差缓冲：L 的预测就是左邻像素，
                    // 与第二遍 PredictAt(mode=1) 的边界规则一致（原点 0xFF000000、顶行左邻、
                    // 左列上邻），逐字节等价由 A/B 对拍与体积测试锁定。
                    var writeResidual = cacheResidual && mode == 1;
                    previous.Fill(0xFFFF_FFFFu); // 块首行哨兵：无上一行参照
                    // 专用邻居路径：四个候选只需 1~3 个邻居，通用 PredictAt 每像素固定取 4 个
                    // 并做三次边界判断。边界覆盖规则与其一致（原点哨兵、顶行强制 L、左列强制 T）。
                    for (var y = y0; y < y1 && !pruned; y += step)
                    {
                        var rowBase = y * width;
                        var topRowBase = rowBase - width;
                        var leftPixel = x0 > 0 ? pixels[rowBase + x0 - 1] : 0xFF000000u;
                        var leftDelta = 0xFFFF_FFFFu;
                        var col = 0;
                        for (var x = x0; x < x1; x += step, col += step)
                        {
                            var pixel = pixels[rowBase + x];
                            uint predicted;
                            if (y == 0)
                            {
                                predicted = x == 0 ? 0xFF000000u : leftPixel;
                            }
                            else if (x == 0)
                            {
                                predicted = pixels[topRowBase];
                            }
                            else if (mode == 1)
                            {
                                predicted = leftPixel;
                            }
                            else if (mode == 2)
                            {
                                predicted = pixels[topRowBase + x];
                            }
                            else if (mode == 7)
                            {
                                predicted = Vp8lPredict.Average2(leftPixel, pixels[topRowBase + x]);
                            }
                            else if (mode == 11)
                            {
                                predicted = Vp8lPredict.Select(leftPixel, pixels[topRowBase + x], pixels[topRowBase + x - 1]);
                            }
                            else
                            {
                                predicted = Vp8lPredict.PredictAt(pixels, width, height, x, y, mode);
                            }

                            var delta = Vp8lPredict.Subtract(pixel, predicted);
                            if (writeResidual) residual[y * width + x] = delta;
                            if (delta != 0 && delta != leftDelta && delta != previous[col]) unmatchable++;
                            leftDelta = delta;
                            previous[col] = delta;
                            if (useCostSimd)
                            {
                                // 4 通道 abs 和走 PABSB + PSADBW：低 4 lane 是 delta 的 4 个通道
                                // （CreateScalar 只置 lane 0，其余为 0），SAD 对零求绝对差即绝对值和。
                                var abs = Ssse3.Abs(Vector128.CreateScalar(delta).AsSByte());
                                cost += Sse2.SumAbsoluteDifferences(abs, Vector128<byte>.Zero).GetElement(0);
                            }
                            else
                            {
                                cost += WrappedDelta((int)(delta >> 24)) + WrappedDelta((int)((delta >> 16) & 0xFF)) +
                                        WrappedDelta((int)((delta >> 8) & 0xFF)) + WrappedDelta((int)(delta & 0xFF));
                            }

                            leftPixel = pixel;
                        }

                        // 剪枝：unmatchable 已超当前最优则该模式必败（幅度次级判据只在同 unmatchable 时生效）
                        if (useMatch && unmatchable > bestUnmatchable) pruned = true;
                    }

                    if (pruned) continue;

                    var better = useMatch
                        ? unmatchable < bestUnmatchable || (unmatchable == bestUnmatchable && cost < bestCost)
                        : cost < bestCost;
                    if (better)
                    {
                        bestUnmatchable = unmatchable;
                        bestCost = cost;
                        bestMode = mode;
                    }
                }

                modes.Add(0xFF000000u | ((uint)bestMode << 8));
                if (cacheResidual && bestMode == 1)
                {
                    // L 获胜：残差已由第一遍写好（L 遍内联路径与 PredictAt(mode=1) 逐字节等价）
                    if (ProfileResidual) BestModeHist[bestMode]++;
                    continue;
                }

                System.Diagnostics.Stopwatch? residualWatch = ProfileResidual ? System.Diagnostics.Stopwatch.StartNew() : null;
                for (var y = y0; y < y1; y++)
                {
                    for (var x = x0; x < x1; x++)
                    {
                        var predicted = Vp8lPredict.PredictAt(pixels, width, height, x, y, bestMode);
                        residual[y * width + x] = Vp8lPredict.Subtract(pixels[y * width + x], predicted);
                    }
                }

                if (residualWatch is not null) LastResidualMs += residualWatch.Elapsed.TotalMilliseconds;
            }
        }

        if (Diagnostics.Timing) LastSelectMs = selectWatch!.Elapsed.TotalMilliseconds;

        return residual;
    }

    private static int WrappedDelta(int value)
    {
        var v = value & 0xFF;
        return v < 128 ? v : 256 - v;
    }

    /// <summary>追加回溯指令。previousRow 为真时走距离 width（距离码 1），否则走距离 1（距离码 121）。</summary>
    private static void AppendMatch(List<int> instructions, int length, bool previousRow)
    {
        var (lengthCode, lengthExtraBits, lengthExtraValue) = PrefixValue(length, 24);
        instructions.Add(previousRow ? 2 : 1);
        instructions.Add(lengthCode);
        instructions.Add(lengthExtraBits);
        instructions.Add(lengthExtraValue);
    }

    /// <summary>追加任意距离的回溯指令（类型 4，占 8 项）：近距优先用坐标短码，其余线性码 d+120。</summary>
    private static void AppendMatchDistance(List<int> instructions, int length, int distance, Dictionary<int, int> specialDistances)
    {
        var (lengthCode, lengthExtraBits, lengthExtraValue) = PrefixValue(length, 24);
        var distanceValue = specialDistances.TryGetValue(distance, out var shortCode) ? shortCode : distance + 120;
        var (distanceCode, distanceBits, distanceValue2) = PrefixValue(distanceValue, 40);
        instructions.Add(4);
        instructions.Add(lengthCode);
        instructions.Add(lengthExtraBits);
        instructions.Add(lengthExtraValue);
        instructions.Add(distanceCode);
        instructions.Add(distanceBits);
        instructions.Add(distanceValue2);
        instructions.Add(0);
    }

    /// <summary>逐通道模减（解码侧 AddPixels 的逆）：d = a - b（每字节模 256）。</summary>
    private static uint SubtractPixels(uint a, uint b)
    {
        var da = (int)((a >> 24) & 0xFF) - (int)((b >> 24) & 0xFF);
        var dr = (int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF);
        var dg = (int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF);
        var db = (int)(a & 0xFF) - (int)(b & 0xFF);
        return (uint)(((da & 0xFF) << 24) | ((dr & 0xFF) << 16) | ((dg & 0xFF) << 8) | (db & 0xFF));
    }
}
