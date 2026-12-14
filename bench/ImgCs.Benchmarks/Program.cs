using ImgCs.TestKit;
// 基准入口：--matrix 是唯一矩阵主流程（全格式常用度推进 + 多尺寸 + 快速/判定两档，见 docs/perf-test-system.md）。
// 辅助入口：--selfcheck 自检、--kernel 内核沙盒、--fuzz 模糊、--profile 采样循环、--bdn 交叉核对（工具链暂阻）。
// 2026-11-21 精简：退役 --suite（三侧采集已被 MATRIX_IMPLS=3 矩阵覆盖）与 --case（注册表从未填充）。
using BenchmarkDotNet.Running;

namespace ImgCs.Benchmarks;

public static class Program
{
    private const int ExitUsage = 2;
    private const int ExitSelfCheckFailed = 1;

    /// <summary>内核沙盒的观察点：把累加结果写到这里，防止 JIT 把纯读循环整体消除。</summary>
    private static int _sink;

    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Usage();
            return ExitUsage;
        }

        if (string.Equals(args[0], "--selfcheck", StringComparison.Ordinal))
        {
            if (args.Length < 2)
            {
                Usage();
                return ExitUsage;
            }

            return RunSelfChecks(args[1]);
        }

        if (string.Equals(args[0], "--bdn", StringComparison.Ordinal))
        {
            // 补充入口：BenchmarkDotNet 程序集扫描，作为自制 harness 的交叉核对手段（ADR-004）。
            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args[1..]);
            return 0;
        }

        if (string.Equals(args[0], "--mem", StringComparison.Ordinal))
        {
            // 内存维度采集：九格式编解码器自身分配字节（口径见 MemoryProbe 文件头）。
            return MemoryProbe.Run(args[1..]);
        }

        if (string.Equals(args[0], "--mem-trace", StringComparison.Ordinal))
        {
            return MemoryProbe.RunAllocTrace(args[1..]);
        }

        if (string.Equals(args[0], "--mem-trace-gif", StringComparison.Ordinal))
        {
            return MemoryProbe.RunGifAllocTrace(args[1..]);
        }

        if (string.Equals(args[0], "--mem-peak", StringComparison.Ordinal))
        {
            return MemoryProbe.RunPeak(args[1..]);
        }

        if (string.Equals(args[0], "--mem-ab", StringComparison.Ordinal))
        {
            return MemoryProbe.RunScratchAb(args[1..]);
        }

        if (string.Equals(args[0], "--kernel", StringComparison.Ordinal))
        {
            // 段归因探针需要计时：统一在入口开启（生产路径默认 false，见 architecture §14 诊断代码规范）。
            ImgCs.Core.Diagnostics.Timing = true;
            var realIdx = Array.IndexOf(args, "--real");
            var realDir = realIdx >= 0 && realIdx + 1 < args.Length ? args[realIdx + 1] : null;
            var posPath = args.Length > 2 && args[2] != "--real" && (realIdx < 0 || 2 != realIdx + 1) ? args[2] : null;
            return RunKernel(args.Length > 1 ? args[1] : "png-dec", posPath, realDir);
        }

        if (string.Equals(args[0], "--fuzz", StringComparison.Ordinal))
        {
            return RunFuzz(args);
        }

        if (string.Equals(args[0], "--profile", StringComparison.Ordinal))
        {
            return ProfileRunner.Run(args);
        }

        if (string.Equals(args[0], "--matrix", StringComparison.Ordinal))
        {
            // 位置参数：前两个数字为宽高，其余非标志字符串为键名子串过滤；标志：--from-streams / --quick / --all-sizes / --corpus synthetic|external / --format <格式名>
            var width = -1;
            var height = -1;
            string? filter = null;
            string? format = null;
            var fromStreams = false;
            var quick = false;
            var allSizes = false;
            var corpus = "synthetic";
            for (var i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg == "--from-streams")
                {
                    fromStreams = true;
                    continue;
                }

                if (arg == "--quick")
                {
                    quick = true;
                    continue;
                }

                if (arg == "--all-sizes")
                {
                    allSizes = true;
                    continue;
                }

                if (arg == "--corpus" || arg == "--format")
                {
                    if (i + 1 >= args.Length)
                    {
                        Usage();
                        return ExitUsage;
                    }

                    if (arg == "--corpus") corpus = args[++i];
                    else format = args[++i];
                    continue;
                }

                if (arg.StartsWith("--", StringComparison.Ordinal))
                {
                    Usage();
                    return ExitUsage;
                }

                if (int.TryParse(arg, out var number))
                {
                    if (width < 0) width = number;
                    else if (height < 0) height = number;
                    else
                    {
                        Usage();
                        return ExitUsage;
                    }

                    continue;
                }

                if (filter is null)
                {
                    filter = arg;
                    continue;
                }

                Usage();
                return ExitUsage;
            }

            // 外部观察批固定 quick 口径（2026-11-21）：观察不进判定（perf-test-system 5.5），判定档精度属超配；
            // 严格观察批（对齐基线侧同图数据）属口径切换，另行裁决时再恢复参数。
            if (corpus == "external") return MatrixRunner.RunExternal(format, quick: true);
            if (corpus != "synthetic")
            {
                Console.Error.WriteLine($"--corpus 只支持 synthetic|external，收到 {corpus}");
                return ExitUsage;
            }

            // --all-sizes：一次跑完三个基准尺寸（主尺寸全键 + 小尺寸覆盖固定开销敏感区），每尺寸独立结果文件
            if (allSizes)
            {
                var exit = 0;
                foreach (var (sizeWidth, sizeHeight) in new[] { (1920, 1080), (256, 256), (64, 64) })
                {
                    Console.WriteLine($"=== 尺寸 {sizeWidth}x{sizeHeight} ===");
                    if (MatrixRunner.Run(sizeWidth, sizeHeight, filter, format, fromStreams, quick) != 0) exit = 1;
                }

                return exit;
            }

            return MatrixRunner.Run(width < 0 ? 1920 : width, height < 0 ? 1080 : height, filter, format, fromStreams, quick);
        }

        Usage();
        return ExitUsage;
    }

    private static int RunSelfChecks(string name)
    {
        if (string.Equals(name, "all", StringComparison.Ordinal))
        {
            var failed = 0;
            foreach (var check in SelfChecks.Names)
            {
                if (!SelfChecks.TryRun(check, out var report, out var passed))
                {
                    Console.Error.WriteLine(report);
                    return ExitUsage;
                }

                Console.WriteLine(report);
                if (!passed) failed++;
            }

            Console.WriteLine(failed == 0 ? "自检五项全部通过" : $"自检失败 {failed} 项");
            return failed == 0 ? 0 : ExitSelfCheckFailed;
        }

        if (!SelfChecks.TryRun(name, out var single, out var ok))
        {
            Console.Error.WriteLine(single);
            return ExitUsage;
        }

        Console.WriteLine(single);
        return ok ? 0 : ExitSelfCheckFailed;
    }

    private static int RunKernel(string kernel, string? streamPath = null, string? extraPath = null)
    {
        static double EntropyFromHistogram(ReadOnlySpan<int> hist, int total)
        {
            var entropy = 0.0;
            foreach (var count in hist)
            {
                if (count == 0) continue;
                var p = (double)count / total;
                entropy -= p * Math.Log2(p);
            }

            return entropy;
        }

        static double ByteEntropy(ReadOnlySpan<byte> data, int length)
        {
            Span<int> hist = stackalloc int[256];
            for (var i = 0; i < length; i++) hist[data[i]]++;
            return EntropyFromHistogram(hist, length);
        }

        static double BlockEntropy(byte[] rgba, int width, int x0, int x1, int y0, int y1)
        {
            Span<int> hist = stackalloc int[256];
            var total = 0;
            for (var y = y0; y < y1; y++)
            {
                var rowBase = y * width * 4;
                for (var x = x0; x < x1; x++)
                {
                    var offset = rowBase + (x * 4);
                    hist[rgba[offset]]++;
                    hist[rgba[offset + 1]]++;
                    hist[rgba[offset + 2]]++;
                    hist[rgba[offset + 3]]++;
                    total += 4;
                }
            }

            return EntropyFromHistogram(hist, total);
        }

        if (string.Equals(kernel, "jpeg-color-load", StringComparison.Ordinal))
        {
            return JpegColorLoadProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-fdct-aan", StringComparison.Ordinal))
        {
            return JpegAanFdctProbe.Run(streamPath);
        }
        if (string.Equals(kernel, "idct-vec", StringComparison.Ordinal))
        {
            return IdctVecProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "idct-sroa-ab", StringComparison.Ordinal))
        {
            // IDCT Span 栈数组对具名局部 SROA（/goal 2026-11-30）
            return IdctSroaAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "idct-avx512-ab", StringComparison.Ordinal))
        {
            // IDCT 双块 Vector512 对单块 Vector256（/goal 2026-11-30 J-N5）
            return IdctAvx512AbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "upsample-wide-ab", StringComparison.Ordinal))
        {
            // 色度上采样 byte/ushort 域往返（/goal 2026-11-30 T-N3a）
            return UpsampleWideAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "progressive-refine-ab", StringComparison.Ordinal))
        {
            // progressive 精修段寄存器驻留 A/B（/goal 2026-11-30 J-N6）
            return ProgressiveRefineAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "mem-compare", StringComparison.Ordinal))
        {
            // 内存双侧对比（/goal 2026-11-30：imgcs vs 参照 dec/enc 分配）
            return MemCompareProbe.Run([]);
        }

        if (string.Equals(kernel, "pixelops", StringComparison.Ordinal))
        {
            // 16 位升位向量化段级 A/B（T-O05，2026-12-04）
            return PixelOpsProbe.Run(1920, 1080);
        }

        if (string.Equals(kernel, "jpeg-quant-cache", StringComparison.Ordinal))
        {
            // JPEG 量化表缓存段级（T-O06，2026-12-04）
            return JpegQuantCacheProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-scaled", StringComparison.Ordinal))
        {
            // JPEG 缩放解码段级（T-O07，2026-12-04）
            return JpegScaledProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "tiff-tiled-enc", StringComparison.Ordinal))
        {
            // TIFF 平铺编码段级（T-R03，2026-12-04）
            return TiffTiledProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "webp-lossless-dec", StringComparison.Ordinal))
        {
            // WebP 无损解码段级（T-R04，2026-12-04）
            return WebpLosslessProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "lz77-prefetch-ab", StringComparison.Ordinal))
        {
            // VP8L LZ77 大距离拷贝 prefetch A/B（/goal 2026-11-30 V-N18）
            return Lz77PrefetchAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "png-paeth", StringComparison.Ordinal))
        {
            var branch = CaseRunner.MeasureKernel(new PngPaethBranchKernel(), warmup: 3, iterations: 21);
            var table = CaseRunner.MeasureKernel(new PngPaethTableKernel(), warmup: 3, iterations: 21);
            var ratio = branch / table;
            Console.WriteLine($"png.paeth branch={branch:F4} ms table={table:F4} ms speedup={ratio:F2}x");
            Console.WriteLine(ratio >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return ratio >= 1.3 ? 0 : 1;
        }

        if (string.Equals(kernel, "imaging-resize", StringComparison.Ordinal))
        {
            // 处理层缩放观察：1920×1080 → 960×540，默认 Lanczos3；不进判定。
            var kind = string.Equals(extraPath, "bilinear", StringComparison.OrdinalIgnoreCase)
                ? ImgCs.Imaging.ResamplerKind.Bilinear
                : ImgCs.Imaging.ResamplerKind.Lanczos3;
            var probe = new ImagingResizeKernel(1920, 1080, 960, 540, kind);
            var milliseconds = CaseRunner.MeasureKernel(probe, warmup: 3, iterations: 11);
            var megapixels = 960.0 * 540.0 / 1_000_000.0;
            Console.WriteLine($"imaging.resize {kind} 1920x1080->960x540 {milliseconds:F3} ms {megapixels / (milliseconds / 1000.0):F2} MP/s");
            return 0;
        }

        if (string.Equals(kernel, "imaging-filters", StringComparison.Ordinal))
        {
            // 17 项滤镜观察（ADR-017）：1920×1080 单次耗时，不进判定。
            // 参数 `--kernel imaging-filters <名称>` 只测一项；省略则跑全部。
            var kinds = Enum.GetValues<ImagingFilterKernel.FilterKind>();
            if (!string.IsNullOrEmpty(extraPath))
            {
                var match = kinds.Where(k => string.Equals(k.ToString(), extraPath, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (match.Length == 0)
                {
                    Console.Error.WriteLine($"未知滤镜名：{extraPath}。可选：{string.Join(", ", kinds)}");
                    return 2;
                }

                kinds = match;
            }

            foreach (var filterKind in kinds)
            {
                var probe = new ImagingFilterKernel(1920, 1080, filterKind);
                var milliseconds = CaseRunner.MeasureKernel(probe, warmup: 2, iterations: 7);
                Console.WriteLine($"{probe.KernelName} 1920x1080 {milliseconds:F3} ms");
            }

            return 0;
        }

        if (string.Equals(kernel, "mem-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // 同进程交替 A/B：A 复用池（修复后行为）、B 每轮清空池（模拟旧的「每轮新分配」）。
            // 用于判定池修复在各格式解码上的耗时影响是否真实（跨批数据会混入机器状态）。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * 1080 * 4];
            var samplesReuse = new List<double>();
            var samplesClear = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                foreach (var emptied in new[] { false, true })
                {
                    if (emptied) ImgCs.Primitives.Memory.BufferPool.ClearPool();
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
                    watch.Stop();
                    if (round < 3) continue;
                    (emptied ? samplesClear : samplesReuse).Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            static double Median(List<double> values)
            {
                values.Sort();
                return values[values.Count / 2];
            }

            ImgCs.Primitives.Memory.BufferPool.ClearPool();
            var reuse = Median(samplesReuse);
            var clear = Median(samplesClear);
            Console.WriteLine($"{Path.GetFileName(streamPath),-52} 复用池={reuse:F2} ms 清空池={clear:F2} ms 复用/清空={reuse / clear:F3}");
            return 0;
        }

        if (string.Equals(kernel, "jpeg-entropy-split", StringComparison.Ordinal) && streamPath is not null)
        {
            // 基线熵段子拆分（清零 / DC / 查表链 / 幅度位 / 其余），生产开关门控
            return JpegEntropySplitProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "chroma-convert-ab", StringComparison.Ordinal))
        {
            return ChromaConvertAbProbe.Run();
        }

        if (string.Equals(kernel, "fdct-loeffler-sandbox", StringComparison.Ordinal))
        {
            // FDCT 蝶形网络 vs 矩阵法性能沙盒（BL-69/176 重试，用户授权）
            return FdctLoefflerSandboxProbe.Run();
        }

        if (string.Equals(kernel, "jpeg-prog-split", StringComparison.Ordinal) && streamPath is not null)
        {
            // JPEG progressive 段拆分（首扫 / 精修 / 重建 + 继承 eobRun 尾部统计），生产开关门控
            return JpegProgSplitProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "vp8-bool-split", StringComparison.Ordinal) && streamPath is not null)
        {
            // 有损布尔熵子拆分（码字 / 幅度位 / 符号位 / 其余），生产开关门控
            return Vp8BoolSplitProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "vp8-readtree-ab", StringComparison.Ordinal))
        {
            // 整树寄存器驻留 A/B（JitDisasm 实证每 bit 6 次字段往返的编译期消除）
            return Vp8ReadTreeAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-444-triple-ab", StringComparison.Ordinal))
        {
            // 444 采样段三路联合 A/B（JE-N1：一次装载宽化同时产 Y/Cb/Cr）
            return Jpeg444TripleAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-dequant-fuse-ab", StringComparison.Ordinal))
        {
            // progressive 重建段反量化融合 A/B（JP-N1）
            return JpegDequantFuseAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-enc-mask-ab", StringComparison.Ordinal))
        {
            // JPEG enc 符号生成 SIMD 掩码 A/B（JE-N2 实测级）
            return JpegEncMaskAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "webp-ll-entropy-split", StringComparison.Ordinal) && streamPath is not null)
        {
            // 无损熵段子拆分（符号读取 / LZ77 拷贝 / 其余），生产开关门控
            return WebpLLEntropySplitProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "webp-ll-meta-split", StringComparison.Ordinal) && streamPath is not null)
        {
            // 无损熵段循环外子拆分（缓存 / 熵图像 / 码表组构建），生产开关门控
            return WebpLLMetaSplitProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "webp-dec-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // WebP 无损解码开关同进程 A/B（极致形态重做轮）
            return WebpDecodeSwitchAbProbe.Run(streamPath, Environment.GetEnvironmentVariable("IMGCS_WEBP_SWITCH"));
        }

        if (string.Equals(kernel, "webp-ll-subgreen-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // 减绿逆变换向量化同进程 A/B（T-F18）
            return WebpLLSubtractGreenAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "webp-ll-palette-ab", StringComparison.Ordinal))
        {
            // 调色板打包索引预生成同进程 A/B（T-F09）
            return WebpLLPaletteAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "png-paeth-hist", StringComparison.Ordinal))
        {
            // Paeth 选择器分布取证（专用路径候选的前提取证），生产开关门控
            return PngPaethHistProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "cpuinfo", StringComparison.Ordinal))
        {
            // CPU intrinsic 支持面检测（AVX-512 部署目标评估）
            return CpuInfoProbe.Run();
        }

        if (string.Equals(kernel, "parallel-eligibility", StringComparison.Ordinal))
        {
            // 并行资格与扩展探针（只在 bench 运行，不接入生产路径）
            return ParallelEligibilityProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "zlib-overhead", StringComparison.Ordinal))
        {
            // BCL 压缩与 inflate 封装成本同批 A/B（D0-05）
            return ZlibOverheadProbe.Run();
        }

        if (string.Equals(kernel, "simd-width", StringComparison.Ordinal))
        {
            // Vector256 对 Vector512 的乘加与混合负载（D0-06）
            return SimdWidthProbe.Run();
        }

        if (string.Equals(kernel, "product-hash", StringComparison.Ordinal))
        {
            // 九格式默认编码产物哈希基线（M-06）
            return ProductHashProbe.Run();
        }

        if (string.Equals(kernel, "paeth-avx512-sandbox", StringComparison.Ordinal))
        {
            // Paeth AVX-512 前缀和沙盒（BL-92 复活路径资产化：对拍 + A/B，换机后复制进 Unfilter）
            return PaethAvx512Sandbox.Run(streamPath);
        }

        if (string.Equals(kernel, "vp8-bmode-hist", StringComparison.Ordinal))
        {
            // B_PRED 16 子模式分布（top 模式专用路径候选的前提取证）
            return Vp8BModeHistProbe.Run();
        }

        if (string.Equals(kernel, "webp-cost-ab", StringComparison.Ordinal))
        {
            // 模式选择 cost 累加 SIMD 对照（同进程交替 24 轮末 6 轮中位）
            return WebpCostAbProbe.Run();
        }

        if (string.Equals(kernel, "jpeg-table-ab", StringComparison.Ordinal))
        {
            // JPEG 熵解码整链同进程基准（9 位快表 对 11 位两级表），改前后各跑一次比末 6 轮中位
            return JpegTableAbProbe.Run(streamPath ?? Path.Combine("bench", "corpus", "streams", "JPEG"));
        }

        if (string.Equals(kernel, "png-unfilter-up", StringComparison.Ordinal))
        {
            // 类型 2（Up）反滤波：64 行 × 7680 字节（1920×4）
            var current = new byte[7680];
            var previous = new byte[7680];
            var output = new byte[7680];
            new Random(59).NextBytes(current);
            new Random(61).NextBytes(previous);

            var upScalar = CaseRunner.MeasureKernel(new ActionKernelCase("png.unfilter2.scalar", () =>
            {
                for (var row = 0; row < 64; row++) ImgCs.Codecs.Png.Kernels.Unfilter.Scalar(2, 4, current, previous, output);
            }));
            var upVectorized = CaseRunner.MeasureKernel(new ActionKernelCase("png.unfilter2.vector256", () =>
            {
                for (var row = 0; row < 64; row++) ImgCs.Codecs.Png.Kernels.Unfilter.UpVectorized(2, 4, current, previous, output);
            }));
            var upSpeedup = upScalar / upVectorized;
            Console.WriteLine($"png.unfilter2 scalar={upScalar:F4} ms vector256={upVectorized:F4} ms speedup={upSpeedup:F2}x");
            Console.WriteLine(upSpeedup >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return upSpeedup >= 1.3 ? 0 : 1;
        }

        if (string.Equals(kernel, "webp-graph", StringComparison.Ordinal))
        {
            // graph.png（796×481，gb82-sc）真实流的有损解码段归因：external 批 WebP dec 最差图。
            // 语料不随仓库分发；未下载时跳过该诊断入口。
            var pngPath = Path.Combine("tests", "testdata", "png", "gb82-sc", "graph.png");
            if (!File.Exists(pngPath))
            {
                Console.WriteLine("webp-graph 跳过：tests/testdata/png/gb82-sc/graph.png 不存在（运行 bash tools/fetch-corpus.sh）。");
                return 0;
            }

            using var graphImage = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(pngPath);
            var gw = graphImage.Width;
            var gh = graphImage.Height;
            var graphRgba = new byte[gw * gh * 4];
            graphImage.CopyPixelDataTo(graphRgba);
            using var graphMs = new MemoryStream();
            graphImage.Save(graphMs, ReferenceEncoders.Webp(lossless: false));
            var graphWebp = graphMs.ToArray();
            var graphDest = new byte[gw * gh * 4];

            var warm = System.Diagnostics.Stopwatch.StartNew();
            var warmCount = 0;
            while (warmCount < 60 || warm.ElapsedMilliseconds < 300)
            {
                ImgCs.ImageCodec.TryDecodeInto(graphWebp, graphDest, gw * 4, out _, out _, DecodeOptions.Default);
                warmCount++;
            }

            var graphSamples = new double[21];
            for (var i = 0; i < graphSamples.Length; i++)
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                ImgCs.ImageCodec.TryDecodeInto(graphWebp, graphDest, gw * 4, out _, out _, DecodeOptions.Default);
                t.Stop();
                graphSamples[i] = t.Elapsed.TotalMilliseconds;
            }

            Array.Sort(graphSamples);
            Console.WriteLine($"webp-graph {gw}x{gh} bytes={graphWebp.Length} warmup={warmCount} median={graphSamples[10]:F3} ms");

            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
            ImgCs.ImageCodec.TryDecodeInto(graphWebp, graphDest, gw * 4, out _, out _, DecodeOptions.Default);
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;
            var phase = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.LastPhaseMs;
            var recon = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ReconstructBreakdown;
            Console.WriteLine($"阶段 header={phase.HeaderMs:F3} coeff={phase.CoeffMs:F3} reconstruct={phase.ReconstructMs:F3} emit={phase.EmitMs:F3} ms");
            Console.WriteLine($"重建内 predict={recon.PredictMs:F3} transform={recon.TransformMs:F3} ms");
            var graphMb = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.MbBitsLog;
            var graphSkip = graphMb.Count(e => e.Skip);
            var graphModes = string.Join(",", graphMb.Where(e => !e.Skip).GroupBy(e => e.YMode)
                .OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key}:{g.Count()}"));
            Console.WriteLine($"宏块={graphMb.Count} skip={graphSkip}（{100.0 * graphSkip / Math.Max(graphMb.Count, 1):F1}%）平均ReadBit={graphMb.Average(e => e.Bits):F0} YModeTop={graphModes}");
            Console.WriteLine($"blocks={ImgCs.Codecs.Webp.Vp8.Vp8Decoder.BlocksTotal} " +
                $"tokenHist=[{string.Join(",", ImgCs.Codecs.Webp.Vp8.Vp8Decoder.BlockTokenCountHistogram)}] ctx=[{string.Join(",", ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ContextHistogram)}]");

            // 同进程 ABBA 交替 A/B：skip 快路径 vs 原「加零逆变换」路径，24 轮取末 6 轮中位
            var productFast = new byte[graphDest.Length];
            var productSlow = new byte[graphDest.Length];
            var productNoBPred = new byte[graphDest.Length];
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPath = true;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPathBPred = true;
            ImgCs.ImageCodec.TryDecodeInto(graphWebp, productFast, gw * 4, out _, out _, DecodeOptions.Default);
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPathBPred = false;
            ImgCs.ImageCodec.TryDecodeInto(graphWebp, productNoBPred, gw * 4, out _, out _, DecodeOptions.Default);
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPathBPred = true;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPath = false;
            ImgCs.ImageCodec.TryDecodeInto(graphWebp, productSlow, gw * 4, out _, out _, DecodeOptions.Default);
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPath = true;
            Console.WriteLine($"产物逐字节一致（快路径 vs 原路径）：{productFast.AsSpan().SequenceEqual(productSlow)}；B_PRED 走慢路径时：{productNoBPred.AsSpan().SequenceEqual(productSlow)}");

            // Y 平面级定位：两路径各 dump 一次，找首个不同像素与其宏块模式
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPath = true;
            ImgCs.ImageCodec.TryDecodeInto(graphWebp, graphDest, gw * 4, out _, out _, DecodeOptions.Default);
            var dumpFast = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.DumpY;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPath = false;
            ImgCs.ImageCodec.TryDecodeInto(graphWebp, graphDest, gw * 4, out _, out _, DecodeOptions.Default);
            var dumpSlow = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.DumpY;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPath = true;
            if (dumpFast is not null && dumpSlow is not null)
            {
                for (var i = 0; i < dumpFast.Length; i++)
                {
                    if (dumpFast[i] == dumpSlow[i]) continue;
                    var px0 = i % gw;
                    var py0 = i / gw;
                    var mb = (py0 / 16) * ((gw + 15) / 16) + px0 / 16;
                    var mode = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.MbBitsLog.FirstOrDefault(e => e.Mb == mb);
                    Console.WriteLine($"Y 首个差异 ({px0},{py0}) fast={dumpFast[i]} slow={dumpSlow[i]} mb={mb} skip={mode.Skip} yMode={mode.YMode}");
                    Console.Write("  row0 fast px44..52:");
                    for (var xx = 44; xx <= 52 && xx < gw; xx++) Console.Write($" {dumpFast[xx]}");
                    Console.Write("\n  row0 slow px44..52:");
                    for (var xx = 44; xx <= 52 && xx < gw; xx++) Console.Write($" {dumpSlow[xx]}");
                    Console.Write("\n  row1 fast px44..52:");
                    for (var xx = 44; xx <= 52 && xx < gw; xx++) Console.Write($" {dumpFast[gw + xx]}");
                    Console.Write("\n  row1 slow px44..52:");
                    for (var xx = 44; xx <= 52 && xx < gw; xx++) Console.Write($" {dumpSlow[gw + xx]}");
                    Console.WriteLine();
                    break;
                }
            }
            for (var i = 0; i < productFast.Length; i++)
            {
                if (productFast[i] == productSlow[i]) continue;
                var pixel = i / 4;
                Console.WriteLine($"首个差异 @byte{i} px({pixel % gw},{pixel / gw}) 通道{i % 4} fast={productFast[i]} slow={productSlow[i]}");
                var diffs = 0;
                for (var j = i; j < productFast.Length; j++) if (productFast[j] != productSlow[j]) diffs++;
                Console.WriteLine($"差异字节总数 {diffs} / {productFast.Length}");
                break;
            }
            double GraphBatch(bool fast)
            {
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPath = fast;
                var batchWatch = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < 10; i++) ImgCs.ImageCodec.TryDecodeInto(graphWebp, graphDest, gw * 4, out _, out _, DecodeOptions.Default);
                return batchWatch.Elapsed.TotalMilliseconds / 10;
            }

            var abOn = new List<double>();
            var abOff = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                var on = GraphBatch(true);
                var off = GraphBatch(false);
                if (round >= 18)
                {
                    abOn.Add(on);
                    abOff.Add(off);
                }
            }

            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.SkipMacroblockFastPath = true;
            abOn.Sort();
            abOff.Sort();
            var medOn = abOn[abOn.Count / 2];
            var medOff = abOff[abOff.Count / 2];
            Console.WriteLine($"A/B 同进程 24 轮末 6：skip快路径 {medOn:F4} ms vs 原加零路径 {medOff:F4} ms，B/A {medOff / medOn:F3}");

            // 隔离对照：跳过系数概率表更新（用默认表，产物会变，只看耗时归属）
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.IgnoreCoeffProbUpdates = true;
            for (var i = 0; i < 20; i++) ImgCs.ImageCodec.TryDecodeInto(graphWebp, graphDest, gw * 4, out _, out _, DecodeOptions.Default);
            var noUpdateSamples = new double[21];
            for (var i = 0; i < noUpdateSamples.Length; i++)
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                ImgCs.ImageCodec.TryDecodeInto(graphWebp, graphDest, gw * 4, out _, out _, DecodeOptions.Default);
                t.Stop();
                noUpdateSamples[i] = t.Elapsed.TotalMilliseconds;
            }

            Array.Sort(noUpdateSamples);
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.IgnoreCoeffProbUpdates = false;
            Console.WriteLine($"对照（跳过概率表更新）median={noUpdateSamples[10]:F3} ms（产物不同，仅耗时归属）");
            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-sameimage", StringComparison.Ordinal))
        {
            // 同一张图的两种编码器流：mb 0–20 的逐块 ReadBit 次数对比（无归一化抖动）。
            const int width = 1920;
            const int height = 1080;
            var raw = File.ReadAllBytes(Path.Combine("tmp", "grad-source.raw"));
            using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(raw, width, height);
            using var stream = new MemoryStream();
            image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
            var sharpWebp = stream.ToArray();
            var libWebp = File.ReadAllBytes(Path.Combine("tmp", "grad-complex-libwebp.webp"));

            foreach (var (name, webp) in new[] { ("ImageSharp", sharpWebp), ("libwebp", libWebp) })
            foreach (var defProbs in new[] { false, true })
            {
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.IgnoreCoeffProbUpdates = defProbs;
                var destination = new byte[width * height * 4];
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                var ok = ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var decodeError, DecodeOptions.Default);
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;

                var parts = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PartitionUsage;
                var mbBits = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.MbBitsLog;
                Console.WriteLine($"{name} defProbs={defProbs}: bytes={webp.Length} ok={ok} err={decodeError}");
                foreach (var pu in parts)
                {
                    Console.WriteLine($"   token {pu.ConsumedBits}/{pu.LengthBits}（{100.0 * pu.ConsumedBits / pu.LengthBits:F1}%）");
                }

                Console.WriteLine("   mb 0–20 ReadBit 次数 (mb:reads/skip/y/uv):");
                Console.WriteLine("     " + string.Join(" ", mbBits.Where(e => e.Mb <= 20).Select(e => $"{e.Mb}:{e.Bits}{(e.Skip ? "S" : "")}/{e.YMode}/{e.UvMode}")));
                var low = mbBits.Count(e => !e.Skip && e.Bits <= 0);
                var tiny = mbBits.Where(e => !e.Skip && e.Bits < 20).ToList();
                Console.WriteLine($"   非 skip 且 ReadBit=0：{low} 个；ReadBit<20：{tiny.Count} 个 / {mbBits.Count}");
                if (tiny.Count > 0)
                {
                    Console.WriteLine("   前 16 个 ReadBit<20 的宏块 (mb:reads/skip/y/uv): " + string.Join(" ",
                        tiny.Take(16).Select(e => $"{e.Mb}:{e.Bits}{(e.Skip ? "S" : "")}/{e.YMode}/{e.UvMode}")));
                }

                // 按宏块行的平均 reads，看消费量在哪一行开始崩
                var perRow = mbBits.GroupBy(e => e.Mb / 120).OrderBy(g => g.Key)
                    .Select(g => (Row: g.Key, Avg: g.Average(e => e.Bits))).ToList();
                Console.WriteLine("   每宏块行平均 ReadBit（r0..r9, r30, r60）: " + string.Join(" ",
                    perRow.Where(r => r.Row <= 9 || r.Row == 30 || r.Row == 60).Select(r => $"r{r.Row}:{r.Avg:F0}")));
            }

            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.IgnoreCoeffProbUpdates = false;
            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-divergence", StringComparison.Ordinal))
        {
            // 找「同 yMode + 同 skip 但 ReadBit 差 >10」的第一个宏块：那是 token 流破位点。
            const int width = 1920;
            const int height = 1080;
            var raw = File.ReadAllBytes(Path.Combine("tmp", "grad-source.raw"));
            using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(raw, width, height);
            using var stream = new MemoryStream();
            image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
            var sharpWebp = stream.ToArray();
            var libWebP = File.ReadAllBytes(Path.Combine("tmp", "grad-complex-libwebp.webp"));

            List<(int Mb, int Bits, bool Skip, int YMode, int UvMode)> Capture(byte[] webp)
            {
                var destination = new byte[width * height * 4];
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _, DecodeOptions.Default);
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;
                return [.. ImgCs.Codecs.Webp.Vp8.Vp8Decoder.MbBitsLog];
            }

            var a = Capture(sharpWebp);
            var b = Capture(libWebP);
            var firstDiv = -1;
            for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                if (a[i].Skip != b[i].Skip || a[i].YMode != b[i].YMode || a[i].UvMode != b[i].UvMode) continue;
                if (Math.Abs(a[i].Bits - b[i].Bits) > 10)
                {
                    firstDiv = i;
                    break;
                }
            }

            Console.WriteLine($"同 yMode + 同 uvMode + 同 skip 且 ReadBit 差 >10 的第一个宏块：{(firstDiv < 0 ? "无" : firstDiv.ToString())}");
            if (firstDiv >= 0)
            {
                // 该宏块内部逐块对比（Y2=0、Y=1..16、U=17..20、V=21..24）
                var dstA = new byte[width * height * 4];
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                ImgCs.ImageCodec.TryDecodeInto(sharpWebp, dstA, width * 4, out _, out _, DecodeOptions.Default);
                var blocksA = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.BlockBitLog.Where(e => e.Mb == firstDiv).ToList();
                ImgCs.ImageCodec.TryDecodeInto(libWebP, dstA, width * 4, out _, out _, DecodeOptions.Default);
                var blocksB = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.BlockBitLog.Where(e => e.Mb == firstDiv).ToList();
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;

                Console.WriteLine($"  mb {firstDiv} 逐块 ReadBit（kind 本库/libwebp）：");
                for (var k = 0; k <= 24; k++)
                {
                    var va = blocksA.FirstOrDefault(e => e.Kind == k).Bits;
                    var vb = blocksB.FirstOrDefault(e => e.Kind == k).Bits;
                    var label = k == 0 ? "Y2" : k <= 16 ? $"Y{k - 1}" : k <= 20 ? $"U{k - 17}" : $"V{k - 21}";
                    var mark = va != vb ? " *" : "";
                    Console.WriteLine($"    {label,-4} {va,4}/{vb,-4}{mark}");
                }
            }
            if (firstDiv >= 0)
            {
                Console.WriteLine($"  mb {firstDiv}（行 {firstDiv / 120} 列 {firstDiv % 120}）：本库 {a[firstDiv].Bits} / libwebp {b[firstDiv].Bits}，yMode {a[firstDiv].YMode} uvMode {a[firstDiv].UvMode}");
                var lo = Math.Max(0, firstDiv - 6);
                Console.WriteLine("  前后各 6 个宏块 (mb 本库/libwebp, y/uv):");
                for (var i = lo; i < Math.Min(lo + 13, a.Count); i++)
                {
                    var mark = a[i].YMode == b[i].YMode && !a[i].Skip == !b[i].Skip ? " " : "*";
                    Console.WriteLine($"    {mark} {i,5}: {a[i].Bits,5}/{b[i].Bits,-5} y{a[i].YMode}/y{b[i].YMode} uv{a[i].UvMode}/uv{b[i].UvMode}{(a[i].Skip ? " S" : "")}");
                }
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-matched", StringComparison.Ordinal))
        {
            // 同图两流中「同 yMode 且同 skip」的宏块逐块对比 ReadBit 次数。
            const int width = 1920;
            const int height = 1080;
            var raw = File.ReadAllBytes(Path.Combine("tmp", "grad-source.raw"));
            using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(raw, width, height);
            using var stream = new MemoryStream();
            image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
            var sharpWebp = stream.ToArray();
            var libWebp = File.ReadAllBytes(Path.Combine("tmp", "grad-complex-libwebp.webp"));

            List<(int Mb, int Bits, bool Skip, int YMode, int UvMode)> Capture(byte[] webp)
            {
                var destination = new byte[width * height * 4];
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _, DecodeOptions.Default);
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;
                return [.. ImgCs.Codecs.Webp.Vp8.Vp8Decoder.MbBitsLog];
            }

            var a = Capture(sharpWebp);
            var b = Capture(libWebp);

            var matched = 0;
            var identical = 0;
            var near = 0;
            var far = 0;
            var diffs = new List<(int Mb, int A, int B, int YMode)>();
            for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                if (a[i].Skip != b[i].Skip || a[i].YMode != b[i].YMode) continue;
                matched++;
                var d = a[i].Bits - b[i].Bits;
                if (d == 0) identical++;
                else if (Math.Abs(d) <= 5) near++;
                else
                {
                    far++;
                    diffs.Add((a[i].Mb, a[i].Bits, b[i].Bits, a[i].YMode));
                }
            }

            Console.WriteLine($"同 yMode 且同 skip 的宏块：{matched} / {a.Count}");
            Console.WriteLine($"  ReadBit 完全相同：{identical}（{100.0 * identical / Math.Max(1, matched):F1}%）");
            Console.WriteLine($"  差 ≤5：{near}；差 >5：{far}");
            if (diffs.Count > 0)
            {
                Console.WriteLine("  差异 >5 的前 12 个 (mb:本库/libwebp, yMode): " + string.Join(" ",
                    diffs.Take(12).Select(d => $"{d.Mb}:{d.A}/{d.B},y{d.YMode}")));
                var firstFar = diffs[0].Mb;
                Console.WriteLine($"  第一个差异 >5 的宏块：{firstFar}（行 {firstFar / 120} 列 {firstFar % 120}）");
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-compare", StringComparison.Ordinal))
        {
            // 同解码器、两种流：ImageSharp（本库解错）vs libwebp（本库解对）的 token 消费比例。
            foreach (var (path, w, h) in new[]
            {
                ("tmp/grad-imagesharp.webp", 1920, 1080),
                ("tmp/grad-pillow.webp", 1920, 1920),
            })
            {
                if (!File.Exists(path)) { Console.WriteLine($"{path} 不存在"); continue; }
                var webp = File.ReadAllBytes(path);
                var destination = new byte[w * h * 4];
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                var ok = ImgCs.ImageCodec.TryDecodeInto(webp, destination, w * 4, out _, out var decodeError, DecodeOptions.Default);
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;

                var header = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.HeaderUsage;
                var parts = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PartitionUsage;
                Console.WriteLine($"{path} ok={ok} err={decodeError}");
                Console.WriteLine($"   头分区 {header.ConsumedBits}/{header.LengthBits}（{100.0 * header.ConsumedBits / header.LengthBits:F1}%）");
                foreach (var pu in parts)
                {
                    Console.WriteLine($"   token 分区 {pu.Partition}: {pu.ConsumedBits}/{pu.LengthBits}（{100.0 * pu.ConsumedBits / pu.LengthBits:F1}%）failed={pu.Failed}");
                }

                Console.WriteLine($"   token 类别 0..10 / EOB: {string.Join("/", ImgCs.Codecs.Webp.Vp8.Vp8Decoder.TokenHistogram)}");
                var ep = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.EobProbs;
                Console.WriteLine($"   band0 EOB 概率: T0 c0/c1/c2 = {ep.C0}/{ep.C1}/{ep.C2} | T3 c0/c1 = {ep.T3C0}/{ep.T3C1}");
                var mbBits = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.MbBitsLog;
                if (mbBits.Count > 0)
                {
                    Console.WriteLine("   mb 125–155 消费位数 (mb:bits/skip/y/uv):");
                    var slice = mbBits.Where(e => e.Mb >= 125 && e.Mb <= 155).ToList();
                    Console.WriteLine("     " + string.Join(" ", slice.Select(e => $"{e.Mb}:{e.Bits}{(e.Skip ? "S" : "")}/{e.YMode}/{e.UvMode}")));
                    var zeroBits = mbBits.Count(e => !e.Skip && e.Bits <= 0);
                    Console.WriteLine($"   非 skip 但消费≤0 位的宏块数：{zeroBits}");
                }

                var big = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.BigTokenLog;
                Console.WriteLine($"   类别≥8 位置 (mb,token,bit): {string.Join(" ", big.Select(e => $"({e.Mb},{e.Token},{e.BitPos})"))}");
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-pillow", StringComparison.Ordinal))
        {
            // 分叉实验：libwebp（Pillow）编码的流，本库解码与 libwebp 解码逐像素对比。
            // 若这里 PSNR 正常，说明缺陷只在特定编码器产出的流上，与解码器本身无关。
            var webp = File.ReadAllBytes(Path.Combine("tmp", "grad-pillow.webp"));
            var reference = File.ReadAllBytes(Path.Combine("tmp", "grad-pillow-ref.raw"));
            const int width = 1920;
            const int height = 1920;
            var destination = new byte[width * height * 4];

            if (!ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out var info, out var decodeError, DecodeOptions.Default))
            {
                Console.WriteLine($"解码失败 {decodeError}");
                return ExitSelfCheckFailed;
            }

            var summary = ImgCs.TestKit.Oracle.Compare(reference, destination);
            Console.WriteLine($"libwebp 流 bytes {webp.Length} | 本库解码 {info.Width}x{info.Height} | PSNR {summary.Psnr:F2} | maxErr {summary.MaxAbsoluteError}");
            Console.WriteLine(summary.Psnr >= 38 ? "对照通过：本库可正确解码 libwebp 流" : "对照失败：本库解码 libwebp 流同样异常");
            return 0;
        }

        if (string.Equals(kernel, "gif-enc-dec", StringComparison.Ordinal))
        {
            // GIF 编码段归因：透明扫描 / 量化（统计 + MedianCut + 映射）/ LZW。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in Enum.GetValues<TestCorpusProfile>())
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Gif);
                var destination = new byte[bound];

                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"gif-enc.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryEncodeGif(rgba, width, height, width * 4, ImgCs.GifEncodeOptions.Default, destination, out _, out _);
                }), warmup: 3, iterations: 11);

                ImgCs.Codecs.Gif.GifCodec.PhaseTrace = true;
                ImgCs.ImageCodec.TryEncodeGif(rgba, width, height, width * 4, ImgCs.GifEncodeOptions.Default, destination, out var written, out var encodeError);
                ImgCs.Codecs.Gif.GifCodec.PhaseTrace = false;
                var phases = ImgCs.Codecs.Gif.GifCodec.EncodePhaseMs;
                var sum = phases.AlphaScanMs + phases.QuantizeMs + phases.LzwMs;
                Console.WriteLine(
                    $"{profile,-14} bytes {written,8} | 热态 {hot,7:F2} | 透明扫描 {phases.AlphaScanMs,5:F2} | 量化 {phases.QuantizeMs,6:F2}（{(ImgCs.Codecs.Gif.GifCodec.QuantizeDiag.UseHistogram ? "直方图" : "精确 " + ImgCs.Codecs.Gif.GifCodec.QuantizeDiag.UniqueColors + " 色")}：统计 {ImgCs.Codecs.Gif.GifCodec.QuantizeBreakdown.HistogramMs:F1} / 切分 {ImgCs.Codecs.Gif.GifCodec.QuantizeBreakdown.MedianCutMs:F1} / 映射 {ImgCs.Codecs.Gif.GifCodec.QuantizeBreakdown.MapMs:F1}） | LZW {phases.LzwMs,6:F2} | 三段和 {sum,6:F2} | 总 {phases.TotalMs,6:F2} ms | err={encodeError}");
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-ll-effort", StringComparison.Ordinal))
        {
            return WebpLlEffortProbe.Run();
        }

        if (string.Equals(kernel, "png-filter-cost", StringComparison.Ordinal))
        {
            return PngFilterCostProbe.Run();
        }

        if (string.Equals(kernel, "png-enc", StringComparison.Ordinal))
        {
            return PngEncProbe.Run();
        }

        if (string.Equals(kernel, "png-enc-filter-share", StringComparison.Ordinal))
        {
            return PngEncFilterShareProbe.Run();
        }

        if (string.Equals(kernel, "exr-enc-copy-share", StringComparison.Ordinal))
        {
            return ExrEncCopyShareProbe.Run();
        }

        if (string.Equals(kernel, "jpeg-dec-restart", StringComparison.Ordinal))
        {
            return JpegDecRestartProbe.Run();
        }

        if (string.Equals(kernel, "jpeg-enc-opt", StringComparison.Ordinal))
        {
            return JpegEncOptShareProbe.Run();
        }

        if (string.Equals(kernel, "jpeg-enc-dec", StringComparison.Ordinal) || string.Equals(kernel, "jpeg-enc-444", StringComparison.Ordinal))
        {
            // JPEG 编码段归因：色彩采样 / FDCT 与量化 / Huffman 写位。
            // jpeg-enc-444 变体：Ycbcr444 采样（块数翻倍，4:4:4 色度路径单独取证）。
            var use444 = string.Equals(kernel, "jpeg-enc-444", StringComparison.Ordinal);
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in Enum.GetValues<TestCorpusProfile>())
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var options = new ImgCs.JpegEncodeOptions { Quality = 85, Sampling = use444 ? ImgCs.JpegSampling.Ycbcr444 : ImgCs.JpegSampling.Ycbcr420 };
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Jpeg);
                var destination = new byte[Math.Max(bound, 1024)];

                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"jpeg-enc.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, destination, out _, out _);
                }), warmup: 3, iterations: 11);

                // 归因单独跑一次（PhaseTrace 引入计时开销，不能混进热态测量）
                ImgCs.Codecs.Jpeg.JpegEncoder.PhaseTrace = true;
                ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, destination, out var written, out var encodeError);
                ImgCs.Codecs.Jpeg.JpegEncoder.PhaseTrace = false;
                var phases = ImgCs.Codecs.Jpeg.JpegEncoder.EncodePhaseMs;
                var sum = phases.SampleMs + phases.DctMs + phases.HuffmanMs;
                ImgCs.Codecs.Jpeg.JpegBitWriter.WriteTicks = 0;
                ImgCs.Codecs.Jpeg.JpegBitWriter.ProfileWrites = true;
                ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, destination, out _, out _);
                ImgCs.Codecs.Jpeg.JpegBitWriter.ProfileWrites = false;
                var writeMs = ImgCs.Codecs.Jpeg.JpegBitWriter.WriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                // AC 扫描非零占比（ProfileSymbols 归因跑一次）：量 zigzag 63 次扫描中零系数比例
                ImgCs.Codecs.Jpeg.JpegEncoder.NonZeroScanCount = 0;
                ImgCs.Codecs.Jpeg.JpegEncoder.NonZeroCount = 0;
                Array.Clear(ImgCs.Codecs.Jpeg.JpegEncoder.RunHistogram);
                ImgCs.Codecs.Jpeg.JpegEncoder.ProfileSymbols = true;
                ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, destination, out _, out _);
                ImgCs.Codecs.Jpeg.JpegEncoder.ProfileSymbols = false;
                var nonZeroPct = ImgCs.Codecs.Jpeg.JpegEncoder.NonZeroCount * 100.0 / Math.Max(1, ImgCs.Codecs.Jpeg.JpegEncoder.NonZeroScanCount);
                var runHist = ImgCs.Codecs.Jpeg.JpegEncoder.RunHistogram;
                var runTotal = runHist.Sum();
                var runZeroPct = runTotal > 0 ? runHist[0] * 100.0 / runTotal : 0;
                if (use444 && written > 0)
                {
                    var ff = 0;
                    for (var q = 0; q < written; q++) if (destination[q] == 0xFF) ff++;
                    Console.WriteLine($"              444 产物 0xFF 字节 {ff} / {written}（{100.0 * ff / written:F2}%，位写慢路径上界参考）");
                }

                Console.WriteLine(
                    $"{profile,-14} bytes {written,8} | 热态 {hot,7:F2} | 采样 {phases.SampleMs,6:F2} | FDCT {phases.DctMs,7:F2} | 熵编码 {phases.HuffmanMs,6:F2}（其中位写 {writeMs:F2}，占熵段 {writeMs * 100 / Math.Max(0.01, phases.HuffmanMs):F0}%） | 三段和 {sum,7:F2} | 总 {phases.TotalMs,7:F2} ms | AC非零 {nonZeroPct:F1}% run0 {runZeroPct:F0}% | err={encodeError}");
            }

            return 0;
        }

        if (string.Equals(kernel, "jpeg-small", StringComparison.Ordinal))
        {
            // 小图固定开销：256×256 的编码/解码在无 GC 屏障下的真实成本（矩阵每迭代前有 gen2 回收）
            const int width = 256;
            const int height = 256;
            var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
            var options = new ImgCs.JpegEncodeOptions { Quality = 85 };
            var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Jpeg);
            var destination = new byte[Math.Max(bound, 1024)];
            var decoded = new byte[width * height * 4];
            if (!ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, destination, out var written, out var encodeError))
            {
                Console.Error.WriteLine($"encode failed: {encodeError}");
                return ExitSelfCheckFailed;
            }

            var encodeSmall = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.enc256", () =>
            {
                ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, destination, out _, out _);
            }));
            Directory.CreateDirectory("tmp");
            File.WriteAllBytes("tmp/jpeg256-ours.bin", destination.AsSpan(0, written));
            var decodeSmall = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.dec256", () =>
            {
                ImgCs.ImageCodec.TryDecodeInto(destination.AsSpan(0, written), decoded, width * 4, out _, out _, DecodeOptions.Default);
            }));
            Console.WriteLine($"jpeg.enc256 {encodeSmall:F4} ms（产物 {written} B，无 GC 屏障）");
            Console.WriteLine($"jpeg.dec256 {decodeSmall:F4} ms（无 GC 屏障）");
            return 0;
        }

        if (string.Equals(kernel, "webp-huffman", StringComparison.Ordinal))
        {
            // VP8L 规范前缀码解码吞吐回归入口（8 位快表，码长 >8 由生产实现自行回退）。
            // 合成码长：8×5 位 + 16×6 位 + 32×7 位 + 64×8 位（Kraft = 1.0，满覆盖，共 120 符号）。
            var lengths = new byte[280];
            for (var i = 0; i < 8; i++) lengths[i] = 5;
            for (var i = 8; i < 24; i++) lengths[i] = 6;
            for (var i = 24; i < 56; i++) lengths[i] = 7;
            for (var i = 56; i < 120; i++) lengths[i] = 8;

            var table = ImgCs.Codecs.Webp.Vp8lHuffman.Build(lengths);
            if (table is null)
            {
                Console.Error.WriteLine("Huffman 表构造失败");
                return ExitSelfCheckFailed;
            }

            var data = new byte[1 << 22];
            Array.Fill(data, (byte)0x55);

            var symbolSum = 0;
            var symbolMs = CaseRunner.MeasureKernel(new ActionKernelCase("webp.huffman", () =>
            {
                var reader = new ImgCs.Codecs.Webp.Vp8lBitReader(data);
                var sum = 0;
                for (var i = 0; i < 1_000_000; i++) sum += table.Decode(ref reader);
                symbolSum = sum;
            }));

            Console.WriteLine($"webp.huffman 1M symbols {symbolMs:F4} ms sums={symbolSum}");
            return 0;
        }

        if (string.Equals(kernel, "webp-huffman-wide", StringComparison.Ordinal))
        {
            // 快表位宽容度：同一码表与位流，8 / 12 / 16 位对比。
            // 码长分布模拟真实 VP8L：大量短码 + 少量长码（含 9–12 位）。
            var lengths = new byte[280];
            for (var i = 0; i < 64; i++) lengths[i] = 5;
            for (var i = 64; i < 128; i++) lengths[i] = 7;
            for (var i = 128; i < 192; i++) lengths[i] = 9;
            for (var i = 192; i < 240; i++) lengths[i] = 11;
            for (var i = 240; i < 264; i++) lengths[i] = 12;

            var data = new byte[1 << 22];
            Array.Fill(data, (byte)0x55);
            const int symbolCount = 1_000_000;

            var results = new List<(int Bits, double Ms, int Sum)>();
            foreach (var bits in new[] { 8, 12, 16 })
            {
                var table = Vp8lHuffmanWide.Build(lengths, bits);
                var sum = 0;
                var ms = CaseRunner.MeasureKernel(new ActionKernelCase($"webp.huffman.wide{bits}", () =>
                {
                    sum = Vp8lHuffmanWide.Decode(table, data, symbolCount);
                }), warmup: 3, iterations: 11);
                results.Add((bits, ms, sum));
            }

            foreach (var (bits, ms, sum) in results)
            {
                Console.WriteLine($"webp.huffman {bits,2} 位快表：{ms:F4} ms（sum={sum}）{(bits == 8 ? "" : $" 相对 8 位 {results[0].Ms / ms:F2}x")}");
            }

            var consistent = results.All(r => r.Sum == results[0].Sum);
            var best = results.Max(r => results[0].Ms / r.Ms);
            Console.WriteLine($"符号和一致：{consistent}；最佳加速 {best:F2}x");
            var pass = consistent && best >= 1.3;
            Console.WriteLine(pass ? "阶段 2 准入：达标（≥1.3× 且符号一致）" : "阶段 2 准入：未达标");
            return pass ? 0 : 1;
        }

        if (string.Equals(kernel, "webp-dec", StringComparison.Ordinal))
        {
            // VP8L 解码段归因：主图熵解码（含颜色缓存与距离拷贝）/ 逆变换。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in Enum.GetValues<TestCorpusProfile>())
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Webp);
                var encoded = new byte[bound];
                ImgCs.ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, encoded, out var written, out _);
                var stream = encoded.AsSpan(0, written).ToArray();
                var destination = new byte[width * height * 4];
                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"webp-dec.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
                }), warmup: 3, iterations: 11);
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out var decodeError, DecodeOptions.Default);
                ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = true;
                ImgCs.Codecs.Webp.Vp8lDecoder.HuffmanHitCount = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.HuffmanMissCount = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.LastColorTransformMs = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.LastSubtractGreenMs = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.LastOtherTransformMs = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts = default;
                ImgCs.Codecs.Webp.Vp8lDecoder.CopyShape = default;
                // 单次全链路计时与本次分配字节：把「热态 − 两段之和」拆成「段内未覆盖」与「解码器外层开销」。
                var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                var tracedWatch = System.Diagnostics.Stopwatch.StartNew();
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
                tracedWatch.Stop();
                var tracedAllocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                var tracedTotalMs = tracedWatch.Elapsed.TotalMilliseconds;
                // 连续再解两次，确认分配是「池预热一次」还是「每轮都有」。
                var repeatBefore = GC.GetAllocatedBytesForCurrentThread();
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
                var repeatAllocated = (GC.GetAllocatedBytesForCurrentThread() - repeatBefore) / 2;
                var lastPredictorMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs;
                var lastColorMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastColorTransformMs;
                var lastSubtractGreenMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastSubtractGreenMs;
                var lastOtherMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastOtherTransformMs;
                var lastSymbols = ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts;
                var copyShape = ImgCs.Codecs.Webp.Vp8lDecoder.CopyShape;
                ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = false;
                // 命中统计随快路径内联下沉（V-N9，2026-11-29）：命中 = 主循环符号总数 - 慢路径 miss
                var misses = ImgCs.Codecs.Webp.Vp8lDecoder.HuffmanMissCount;
                var total = lastSymbols.Green + lastSymbols.OtherComponents;
                var hits = total - misses;
                if (total > 0)
                {
                    Console.WriteLine($"   Huffman 快表：命中 {hits} / 回退 {misses}（{100.0 * misses / total:F2}% 未覆盖）");
                }
                var hist = ImgCs.Codecs.Webp.Vp8lDecoder.PredictModeHistogram;
                var modeCount = hist[0];
                var totalMode = 0;
                for (var i = 1; i <= 14; i++) totalMode += hist[i];

                var phases = ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs;
                if (profile == TestCorpusProfile.Gradient || profile == TestCorpusProfile.UiLowEntropy)
                {
                    var parts = Enumerable.Range(0, 14)
                        .Select(i => (Mode: i, Count: hist[1 + i]))
                        .Where(x => x.Count > 0)
                        .OrderByDescending(x => x.Count)
                        .Select(x => $"m{x.Mode}:{100.0 * x.Count / Math.Max(1, totalMode):F1}%");
                    Console.WriteLine($"   mode 分布（{modeCount} 个 tile，{totalMode} 像素）：{string.Join(" ", parts)}");
                }

                var modeGrid = ImgCs.Codecs.Webp.Vp8lEncoder.LastPredictorModeGrid;
                var modeHistogram = "";
                if (modeGrid is not null)
                {
                    var histogram = new int[16];
                    foreach (var mode in modeGrid) histogram[mode & 0xF]++;
                    modeHistogram = string.Join("/", Enumerable.Range(0, 14).Select(i => $"{i}:{histogram[i]}"));
                }

                Console.WriteLine($"{profile,-14} bytes {written,8} | 热态 {hot,7:F2} | 熵+拷贝 {phases.EntropyMs,7:F2} | 逆变换 {phases.InverseMs,6:F2} ms | err={decodeError}");
                Console.WriteLine(
                    $"               逆变换细分：预测 {lastPredictorMs:F2} / 色彩变换 {lastColorMs:F2} / 减绿 {lastSubtractGreenMs:F2} / 色彩索引 {lastOtherMs:F2}"
                    + $" | 符号 {lastSymbols.Green + lastSymbols.OtherComponents}（G {lastSymbols.Green} / 其余分量 {lastSymbols.OtherComponents}）"
                    + $" 复制像素 {lastSymbols.CopyPixels} 缓存命中 {lastSymbols.CacheHits}");
                Console.WriteLine(
                    $"               复制形态：操作 {copyShape.CopyOps} 次，不重叠 {copyShape.NonOverlapPixels} 像素（"
                    + $"{100.0 * copyShape.NonOverlapPixels / Math.Max(1, copyShape.NonOverlapPixels + copyShape.OverlapPixels):F1}%）"
                    + $" / 重叠 {copyShape.OverlapPixels} 像素"
                    + $"；平均 distance {(copyShape.CopyOps == 0 ? 0 : (double)ImgCs.Codecs.Webp.Vp8lDecoder.CopyTotalDistance / copyShape.CopyOps):F1}"
                    + $"，cache 大小 {ImgCs.Codecs.Webp.Vp8lDecoder.LastCacheSize}");
                Console.WriteLine(
                    $"               单次全链路 {tracedTotalMs:F2} ms（两段之和 {phases.EntropyMs + phases.InverseMs:F2}，"
                    + $"段内未覆盖 {Math.Max(0, tracedTotalMs - phases.EntropyMs - phases.InverseMs):F2}），"
                    + $"热态差额 {hot - tracedTotalMs:F2}，本次分配 {tracedAllocated:N0} B，稳态分配 {repeatAllocated:N0} B");
                if (modeHistogram.Length > 0) Console.WriteLine($"               mode 直方图 {modeHistogram}");
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-dumpy", StringComparison.Ordinal) && streamPath is not null)
        {
            // 导出本库解码后的亮度平面（原始 Y，非 RGB 反算），供与参考解码逐像素比对。
            var webp = File.ReadAllBytes(streamPath);
            var (width, height) = ImgCs.ImageCodec.TryReadInfo(webp, out var info, out _, DecodeOptions.Default)
                ? (info.Width, info.Height)
                : (1920, 1080);
            var destination = new byte[width * height * 4];
            var dumpForcedMb = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_FORCE_MODE_MB"), out var dumpMb) ? dumpMb : -1;
            var dumpForcedMode = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_FORCE_MODE"), out var dumpMode) ? dumpMode : 0;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ForcedYModeMb = dumpForcedMb;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ForcedYMode = dumpForcedMode;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.DumpY = null;
            ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var decodeError, DecodeOptions.Default);
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ForcedYModeMb = -1;
            var dump = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.DumpY;
            if (dump is null)
            {
                Console.WriteLine($"DumpY 未生成（err={decodeError}）");
                return 1;
            }

            File.WriteAllBytes("tmp/prod-y.bin", dump);
            File.WriteAllBytes("tmp/prod-rgba.bin", destination);
            var fs = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.FilterStats;
            Console.WriteLine($"已导出 {width}x{height} 的 Y 平面到 tmp/prod-y.bin（err={decodeError}）");
            Console.WriteLine($"滤波：生效宏块 {fs.Active}/{width / 16 * (height / 16)}，最高级别 {fs.Max}，级别和 {fs.Sum}");
            return 0;
        }

        if (string.Equals(kernel, "tiff-dec", StringComparison.Ordinal))
        {
            // TIFF 条带解码分段归因：解压（LZW/Deflate）/ 反预测 / 行写出。
            // 默认取流仓库的 TIFF-LZW 判定流，与矩阵同源。
            var path = streamPath ?? "bench/corpus/streams/TIFF/TIFF-lzw-PhotoLike-1920x1080.bin";
            if (!File.Exists(path)) { Console.Error.WriteLine($"{path} 不存在"); return ExitUsage; }
            var stream = File.ReadAllBytes(path);
            var destination = new byte[1920 * 1080 * 4];
            for (var i = 0; i < 2; i++) ImgCs.ImageCodec.TryDecodeInto(stream, destination, 1920 * 4, out _, out _, DecodeOptions.Default);

            ImgCs.Codecs.Tiff.TiffDecoder.PhaseTrace = true;
            var times = new List<double>();
            var info = default(ImgCs.ImageInfo);
            for (var i = 0; i < 5; i++)
            {
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, 1920 * 4, out info, out _, DecodeOptions.Default);
                times.Add((System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            }

            ImgCs.Codecs.Tiff.TiffDecoder.PhaseTrace = false;
            var phase = ImgCs.Codecs.Tiff.TiffDecoder.DecodePhaseMs;
            times.Sort();
            Console.WriteLine($"{Path.GetFileName(path)} {info.Width}x{info.Height} | 中位 {times[2]:F2} ms");
            Console.WriteLine($"   解压 {phase.DecompressMs:F2} / 反预测 {phase.PredictorMs:F2} / 行写 {phase.WriteMs:F2} | 段和 {phase.TotalMs:F2} ms");
            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-modes", StringComparison.Ordinal) && streamPath is not null)
        {
            // 头分区模式对拍：把生产解码器解出的 (skip, ymode, uvmode, B_PRED 子模式) 写成 JSON，
            // 与 tmp/vp8_oracle.py --modes 的独立结果逐宏块比对。
            // 此前只对拍过 token 分区的位消耗，头分区的模式值从未被独立实现验证。
            var webp = File.ReadAllBytes(streamPath);
            var coeffLimit = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_COEFF_LIMIT"), out var limitValue) ? limitValue : 0;
            var (width, height) = ImgCs.ImageCodec.TryReadInfo(webp, out var info, out _, DecodeOptions.Default)
                ? (info.Width, info.Height)
                : (1920, 1080);
            var destination = new byte[width * height * 4];

            var forcedMb = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_FORCE_MODE_MB"), out var forcedMbValue) ? forcedMbValue : -1;
            var forcedMode = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_FORCE_MODE"), out var forcedModeValue) ? forcedModeValue : 0;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ForcedYModeMb = forcedMb;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ForcedYMode = forcedMode;
            var reconMb = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_RECON_MB"), out var reconValue) ? reconValue : -1;
            if (reconMb >= 0) ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeReconMbs = [reconMb];
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeSnapshotReady = false;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeCoeffLimit = coeffLimit;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
            ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var decodeError, DecodeOptions.Default);
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeCoeffLimit = 0;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeReconMbs = null;

            if (!ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeSnapshotReady)
            {
                Console.WriteLine($"快照未就绪（err={decodeError}）");
                return 1;
            }

            var modes = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbModes;
            var subs = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbSubModes;
            var cols = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbColumns;
            var json = new System.Text.StringBuilder();
            json.Append("{\"cols\":").Append(cols).Append(",\"rows\":[");
            for (var i = 0; i < modes.Length; i++)
            {
                if (i > 0) json.Append(',');
                var sub = subs.Length > i ? subs[i] : [];
                json.Append("{\"mb\":").Append(i)
                    .Append(",\"yMode\":").Append(modes[i].YMode)
                    .Append(",\"uvMode\":").Append(modes[i].UvMode)
                    .Append(",\"skip\":").Append(modes[i].Skip ? "true" : "false")
                    .Append(",\"reads\":").Append(i < ImgCs.Codecs.Webp.Vp8.Vp8Decoder.MbBitsLog.Count ? ImgCs.Codecs.Webp.Vp8.Vp8Decoder.MbBitsLog[i].Bits : 0)
                    .Append(",\"q\":").Append(i < ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbQuantizers.Count ? ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbQuantizers[i].Q : 0)
                    .Append(",\"seg\":").Append(i < ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbQuantizers.Count ? ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbQuantizers[i].Seg : 0)
                    .Append(",\"subModes\":[");
                for (var k = 0; k < sub.Length; k++)
                {
                    if (k > 0) json.Append(',');
                    json.Append(sub[k]);
                }

                json.Append(']');
                if (coeffLimit > 0 && i < ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbCoeffs.Count)
                {
                    json.Append(",\"coeffs\":[");
                    var blocksOfMb = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbCoeffs[i];
                    for (var b = 0; b < blocksOfMb.Count; b++)
                    {
                        if (b > 0) json.Append(',');
                        json.Append('[');
                        var values = blocksOfMb[b];
                        for (var k = 0; k < values.Length; k++)
                        {
                            if (k > 0) json.Append(',');
                            json.Append(values[k]);
                        }

                        json.Append(']');
                    }

                    json.Append(']');
                }

                json.Append('}');
            }

            json.Append("]}");
            File.WriteAllText("tmp/vp8-prod-modes.json", json.ToString());
            var yDist = modes.GroupBy(m => m.YMode).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}");
            var uvDist = modes.GroupBy(m => m.UvMode).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}");
            Console.WriteLine($"已导出 {modes.Length} 个宏块（{width}x{height}, cols={cols}, err={decodeError}）");
            Console.WriteLine($"y_mode 分布：{string.Join(", ", yDist)}");
            Console.WriteLine($"uv_mode 分布：{string.Join(", ", uvDist)}");
            if (reconMb >= 0 && ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeRecon.TryGetValue(reconMb, out var recon))
            {
                Console.WriteLine($"mb {reconMb} 模式 y={modes[reconMb].YMode} uv={modes[reconMb].UvMode} q={ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbQuantizers[reconMb].Q}");
                Console.WriteLine($"  above(17) = {string.Join(",", recon.Above)}");
                Console.WriteLine($"  left(17)  = {string.Join(",", recon.Left)}");
                Console.WriteLine($"  WHT(16)   = {string.Join(",", recon.Wht)}");
                var row0 = new int[16];
                for (var c = 0; c < 16; c++) row0[c] = recon.Pred16[c];
                Console.WriteLine($"  pred row0 = {string.Join(",", row0)}");
                var row1 = new int[16];
                for (var c = 0; c < 16; c++) row1[c] = recon.Pred16[16 + c];
                Console.WriteLine($"  pred row1 = {string.Join(",", row1)}");
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-token", StringComparison.Ordinal))
        {
            // token 分区消费对账（缺陷诊断入口）：已消费位数 vs 声明长度。
            // 正常流应接近用满；未用满说明系数解码提前 EOB（WebP 有损大图缺陷的度量手段）。
            foreach (var size in new[] { 512, 1920 })
            {
                var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, size, size, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, size, size);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
                var webp = stream.ToArray();

                var destination = new byte[size * size * 4];
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, size * 4, out _, out var decodeError, DecodeOptions.Default);
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;

                // 容器结构：确认 VP8 载荷长度与是否带 ALPH（分区长度虚高的常见来源）
                ImgCs.Codecs.Webp.WebpContainer.TryParse(webp, out var container, out _);
                Console.WriteLine($"   容器: lossless={container.HasLossless} lossy={container.LossyLength} alpha={container.AlphaLength} 文件={webp.Length}");

                var headerUsage = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.HeaderUsage;
                Console.WriteLine($"{size}x{size} bytes={webp.Length} err={decodeError}");
                Console.WriteLine($"   头分区（帧头 + 全部宏块头）: {headerUsage.ConsumedBits} / {headerUsage.LengthBits} bits | 差 {headerUsage.LengthBits - headerUsage.ConsumedBits}");
                foreach (var usage in ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PartitionUsage)
                {
                    var pct = usage.LengthBits > 0 ? 100.0 * usage.ConsumedBits / usage.LengthBits : 0;
                    Console.WriteLine($"   token 分区 {usage.Partition}: {usage.ConsumedBits} / {usage.LengthBits} bits（{pct:F1}%）| 差 {usage.LengthBits - usage.ConsumedBits} | failed={usage.Failed}");
                }

                // 逐块对账：第 0 行与第 1 行的前 3 个宏块，Y2 / Y×16 / U×4 / V×4 各自消费位数
                var cols = size / 16;
                var blockLog = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.BlockBitLog;
                foreach (var mb in new[] { 0, 1, 2, cols, cols + 1, cols + 2 })
                {
                    var entries = blockLog.Where(e => e.Mb == mb).ToList();
                    if (entries.Count == 0) continue;
                    var y2 = entries.Where(e => e.Kind == 0).Sum(e => e.Bits);
                    var y = entries.Where(e => e.Kind is >= 1 and <= 16).Sum(e => e.Bits);
                    var u = entries.Where(e => e.Kind is >= 17 and <= 20).Sum(e => e.Bits);
                    var v = entries.Where(e => e.Kind is >= 21 and <= 24).Sum(e => e.Bits);
                    Console.WriteLine($"   mb {mb,5}（行 {mb / cols} 列 {mb % cols}）: Y2 {y2,4} | Y×16 {y,5} | U×4 {u,4} | V×4 {v,4}");
                }
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-psnr", StringComparison.Ordinal))
        {
            // WebP 有损解码的画质回归入口：本库解码 vs 参照解码（黑盒，compliance CR-07 允许位置）。
            // 2026-11-22 已修复：Gradient 曾因 B_PRED skip 误清 Y2 上下文掉到 9.01 dB，修复后 46.12 dB（历史见 .ai/perf-ledger.md）。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in Enum.GetValues<TestCorpusProfile>())
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
                var webp = stream.ToArray();

                var ours = new byte[width * height * 4];
                if (!ImgCs.ImageCodec.TryDecodeInto(webp, ours, width * 4, out _, out var decodeError, DecodeOptions.Default))
                {
                    Console.WriteLine($"{profile,-14} 解码失败 {decodeError}");
                    continue;
                }

                using var refImage = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(new MemoryStream(webp));
                var reference = new byte[width * height * 4];
                refImage.CopyPixelDataTo(reference);

                var summary = ImgCs.TestKit.Oracle.Compare(reference, ours);
                var pass = summary.Psnr >= 38.0 && summary.MaxAbsoluteError <= 10;
                Console.WriteLine($"{profile,-14} bytes {webp.Length,8} | PSNR {summary.Psnr,6:F2} dB | maxErr {summary.MaxAbsoluteError,3} | {(pass ? "达标" : "不达标")}");

                // 导出流与两侧解码结果，供 libwebp 交叉验证（P0 缺陷定位）
                if (profile == TestCorpusProfile.Gradient && width == 1920)
                {
                    Directory.CreateDirectory("tmp");
                    File.WriteAllBytes(Path.Combine("tmp", "grad-imagesharp.webp"), webp);
                    File.WriteAllBytes(Path.Combine("tmp", "grad-ours.raw"), ours);
                    File.WriteAllBytes(Path.Combine("tmp", "grad-source.raw"), rgba.ToArray());
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                    ImgCs.ImageCodec.TryDecodeInto(webp, new byte[width * height * 4], width * 4, out _, out _, DecodeOptions.Default);
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;
                    if (ImgCs.Codecs.Webp.Vp8.Vp8Decoder.DumpY is { } yPlane)
                    {
                        File.WriteAllBytes(Path.Combine("tmp", "grad-ours-y.raw"), yPlane);
                    }
                }
            }

            return 0;
        }

        if (string.Equals(kernel, "tiff-predictor-ab", StringComparison.Ordinal))
        {
            // TIFF 编码开 Predictor=2（水平差分）的预期收益：先差分再 zlib。
            // 解码侧已支持 Predictor 1/2（format-scope 第 29 行），编码侧当前未启用（第 46 行只写无压缩与 Deflate）。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.PhotoLike, TestCorpusProfile.Gradient, TestCorpusProfile.UiLowEntropy, TestCorpusProfile.TextLike, TestCorpusProfile.WhiteNoise })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var rgb = new byte[width * height * 3];
                ImgCs.Core.Pixels.PixelOps.RgbaToRgb(rgba, width * 4, rgb, width * 3, width, height);

                var plainMs = CaseRunner.MeasureKernel(new ActionKernelCase("tiff.pred.plain", () =>
                {
                    ImgCs.Core.ZlibCompressor.Compress(rgb, out _);
                }), warmup: 2, iterations: 5);
                var plain = ImgCs.Core.ZlibCompressor.Compress(rgb, out var plainLength);

                var predicted = (byte[])rgb.Clone();
                var predictWatch = System.Diagnostics.Stopwatch.StartNew();
                for (var y = 0; y < height; y++)
                {
                    var row = y * width * 3;
                    for (var x = width - 1; x >= 1; x--)
                    {
                        var i = row + x * 3;
                        var p = i - 3;
                        predicted[i] -= predicted[p];
                        predicted[i + 1] -= predicted[p + 1];
                        predicted[i + 2] -= predicted[p + 2];
                    }
                }

                predictWatch.Stop();
                var predMs = CaseRunner.MeasureKernel(new ActionKernelCase("tiff.pred.diff", () =>
                {
                    ImgCs.Core.ZlibCompressor.Compress(predicted, out _);
                }), warmup: 2, iterations: 5);
                var packedPredicted = ImgCs.Core.ZlibCompressor.Compress(predicted, out var predictedLength);

                Console.WriteLine(
                    $"tiff.predictor {profile,-13} 现状 {plainMs,6:F2} ms / {plainLength,8} B | " +
                    $"差分+zlib {predMs,6:F2} ms / {predictedLength,8} B | 体积 {(double)predictedLength / plainLength:F3}x " +
                    $"| 差分本身开销 {predictWatch.Elapsed.TotalMilliseconds:F2} ms");
            }

            return 0;
        }

        if (string.Equals(kernel, "tiff-enc-size", StringComparison.Ordinal))
        {
            // 核对 TIFF-deflate 编码的产物构成：压缩产物长度 对 最终 bytesWritten。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.PhotoLike, TestCorpusProfile.UiLowEntropy, TestCorpusProfile.WhiteNoise })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Tiff);
                var buffer = new byte[bound];
                var options = new ImgCs.TiffEncodeOptions { Compression = ImgCs.TiffCompression.Deflate };
                ImgCs.ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, options, buffer, out var written, out var error);

                // 直接压同一份 RGB 原始流，对比压缩产物长度
                var rgb = new byte[width * height * 3];
                ImgCs.Core.Pixels.PixelOps.RgbaToRgb(rgba, width * 4, rgb, width * 3, width, height);
                var packed = ImgCs.Core.ZlibCompressor.Compress(rgb, out var packedLength);

                Console.WriteLine($"tiff.enc.size {profile,-13} 原始 RGB {rgb.Length,8} B | deflate 产物 {packedLength,8} B | TIFF bytesWritten {written,8} B | 比值 {(double)packedLength / rgb.Length:F3} | err={error}");
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-ll-oracle", StringComparison.Ordinal))
        {
            // WebP 无损解码三方核对：本库 / 项目A（只解码 对 访问全部像素）/ 产物逐字节对拍
            return WebpLosslessOracleProbe.Run(streamPath ?? Path.Combine("bench", "corpus", "streams", "WebP"));
        }

        if (string.Equals(kernel, "webp-pred-ab", StringComparison.Ordinal))
        {
            // 仓库流（对照侧编码，判定口径）的 WebP 无损段归因：热态全链 + 段计时 + 分配。
            const int width = 1920;
            const int height = 1080;
            var dir = streamPath ?? Path.Combine("bench", "corpus", "streams", "WebP");
            foreach (var file in Directory.GetFiles(dir, "WebP-lossless-*-1920x1080.bin").OrderBy(x => x))
            {
                var stream = File.ReadAllBytes(file);
                var destination = new byte[width * height * 4];
                var hot = CaseRunner.MeasureKernel(new ActionKernelCase("webp-ll-repo", () =>
                {
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
                }), warmup: 3, iterations: 11);

                ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = true;
                Array.Clear(ImgCs.Codecs.Webp.Vp8lDecoder.PredictModeHistogram);
                ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.LastColorTransformMs = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.LastSubtractGreenMs = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.LastOtherTransformMs = 0;
                ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts = default;
                ImgCs.Codecs.Webp.Vp8lDecoder.CopyShape = default;
                var before = GC.GetAllocatedBytesForCurrentThread();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
                watch.Stop();
                var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                var phases = ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs;
                var pred = ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs;
                var green = ImgCs.Codecs.Webp.Vp8lDecoder.LastSubtractGreenMs;
                var color = ImgCs.Codecs.Webp.Vp8lDecoder.LastColorTransformMs;
                var other = ImgCs.Codecs.Webp.Vp8lDecoder.LastOtherTransformMs;
                var symbols = ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts;
                var copy = ImgCs.Codecs.Webp.Vp8lDecoder.CopyShape;
                var dims = ImgCs.Codecs.Webp.Vp8lDecoder.LastDims;
                var modeHist = ImgCs.Codecs.Webp.Vp8lDecoder.PredictModeHistogram;
                var modeText = string.Join("/", Enumerable.Range(0, 14)
                    .Select(i => (Mode: i, Count: modeHist[1 + i]))
                    .Where(x => x.Count > 0)
                    .Select(x => $"m{x.Mode}:{x.Count}"));
                ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = false;
                var traced = watch.Elapsed.TotalMilliseconds;
                Console.WriteLine(
                    $"webp.ll.repo {Path.GetFileName(file),-44} 流 {stream.Length,8} | 热态 {hot,7:F2} | 单次 {traced,6:F2}"
                    + $" | 工作区 {dims.WorkWidth}x{dims.WorkHeight}({dims.WorkWidth * dims.WorkHeight / 1000}K px) | mode {modeText}"
                    + $" | 熵+拷贝 {phases.EntropyMs,7:F2} | 逆变换 {phases.InverseMs,6:F2}（预测 {pred:F2} / 减绿 {green:F2} / 色彩 {color:F2} / 其余 {other:F2}）"
                    + $" | 符号 {(long)symbols.Green + symbols.OtherComponents} 复制 {copy.CopyOps} | 分配 {allocated}");
            }

            return 0;
        }

        if (string.Equals(kernel, "jpeg-fdct-ab", StringComparison.Ordinal))
        {
            // 生产 FDCT 两态：AAN 8 列并行 对 矩阵法（真实调用链、真实量化表）
            return JpegFdctAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-fdct-fuse-ab", StringComparison.Ordinal))
        {
            // FDCT「两趟全展开 + 消 scratch 中转」对现实现（/goal 2026-11-30）
            return JpegFdctFuseAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "gif-lzw-split", StringComparison.Ordinal) && streamPath is not null)
        {
            // GIF LZW 段子拆分（位读取 / 链回溯 / 写出 / 字典与分支），生产开关门控
            return GifLzwSplitProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "gif-dec", StringComparison.Ordinal) && streamPath is not null)
        {
            // GIF 解码段归因：LZW 对 其余（解析 + 调色板展开 + 行写出）。热态 24 轮取末 6 轮中位。
            const int width = 1920;
            const int height = 1080;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * height * 4];
            for (var i = 0; i < 3; i++) ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);

            var totals = new List<double>();
            var lzws = new List<double>();
            var expands = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                ImgCs.Codecs.Gif.LzwDecoder.ProfileLzw = true;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out var err, DecodeOptions.Default)) { Console.WriteLine($"解码失败：{err}"); return 1; }
                watch.Stop();
                ImgCs.Codecs.Gif.LzwDecoder.ProfileLzw = false;
                if (round >= 18)
                {
                    totals.Add(watch.Elapsed.TotalMilliseconds);
                    lzws.Add(ImgCs.Codecs.Gif.LzwDecoder.LastLzwMs);
                    expands.Add(ImgCs.Codecs.Gif.LzwDecoder.LastExpandMs);
                }
            }

            static double Median(List<double> xs) { xs.Sort(); return xs[xs.Count / 2]; }
            var total = Median(totals);
            var lzw = Median(lzws);
            var expand = Median(expands);
            Console.WriteLine(
                $"gif.dec {Path.GetFileName(streamPath),-36} 总 {total,6:F2} ms | LZW {lzw,6:F2}（{lzw * 100 / total,4:F1}%）| 展开 {expand,5:F2}（{expand * 100 / total,3:F0}%）| 其余 {total - lzw - expand,5:F2} ms");
            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-dec", StringComparison.Ordinal))
        {
            // VP8 有损解码段归因：宏块头 / 系数解码与逆变换 / 重建（含帧内预测与环路滤波）/ YUV 输出。
            // 本库不做有损编码（D-07），流由对照编码器黑盒产生（compliance CR-07 允许位置）。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in Enum.GetValues<TestCorpusProfile>())
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
                var webp = stream.ToArray();

                var destination = new byte[width * height * 4];
                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"webp-lossy-dec.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _, DecodeOptions.Default);
                }), warmup: 3, iterations: 11);
                // 段内归因单独跑一次（PhaseTrace 会引入计时开销，不能混进热态测量）。
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var decodeError, DecodeOptions.Default);
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;
                var phases = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.LastPhaseMs;
                var breakdown = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ReconstructBreakdown;
                Console.WriteLine(
                    $"{profile,-14} bytes {webp.Length,8} | 热态 {hot,7:F2} | 头 {phases.HeaderMs,6:F2} | 系数 {phases.CoeffMs,7:F2} | 重建 {phases.ReconstructMs,7:F2}（预测 {breakdown.PredictMs,6:F2} / 变换 {breakdown.TransformMs,6:F2}） | 输出 {phases.EmitMs,6:F2} ms | err={decodeError}");
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-stat", StringComparison.Ordinal))
        {
            foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike, TestCorpusProfile.TextLike })
            {
                var rgba = TestCorpus.Build(profile, 1920, 1080, 0xBEEF);
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(1920, 1080, ImgCs.ImageFormat.Webp);
                var encoded = new byte[bound];
                ImgCs.ImageCodec.TryEncodeWebp(rgba, 1920, 1080, 1920 * 4, encoded, out var written, out _);
                var st = ImgCs.Codecs.Webp.Vp8lEncoder.LastStats;
                // 第二遍残差归因（插桩跑一次，不计入热态）
                ImgCs.Codecs.Webp.Vp8lEncoder.ProfileResidual = true;
                ImgCs.Codecs.Webp.Vp8lEncoder.LastResidualMs = 0;
                Array.Clear(ImgCs.Codecs.Webp.Vp8lEncoder.BestModeHist);
                ImgCs.Codecs.Webp.Vp8lEncoder.ProfilePhase = true;
                ImgCs.Codecs.Webp.Vp8lEncoder.LastPhaseSplit = default;
                ImgCs.ImageCodec.TryEncodeWebp(rgba, 1920, 1080, 1920 * 4, encoded, out _, out _);
                ImgCs.Codecs.Webp.Vp8lEncoder.ProfileResidual = false;
                ImgCs.Codecs.Webp.Vp8lEncoder.ProfilePhase = false;
                var hist = ImgCs.Codecs.Webp.Vp8lEncoder.BestModeHist;
                var histTotal = hist.Sum();
                var winners = histTotal == 0 ? "（走调色板路径）" : $"L {hist[1] * 100.0 / histTotal:F1}% / T {hist[2] * 100.0 / histTotal:F1}% / Avg {hist[7] * 100.0 / histTotal:F1}% / Select {hist[11] * 100.0 / histTotal:F1}%（{histTotal} 块）";
                var phase = ImgCs.Codecs.Webp.Vp8lEncoder.LastPhaseSplit;
                var ic = ImgCs.Codecs.Webp.Vp8lEncoder.LastInstructionCount;
                var phaseSum = phase.SelectMs + phase.MatchMs + phase.BitMs;
                Console.WriteLine($"{profile}: {written} B，字面量 {st.Literals}、距离1 {st.Runs}、距离宽 {st.Widths}、哈希 {st.Hashes}，模式选择 {ImgCs.Codecs.Webp.Vp8lEncoder.LastSelectMs:F1} ms（第二遍残差 {ImgCs.Codecs.Webp.Vp8lEncoder.LastResidualMs:F1} ms）| 获胜模式 {winners}");
                Console.WriteLine($"    三段：模式选择 {phase.SelectMs,6:F1}（{phase.SelectMs * 100 / phaseSum,4:F1}%）| 指令生成 {phase.MatchMs,6:F1}（{phase.MatchMs * 100 / phaseSum,4:F1}%）| 频率码表与位写入 {phase.BitMs,6:F1}（{phase.BitMs * 100 / phaseSum,4:F1}%）| 合计 {phaseSum,6:F1} ms | 末遍指令 {ic.Instructions} 条 / 像素 {ic.Pixels}");
            }

            return 0;
        }

        if (string.Equals(kernel, "jpeg-dec", StringComparison.Ordinal))
        {
            // JPEG dec 段归因：解析 / 熵解码 / 反量化与 IDCT / 行写出（上采样与色彩转换）。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in Enum.GetValues<TestCorpusProfile>())
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85 });
                var jpeg = stream.ToArray();

                var destination = new byte[width * height * 4];
                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"jpeg-dec.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, width * 4, out _, out _, DecodeOptions.Default);
                }), warmup: 3, iterations: 11);
                ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, width * 4, out var info, out var decodeError, DecodeOptions.Default);
                var phases = ImgCs.Codecs.Jpeg.JpegBaselineDecoder.LastPhaseMs;
                Console.WriteLine(
                    $"{profile,-14} bytes {jpeg.Length,8} | 热态 {hot,7:F2} | 解析 {phases.ParseMs,6:F2} | 熵 {phases.EntropyMs,7:F2} | IDCT {phases.TransformMs,7:F2} | 写出 {phases.WriteMs,6:F2} ms | {info.Width}x{info.Height} err={decodeError}");
            }

            return 0;
        }

        if (string.Equals(kernel, "crc32", StringComparison.Ordinal))
        {
            // CRC32 段归因：8.3 MB 全量校验的绝对成本，以及切片 by-16 对逐字节的倍数。
            var sizes = new[] { 1 << 16, 1 << 20, 8299611 };
            foreach (var size in sizes)
            {
                var data = new byte[size];
                new Random(7).NextBytes(data);
                var sliced = CaseRunner.MeasureKernel(new ActionKernelCase($"crc.sliced.{size}", () =>
                {
                    var value = ImgCs.Core.Crc32.Compute(data);
                    if (value == uint.MaxValue) Console.WriteLine("巧合");
                }), warmup: 3, iterations: 21);
                var bytewise = CaseRunner.MeasureKernel(new ActionKernelCase($"crc.bytewise.{size}", () =>
                {
                    var value = ImgCs.Core.Crc32.ComputeBytewise(data);
                    if (value == uint.MaxValue) Console.WriteLine("巧合");
                }), warmup: 3, iterations: 21);
                Console.WriteLine($"crc32 {size,9} B | 切片by16 {sliced,7:F3} ms | 逐字节 {bytewise,8:F3} ms | {bytewise / sliced:F2}x | {size / (sliced * 1e6):F2} GB/s");
            }

            return 0;
        }

        if (string.Equals(kernel, "imaging-dualform", StringComparison.Ordinal))
        {
            // Imaging 双形态模板化可行性：手写快路径 vs 泛型特化 vs 通用运行时布局。
            return ImagingDualFormProbe.Run();
        }

        if (string.Equals(kernel, "png-dec", StringComparison.Ordinal))
        {
            // PNG dec 段归因（ADR-006 三条启动条件的取证入口）：解析与 CRC / inflate / 反滤波，
            // 并给出参照编码器产流的滤波类型分布——它决定反滤波段能否向量化。
            // 参数 `--kernel png-dec <流路径>` 时只测该流，且预热 3 次后取 5 次中位（冷态会混入 JIT，比例失真）。
            const int width = 1920;
            const int height = 1080;
            var sources = new List<(string Name, byte[] Stream)>();
            if (streamPath is not null)
            {
                sources.Add((Path.GetFileName(streamPath), File.ReadAllBytes(streamPath)));
            }
            else
            {
                foreach (var profile in Enum.GetValues<TestCorpusProfile>())
                {
                    var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                    using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                    using var stream = new MemoryStream();
                    image.Save(stream, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
                    sources.Add((profile.ToString(), stream.ToArray()));
                }
            }

            var destination = new byte[width * height * 4];
            foreach (var source in sources)
            {
                var warm = streamPath is not null;
                var roundTrace = new List<string>();
                var parseSamples = new List<double>();
                var inflateSamples = new List<double>();
                var unfilterSamples = new List<double>();
                var totalSamples = new List<double>();
                var rounds = warm ? 24 : 1;
                var histogram = string.Empty;
                var decodeError = ImgCs.DecodeError.None;
                var expandMs = 0.0;
                var passes = string.Empty;
                var passRounds = new List<double[]>();
                for (var round = 0; round < rounds; round++)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(source.Stream, destination, width * 4, out _, out decodeError, DecodeOptions.Default);
                    watch.Stop();
                    var phases = ImgCs.Codecs.Png.PngDecoder.LastPhaseMs;
                    histogram = string.Join('/', ImgCs.Codecs.Png.PngDecoder.FilterHistogram);
                    if (round >= rounds - 6 || !warm)
                    {
                        expandMs = ImgCs.Codecs.Png.PngDecoder.LastExpandMs;
                        passRounds.Add((double[])ImgCs.Codecs.Png.PngDecoder.LastPassUnfilterMs.Clone());
                    }
                    if (warm)
                    {
                        roundTrace.Add($"{round}:{phases.ParseMs:F2}/{phases.UnfilterMs:F1}/{watch.Elapsed.TotalMilliseconds:F1}");
                    }

                    if (round >= rounds - 6 || !warm)
                    {
                        parseSamples.Add(phases.ParseMs);
                        inflateSamples.Add(phases.InflateMs);
                        unfilterSamples.Add(phases.UnfilterMs);
                        totalSamples.Add(watch.Elapsed.TotalMilliseconds);
                    }
                }

                static double Med(List<double> values)
                {
                    values.Sort();
                    return values[values.Count / 2];
                }

                // pass 计时与总耗时必须在同一轮，否则两者来自不同热态，不能相减。
                var medianTotal = totalSamples[totalSamples.Count / 2];
                var medianIndex = totalSamples.IndexOf(medianTotal);
                if (passRounds.Count > medianIndex)
                {
                    passes = string.Join('/', passRounds[medianIndex].Select(v => v.ToString("F1")));
                }

                Console.WriteLine(
                    $"{source.Name,-46} {source.Stream.Length,8}B | 总 {Med(totalSamples),6:F2} | 解析 {Med(parseSamples),5:F2}（CRC {ImgCs.Codecs.Png.PngParser.LastCrcMs,5:F2}/{ImgCs.Codecs.Png.PngParser.LastCrcBytes}B） | inflate {Med(inflateSamples),5:F2} | 反滤波 {Med(unfilterSamples),5:F2}（展开 {expandMs:F2}） | 其余 {Med(totalSamples) - Med(parseSamples) - Med(inflateSamples) - Med(unfilterSamples),5:F2} | pass {passes} | 滤波 0:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[0]} 1:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[1]} 2:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[2]} 3:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[3]} 4:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[4]} | expand {expandMs:F2} ms");
                if (roundTrace.Count > 0) Console.WriteLine($"  逐轮（轮:解析/反滤波/总 ms）  {string.Join("  ", roundTrace)}");
            }

            return 0;
        }

        if (string.Equals(kernel, "png-size", StringComparison.Ordinal))
        {
            // PNG enc 体积差距取证（R6：同批 1.189×）：五语料两侧产物字节 + IHDR 色彩形态对照，
            // 区分「形态差」（colorType 不同）与「压缩差」（同形态仍超）两类来源。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.TextLike, TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike, TestCorpusProfile.Gradient, TestCorpusProfile.WhiteNoise })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png);
                var ours = new byte[bound];
                ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, ours, out var ourLen, out _);

                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
                var refBytes = stream.ToArray();

                Console.WriteLine($"{profile,-14} ours {ourLen,9} B（{PngIhdr(ours)}） | ref {refBytes.Length,9} B（{PngIhdr(refBytes)}） | 比 {ourLen / (double)refBytes.Length:F3}× | 段耗时 扫描 {ImgCs.Codecs.Png.PngCodec.LastPhaseMs.ScanMs:F1} / 滤波 {ImgCs.Codecs.Png.PngCodec.LastPhaseMs.FilterMs:F1} / 压缩 {ImgCs.Codecs.Png.PngCodec.LastPhaseMs.CompressMs:F1} ms");
            }

            return 0;

            static string PngIhdr(byte[] png)
            {
                if (png.Length < 34 || png[12] != 'I') return "?";
                var bitDepth = png[24];
                var colorType = png[25];
                var interlace = png[28];
                return $"colorType={colorType} bitDepth={bitDepth} interlace={interlace}";
            }
        }

        if (string.Equals(kernel, "webp-groups", StringComparison.Ordinal))
        {
            // 多前缀组收益探针：对每个形态比较「全局字节熵」与「2×2 分块自治熵」，
            // 差值即按区域分组建码表的上限收益（不含表开销）
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.TextLike, TestCorpusProfile.PhotoLike })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var globalEntropy = ByteEntropy(rgba, rgba.Length);
                var blockCost = 0.0;
                for (var by = 0; by < 2; by++)
                {
                    for (var bx = 0; bx < 2; bx++)
                    {
                        var x0 = bx * (width / 2);
                        var x1 = bx == 0 ? width / 2 : width;
                        var y0 = by * (height / 2);
                        var y1 = by == 0 ? height / 2 : height;
                        var blockBytes = (long)(x1 - x0) * (y1 - y0) * 4;
                        blockCost += BlockEntropy(rgba, width, x0, x1, y0, y1) * blockBytes;
                    }
                }

                var globalCost = globalEntropy * rgba.Length;
                Console.WriteLine($"webp-groups {profile}: global={globalCost / 8.0:F0} B blocks={blockCost / 8.0:F0} B gain={(globalCost - blockCost) / globalCost * 100:F1}%");
            }

            return 0;
        }

        if (string.Equals(kernel, "jpeg-category", StringComparison.Ordinal))
        {
            // 典型 JPEG 量化后系数分布：1M 次类别计算
            const int sampleCount = 4096;
            var samples = new int[sampleCount];
            var random = new Random(37);
            for (var i = 0; i < sampleCount; i++) samples[i] = random.Next(-1023, 1024);

            var categorySum = 0;
            var loop = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.category.loop", () =>
            {
                var sum = 0;
                for (var i = 0; i < 1_000_000; i++) sum += ImgCs.Codecs.Jpeg.Kernels.EntropyCategory.Loop(samples[i & (sampleCount - 1)]);
                categorySum = sum;
            }));
            var log2 = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.category.log2", () =>
            {
                var sum = 0;
                for (var i = 0; i < 1_000_000; i++) sum += ImgCs.Codecs.Jpeg.Kernels.EntropyCategory.Log2(samples[i & (sampleCount - 1)]);
                categorySum = sum;
            }));
            var categorySpeedup = loop / log2;
            Console.WriteLine($"jpeg.category loop={loop:F4} ms log2={log2:F4} ms speedup={categorySpeedup:F2}x sum={categorySum}");
            Console.WriteLine(categorySpeedup >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return categorySpeedup >= 1.3 ? 0 : 1;
        }

        if (string.Equals(kernel, "jpeg-bits", StringComparison.Ordinal))
        {
            // 8 MB 全零熵数据（无 0xFF 填充），每轮读 9 位：位读取器吞吐回归入口
            var entropy = new byte[1 << 23];
            var bitsRead = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.bits.read", () =>
            {
                var reader = new ImgCs.Core.EntropyBitReader(entropy);
                var total = 0;
                for (var i = 0; i < 1_000_000; i++)
                {
                    if (!reader.TryReadBits(9, out var value)) break;
                    total += value;
                }

                Volatile.Write(ref _sink, total);
            }));
            Console.WriteLine($"jpeg.bits read 1M×9bit {bitsRead:F4} ms");
            return 0;
        }

        if (string.Equals(kernel, "jpeg-huffman", StringComparison.Ordinal))
        {
            // 覆盖全部 9 位前缀的合法表：长度 8 有 128 码、长度 9 有 128 码（Kraft 和 0.75）
            var counts = new byte[16];
            counts[7] = 128;
            counts[8] = 128;
            var symbols = new byte[256];
            for (var i = 0; i < 256; i++) symbols[i] = (byte)i;
            var table = ImgCs.Core.Huffman.JpegHuffmanTable.TryCreate(counts, symbols);
            if (table is null)
            {
                Console.Error.WriteLine("Huffman 表构造失败");
                return ExitSelfCheckFailed;
            }

            var entropy = new byte[1 << 23];
            Array.Fill(entropy, (byte)0x55);
            var currentSum = 0;
            var current = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.huffman.current", () =>
            {
                var reader = new ImgCs.Core.EntropyBitReader(entropy);
                var sum = 0;
                for (var i = 0; i < 1_000_000; i++)
                {
                    if (!table.TryDecode(ref reader, out var symbol)) break;
                    sum += symbol;
                }

                currentSum = sum;
            }));
            Console.WriteLine($"jpeg.huffman 1M symbols {current:F4} ms sums={currentSum}（当前 9 位双表快表）");
            return 0;
        }

        if (string.Equals(kernel, "crc-fold", StringComparison.Ordinal))
        {
            // 折叠路径逐值对拍 + 两态性能：短长度覆盖尾部与增量边界。
            var random = new Random(31);
            var lengths = new[] { 1, 2, 3, 4, 7, 15, 16, 17, 31, 32, 33, 63, 64, 65, 100, 255, 1000, 4096, 65536, 8299611 };
            var misses = 0;
            foreach (var length in lengths)
            {
                var data = new byte[length];
                random.NextBytes(data);
                var bytewise = ImgCs.Core.Crc32.ComputeBytewise(data);
                ImgCs.Core.Crc32.FoldEnabled = true;
                var folded = ImgCs.Core.Crc32.Compute(data);
                ImgCs.Core.Crc32.FoldEnabled = false;
                var table = ImgCs.Core.Crc32.Compute(data);
                ImgCs.Core.Crc32.FoldEnabled = true;
                if (folded != bytewise)
                {
                    misses++;
                    Console.WriteLine($"  长度 {length,8}: 折叠 0x{folded:X8} 逐字节 0x{bytewise:X8} 表法 0x{table:X8}");
                }
            }

            // 增量一致性：同一份数据切成随机段
            {
                var data = new byte[8192];
                random.NextBytes(data);
                var expected = ImgCs.Core.Crc32.ComputeBytewise(data);
                var accumulator = 0xFFFFFFFFu;
                var offset = 0;
                while (offset < data.Length)
                {
                    var chunk = Math.Min(random.Next(1, 700), data.Length - offset);
                    accumulator = ImgCs.Core.Crc32.Update(accumulator, data.AsSpan(offset, chunk));
                    offset += chunk;
                }

                var incremental = ~accumulator;
                if (incremental != expected)
                {
                    misses++;
                    Console.WriteLine($"  增量：{incremental:X8} != {expected:X8}");
                }
            }

            const int size = 8299611;
            var payload = new byte[size];
            random.NextBytes(payload);
            var foldedMs = CaseRunner.MeasureKernel(new ActionKernelCase("crc.fold", () =>
            {
                if (ImgCs.Core.Crc32.Compute(payload) == uint.MaxValue) Console.WriteLine("巧合");
            }), warmup: 3, iterations: 21);
            ImgCs.Core.Crc32.FoldEnabled = false;
            var tableMs = CaseRunner.MeasureKernel(new ActionKernelCase("crc.table", () =>
            {
                if (ImgCs.Core.Crc32.Compute(payload) == uint.MaxValue) Console.WriteLine("巧合");
            }), warmup: 3, iterations: 21);
            ImgCs.Core.Crc32.FoldEnabled = true;
            Console.WriteLine($"crc.fold {foldedMs:F3} ms ({size / (foldedMs * 1e6):F2} GB/s) | 表法 {tableMs:F3} ms ({size / (tableMs * 1e6):F2} GB/s) | {tableMs / foldedMs:F2}x | 对拍失配 {misses} 处");
            return misses == 0 ? 0 : 1;
        }

        Console.Error.WriteLine($"未知的内核沙盒：{kernel}（可选：png-dec、idct-vec、png-paeth）");
        return ExitUsage;
    }

    /// <summary>模糊测试（T-M1-11）：对合法样本做随机字节变异，统计迭代数、错误路径与异常。</summary>
    private static int RunFuzz(string[] args)
    {
        var format = args.Length >= 2 ? args[1].ToLowerInvariant() : "jpeg";
        if (!FuzzSeeds.Formats.Contains(format, StringComparer.Ordinal))
        {
            Console.Error.WriteLine($"用法：--fuzz <{string.Join('|', FuzzSeeds.Formats)}> <分钟>");
            return ExitUsage;
        }

        var minutes = args.Length > 2 && double.TryParse(args[2], out var parsed) ? parsed : 1.0;
        byte[] seed;
        int width;
        int height;
        if (format == "jpeg")
        {
            seed = FuzzSeedJpeg.Build(64, 64);
            width = 64;
            height = 64;
        }
        else
        {
            var built = FuzzSeeds.Build(format);
            if (built is null) return ExitUsage;
            (seed, width, height) = built.Value;
        }

        var deadline = DateTime.UtcNow.AddMinutes(minutes);
        var random = new Random(1234567);
        var stride = 128 * 4;
        var destination = new byte[stride * 128];
        var errors = new Dictionary<string, long>(StringComparer.Ordinal);
        long iterations = 0;
        long crashes = 0;
        var started = DateTime.UtcNow;

        while (DateTime.UtcNow < deadline)
        {
            var data = (byte[])seed.Clone();
            var mutations = 1 + random.Next(8);
            for (var i = 0; i < mutations; i++)
            {
                data[random.Next(data.Length)] ^= (byte)(1 << random.Next(8));
            }

            try
            {
                var ok = ImgCs.ImageCodec.TryDecodeInto(data, destination, stride, out _, out var error, DecodeOptions.Default);
                var key = ok ? "success" : error.ToString();
                errors[key] = errors.GetValueOrDefault(key) + 1;
            }
            catch (Exception exception)
            {
                crashes++;
                if (crashes == 1)
                {
                    Directory.CreateDirectory("tmp");
                    File.WriteAllBytes($"tmp/fuzz-{format}-failure.bin", data);
                    Console.Error.WriteLine($"首个崩溃样本已保存：tmp/fuzz-{format}-failure.bin（{exception.GetType().Name}: {exception.Message}）");
                    Console.Error.WriteLine(exception.StackTrace);
                }
            }

            iterations++;
        }

        var elapsed = DateTime.UtcNow - started;
        Console.WriteLine($"fuzz {format} 种子={width}x{height} 迭代={iterations} 时长={elapsed.TotalMinutes:F1} 分钟 路径={string.Join(",", errors.Select(p => $"{p.Key}:{p.Value}"))} 未处理异常={crashes}");
        _ = width;
        _ = height;
        return crashes == 0 ? 0 : 1;
    }
    private static void Usage()
    {
        Console.Error.WriteLine("用法：");
        Console.Error.WriteLine("  --selfcheck <sentinel|timing|corpus|oracle|parallel|all>");
        Console.Error.WriteLine("  --matrix [宽 高] [--all-sizes] [--format <JPEG|PNG|GIF|WebP|BMP|TIFF|TGA|PBM|QOI>] [--from-streams] [--quick] [键名过滤]");
        Console.Error.WriteLine("  --matrix --corpus external [--format <格式>] [--quick]  （真实图观察口径，不进判定）");
        Console.Error.WriteLine("  --kernel png-dec");
        Console.Error.WriteLine("  --kernel imaging-dualform");
        Console.Error.WriteLine("  --kernel parallel-eligibility");
        Console.Error.WriteLine("  --kernel zlib-overhead");
        Console.Error.WriteLine("  --kernel simd-width");
        Console.Error.WriteLine("  --kernel product-hash");
        Console.Error.WriteLine("  --fuzz <jpeg|png|gif|bmp|tga|tiff|qoi|pbm|webp> <分钟>");
        Console.Error.WriteLine("  --profile <格式> <秒>");
        Console.Error.WriteLine("  --bdn [BenchmarkDotNet 过滤参数]（工具链暂不支持 net11，见 perf-budgets 2.1）");
    }
}

