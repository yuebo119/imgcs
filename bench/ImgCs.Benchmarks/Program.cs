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
            var realIdx = Array.IndexOf(args, "--real");
            var realDir = realIdx >= 0 && realIdx + 1 < args.Length ? args[realIdx + 1] : null;
            var posPath = args.Length > 2 && args[2] != "--real" && (realIdx < 0 || 2 != realIdx + 1) ? args[2] : null;
            return RunKernel(args.Length > 1 ? args[1] : "idct", posPath, realDir);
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

            Console.WriteLine(failed == 0 ? "自检四项全部通过" : $"自检失败 {failed} 项");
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

        if (string.Equals(kernel, "simd-width", StringComparison.Ordinal))
        {
            return SimdWidthProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "luma-widen", StringComparison.Ordinal))
        {
            return LumaWidenProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-color-load", StringComparison.Ordinal))
        {
            return JpegColorLoadProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-color-q7", StringComparison.Ordinal))
        {
            return JpegColorQ7Probe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-coef-range", StringComparison.Ordinal))
        {
            return JpegCoefRangeProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "int-vs-long-mul", StringComparison.Ordinal))
        {
            return IntVsLongMulProbe.Run(streamPath);
        }
        if (string.Equals(kernel, "jpeg-fdct-aan", StringComparison.Ordinal))
        {
            return JpegAanFdctProbe.Run(streamPath);
        }
        if (string.Equals(kernel, "jpeg-int-dct", StringComparison.Ordinal))
        {
            return JpegIntDctProbe.Run(streamPath);
        }



        if (string.Equals(kernel, "color16", StringComparison.Ordinal))
        {
            return ColorConvert16Probe.Run(streamPath);
        }

        if (string.Equals(kernel, "fdct-butterfly", StringComparison.Ordinal))
        {
            return FdctButterflyProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "idct-vec", StringComparison.Ordinal))
        {
            return IdctVecProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-sparsity", StringComparison.Ordinal))
        {
            return JpegSparsityProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "sidecheck", StringComparison.Ordinal))
        {
            return SideCheckProbe.Run(streamPath ?? "JPEG");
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

        if (string.Equals(kernel, "png-paeth-shape", StringComparison.Ordinal))
        {
            // 形态对照：同一行重复（分支可被预测器学会）vs 64 行各异（生产形态）。
            // 用来复核 BL-6「掩码更慢」的结论是否只成立于重复行形态。
            var branchReuse = CaseRunner.MeasureKernel(new PngPaethBranchReuseKernel(), warmup: 3, iterations: 21);
            var maskReuse = CaseRunner.MeasureKernel(new PngPaethMaskReuseKernel(), warmup: 3, iterations: 21);
            var branchDistinct = CaseRunner.MeasureKernel(new PngPaethBranchKernel(), warmup: 3, iterations: 21);
            var maskDistinct = CaseRunner.MeasureKernel(new PngPaethTableKernel(), warmup: 3, iterations: 21);
            Console.WriteLine($"重复行: 分支 {branchReuse:F4} / 掩码 {maskReuse:F4} ms = {branchReuse / maskReuse:F2}x");
            Console.WriteLine($"各异行: 分支 {branchDistinct:F4} / 掩码 {maskDistinct:F4} ms = {branchDistinct / maskDistinct:F2}x");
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
                    if (emptied) ImgCs.Core.Memory.BufferPool.ClearPool();
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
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

            ImgCs.Core.Memory.BufferPool.ClearPool();
            var reuse = Median(samplesReuse);
            var clear = Median(samplesClear);
            Console.WriteLine($"{Path.GetFileName(streamPath),-52} 复用池={reuse:F2} ms 清空池={clear:F2} ms 复用/清空={reuse / clear:F3}");
            return 0;
        }

        if (string.Equals(kernel, "png-dec-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // 同进程交替 A/B：adam7 交错 pass 的展开路径，A 逐通道通用写入、B 4 字节散射写入。
            // 跨进程对照会混入整批漂移，故两种形态背靠背交错。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * 1080 * 4];
            var samplesA = new List<double>();
            var samplesB = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                foreach (var enabled in new[] { false, true })
                {
                    ImgCs.Codecs.Png.PngDecoder.RowCastEnabled = enabled;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                    watch.Stop();
                    if (round < 3) continue;
                    (enabled ? samplesB : samplesA).Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            static double Median(List<double> values)
            {
                values.Sort();
                return values[values.Count / 2];
            }

            ImgCs.Codecs.Png.PngDecoder.RowCastEnabled = true;
            var a = Median(samplesA);
            var b = Median(samplesB);
            Console.WriteLine($"png.expand.ab perChannel={a:F2} ms rowCast={b:F2} ms speedup={a / b:F2}x");
            return 0;
        }

        if (string.Equals(kernel, "png-paeth-zero-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // 同进程交替：Paeth 零差值整行复制 对 逐像素 Paeth，24 轮取末 6 轮中位，逐字节校验。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * 1080 * 4];
            var reference = new byte[destination.Length];
            ImgCs.Codecs.Png.Kernels.Unfilter.ZeroRowProbeEnabled = true;
            ImgCs.ImageCodec.TryDecodeInto(stream, reference, width * 4, out _, out _);

            var zeroSamples = new List<double>();
            var paethSamples = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                foreach (var enabled in new[] { true, false })
                {
                    ImgCs.Codecs.Png.Kernels.Unfilter.ZeroRowProbeEnabled = enabled;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                    watch.Stop();
                    if (!destination.AsSpan().SequenceEqual(reference))
                    {
                        Console.WriteLine($"png.paeth.zero.ab 开关={enabled} 时输出与基线不一致");
                        return 1;
                    }

                    if (round >= 18) (enabled ? zeroSamples : paethSamples).Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            ImgCs.Codecs.Png.Kernels.Unfilter.ZeroRowProbeEnabled = true;
            static double Median6(List<double> v)
            {
                v.Sort();
                var m = v.Count / 2;
                return v.Count % 2 == 1 ? v[m] : (v[m - 1] + v[m]) / 2;
            }

            var paethMs = Median6(paethSamples);
            var zeroMs = Median6(zeroSamples);
            Console.WriteLine($"png.paeth.zero.ab {Path.GetFileName(streamPath),-42} 逐像素={paethMs,6:F2} ms 零行复制={zeroMs,6:F2} ms speedup={paethMs / zeroMs:F3}x 逐字节一致=True");
            return 0;
        }

        if (string.Equals(kernel, "tiff-deflate-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // 同进程交替：条带 Deflate 零拷贝 对 先拷进池缓冲再解压，24 轮丢弃前 3 轮取中位。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * 1080 * 4];
            var reference = new byte[destination.Length];
            ImgCs.Codecs.Tiff.TiffDecoder.ZeroCopyDeflate = true;
            ImgCs.ImageCodec.TryDecodeInto(stream, reference, width * 4, out _, out _);

            var zeroCopySamples = new List<double>();
            var copiedSamples = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                foreach (var enabled in new[] { true, false })
                {
                    ImgCs.Codecs.Tiff.TiffDecoder.ZeroCopyDeflate = enabled;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                    watch.Stop();
                    if (!destination.AsSpan().SequenceEqual(reference))
                    {
                        Console.WriteLine($"tiff.deflate.ab 零拷贝={enabled} 时输出与基线不一致");
                        return 1;
                    }

                    if (round < 3) continue;
                    (enabled ? zeroCopySamples : copiedSamples).Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            ImgCs.Codecs.Tiff.TiffDecoder.ZeroCopyDeflate = true;
            static double Median(List<double> values)
            {
                values.Sort();
                return values[values.Count / 2];
            }

            var copied = Median(copiedSamples);
            var zeroCopy = Median(zeroCopySamples);
            Console.WriteLine($"tiff.deflate.ab {Path.GetFileName(streamPath),-42} {stream.Length / 1024.0:F0} KB 拷贝路径={copied,6:F2} ms 零拷贝={zeroCopy,6:F2} ms speedup={copied / zeroCopy:F3}x");
            return 0;
        }

        if (string.Equals(kernel, "png-idat-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // 同进程交替：IDAT 零拷贝 inflate 对 先拼接再解压，24 轮丢弃前 3 轮取中位。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * 1080 * 4];
            var reference = new byte[destination.Length];
            ImgCs.Codecs.Png.PngDecoder.ZeroCopyIdat = true;
            ImgCs.ImageCodec.TryDecodeInto(stream, reference, width * 4, out var info, out _);

            var zeroCopySamples = new List<double>();
            var concatenatedSamples = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                foreach (var enabled in new[] { true, false })
                {
                    ImgCs.Codecs.Png.PngDecoder.ZeroCopyIdat = enabled;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                    watch.Stop();
                    if (!destination.AsSpan().SequenceEqual(reference))
                    {
                        Console.WriteLine($"png.idat.ab 零拷贝={enabled} 时输出与基线不一致");
                        return 1;
                    }

                    if (round < 3) continue;
                    (enabled ? zeroCopySamples : concatenatedSamples).Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            ImgCs.Codecs.Png.PngDecoder.ZeroCopyIdat = true;
            static double Median(List<double> values)
            {
                values.Sort();
                return values[values.Count / 2];
            }

            var concatenated = Median(concatenatedSamples);
            var zeroCopy = Median(zeroCopySamples);
            Console.WriteLine($"png.idat.ab {Path.GetFileName(streamPath),-45} {stream.Length / 1024 / 1024.0:F1} MB 拼接={concatenated,6:F2} ms 零拷贝={zeroCopy,6:F2} ms speedup={concatenated / zeroCopy:F3}x");
            return 0;
        }

        if (string.Equals(kernel, "png-paeth-pipe-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // 同进程交替：PaethMode 0（生产）对候选形态，24 轮丢弃前 3 轮取中位。
            // 候选形态由环境变量 IMGCS_PNG_PAETH_CANDIDATE 指定（5 = 软件流水线，6 = 两级选择树），默认 6。
            // 跨进程矩阵的批间波动（±5%）盖不住这一量级的差异，必须背靠背。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var candidateMode = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_PNG_PAETH_CANDIDATE"), out var cm) ? cm : 6;
            var destination = new byte[width * 1080 * 4];
            var samplesPlain = new List<double>();
            var samplesPiped = new List<double>();
            var reference = new byte[destination.Length];
            ImgCs.Codecs.Png.Kernels.Unfilter.PaethMode = 0;
            ImgCs.ImageCodec.TryDecodeInto(stream, reference, width * 4, out _, out _);
            for (var round = 0; round < 24; round++)
            {
                foreach (var mode in new[] { 0, candidateMode })
                {
                    ImgCs.Codecs.Png.Kernels.Unfilter.PaethMode = mode;
                    Array.Clear(destination);
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                    watch.Stop();
                    if (!destination.AsSpan().SequenceEqual(reference))
                    {
                        Console.WriteLine($"PaethMode={mode} 输出与 mode 0 不一致");
                        return 1;
                    }

                    if (round < 3) continue;
                    (mode == 0 ? samplesPlain : samplesPiped).Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            ImgCs.Codecs.Png.Kernels.Unfilter.PaethMode = 0;
            static double Median(List<double> values)
            {
                values.Sort();
                return values[values.Count / 2];
            }

            var plain = Median(samplesPlain);
            var piped = Median(samplesPiped);
            Console.WriteLine($"png.paeth.pipe {Path.GetFileName(streamPath)} mode0={plain:F2} ms mode{candidateMode}={piped:F2} ms speedup={plain / piped:F2}x 逐字节一致=True");
            return 0;
        }

        if (string.Equals(kernel, "png-chain", StringComparison.Ordinal) && streamPath is not null)
        {
            // 链路分解：完整 / 跳过 CRC / 跳过反滤波 / 两者都跳过，同进程交替取中位。
            // 用「去掉一段后的边际成本」代替分段 Stopwatch，避免后者每行一次的计时开销。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * 1080 * 4];
            var names = new[] { "完整", "跳过 CRC", "跳过反滤波", "两者都跳过" };
            var samples = new[] { new List<double>(), new List<double>(), new List<double>(), new List<double>() };
            for (var round = 0; round < 24; round++)
            {
                for (var variant = 0; variant < 4; variant++)
                {
                    ImgCs.Codecs.Png.PngParser.SkipCrcForProbe = variant is 1 or 3;
                    ImgCs.Codecs.Png.PngDecoder.SkipUnfilterForProbe = variant is 2 or 3;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                    watch.Stop();
                    if (round >= 18) samples[variant].Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            ImgCs.Codecs.Png.PngParser.SkipCrcForProbe = false;
            ImgCs.Codecs.Png.PngDecoder.SkipUnfilterForProbe = false;

            static double Median(List<double> values)
            {
                values.Sort();
                return values[values.Count / 2];
            }

            var full = Median(samples[0]);
            Console.WriteLine($"{Path.GetFileName(streamPath)}");
            for (var variant = 0; variant < 4; variant++)
            {
                var median = Median(samples[variant]);
                var saved = variant == 0 ? 0 : full - median;
                Console.WriteLine($"  {names[variant],-14} {median,7:F2} ms | 边际成本 {saved,6:F2} ms | 占完整 {saved / full * 100,5:F1}%");
            }

            return 0;
        }

        if (string.Equals(kernel, "jpeg-huffman-batch", StringComparison.Ordinal) && streamPath is not null)
        {
            return JpegHuffmanBatchProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-hufflen", StringComparison.Ordinal) && streamPath is not null)
        {
            return JpegHufflenProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-fasttable", StringComparison.Ordinal) && streamPath is not null)
        {
            return JpegFastTableProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-dec-phases", StringComparison.Ordinal) && streamPath is not null)
        {
            return JpegDecodePhasesProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-prog-phases", StringComparison.Ordinal) && streamPath is not null)
        {
            return JpegProgPhasesProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-prog-dequant", StringComparison.Ordinal))
        {
            return JpegProgDequantProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-prog-refine", StringComparison.Ordinal))
        {
            return JpegProgRefineProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-entropy-split", StringComparison.Ordinal) && streamPath is not null)
        {
            // 基线熵段子拆分（清零 / DC / 查表链 / 幅度位 / 其余），生产开关门控
            return JpegEntropySplitProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "vp8-bool-split", StringComparison.Ordinal) && streamPath is not null)
        {
            // 有损布尔熵子拆分（码字 / 幅度位 / 符号位 / 其余），生产开关门控
            return Vp8BoolSplitProbe.Run(streamPath);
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

        if (string.Equals(kernel, "webp-real-profile", StringComparison.Ordinal) && streamPath is not null)
        {
            // 真实图 VP8L 段归因（PNG 编码为无损后跑四段），插桩门控
            return WebpRealProfileProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "webp-m12-prefix-ab", StringComparison.Ordinal))
        {
            // m12 前缀和路径 A/B（24 轮交替末 6 轮中位 + 五语料产物对拍），生产开关门控
            return WebpM12PrefixAbProbe.Run(streamPath);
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

        if (string.Equals(kernel, "jpeg-multisym", StringComparison.Ordinal) && streamPath is not null)
        {
            // 表内预解多符号：2^12 表项直接存「1–2 个符号 + 总位数」，与 BL-40 的两次查表形态不同
            return JpegMultiSymbolProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-table-ab", StringComparison.Ordinal))
        {
            // JPEG 熵解码整链同进程基准（9 位快表 对 11 位两级表），改前后各跑一次比末 6 轮中位
            return JpegTableAbProbe.Run(streamPath ?? Path.Combine("bench", "corpus", "streams", "JPEG"));
        }

        if (string.Equals(kernel, "crc-multistream", StringComparison.Ordinal))
        {
            return CrcMultistreamProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "png-paeth-adam7", StringComparison.Ordinal))
        {
            return PngPaethAdam7Probe.Run();
        }

        if (string.Equals(kernel, "png-paeth-simd", StringComparison.Ordinal) && streamPath is not null)
        {
            return PngPaethSimdProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "png-filter-oracle", StringComparison.Ordinal))
        {
            return PngFilterOracleProbe.Run();
        }

        if (string.Equals(kernel, "png-crc-oracle", StringComparison.Ordinal) && streamPath is not null)
        {
            return PngCrcOracleProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "png-paeth-modes", StringComparison.Ordinal) && streamPath is not null)
        {
            // 生产流形态的 Paeth 四形态同进程交替：0 表+掩码（现状）、1 无表位运算、
            // 2 4 路展开+表、3 4 路展开+无表。产物必须逐字节一致。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * 1080 * 4];
            var reference = new byte[width * 1080 * 4];
            var names = new[] { "SIMD(新默认)", "表+掩码(旧)", "无表位运算", "4路展开+表", "4路展开+无表" };
            var samples = new[] { new List<double>(), new List<double>(), new List<double>(), new List<double>(), new List<double>() };
            var mismatch = new int[5];

            ImgCs.Codecs.Png.Kernels.Unfilter.PaethMode = 1;
            ImgCs.ImageCodec.TryDecodeInto(stream, reference, width * 4, out _, out _);

            for (var round = 0; round < 24; round++)
            {
                for (var mode = 0; mode < 5; mode++)
                {
                    ImgCs.Codecs.Png.Kernels.Unfilter.PaethMode = mode;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                    watch.Stop();
                    if (!destination.AsSpan().SequenceEqual(reference)) mismatch[mode]++;
                    if (round >= 18) samples[mode].Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            static double Median(List<double> values)
            {
                values.Sort();
                return values[values.Count / 2];
            }

            var baseline = Median(samples[1]);
            Console.WriteLine($"{Path.GetFileName(streamPath)}");
            for (var mode = 0; mode < 5; mode++)
            {
                var median = Median(samples[mode]);
                Console.WriteLine($"  {names[mode],-16} {median,7:F2} ms | 对旧形态 {baseline / median,5:F2}x | 产物不一致 {mismatch[mode]}/24");
            }

            ImgCs.Codecs.Png.Kernels.Unfilter.PaethMode = 0;
            return 0;
        }

        if (string.Equals(kernel, "png-paeth-ab", StringComparison.Ordinal))
        {
            // 内核级 A/B：64 行各异数据，A 三态分支查表、B 生产掩码混合。
            // 生产形态（1080 行真实流，同进程交替）的对照结果登记在 perf-thresholds §9。
            var branch = CaseRunner.MeasureKernel(new PngPaethBranchKernel(), warmup: 3, iterations: 21);
            var branchless = CaseRunner.MeasureKernel(new PngPaethTableKernel(), warmup: 3, iterations: 21);
            Console.WriteLine($"png.paeth branch={branch:F4} ms branchless={branchless:F4} ms speedup={branch / branchless:F2}x");
            return 0;
        }

        if (string.Equals(kernel, "idct-fast", StringComparison.Ordinal))
        {
            var fastVector256 = CaseRunner.MeasureKernel(new IdctBatchVector256Kernel(), warmup: 3, iterations: 21);
            var fast = CaseRunner.MeasureKernel(new IdctFastKernel(), warmup: 3, iterations: 21);
            var ratio = fastVector256 / fast;
            Console.WriteLine($"jpeg.idct fast vector256={fastVector256:F4} ms fast={fast:F4} ms speedup={ratio:F2}x");
            Console.WriteLine(ratio >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return ratio >= 1.3 ? 0 : 1;
        }

        if (string.Equals(kernel, "fdct", StringComparison.Ordinal))
        {
            var fdctScalar = CaseRunner.MeasureKernel(new FdctKernel(), warmup: 3, iterations: 21);
            var fdctVector = CaseRunner.MeasureKernel(new FdctVector256Kernel(), warmup: 3, iterations: 21);
            var ratio = fdctScalar / fdctVector;
            Console.WriteLine($"jpeg.fdct 32 blocks scalar={fdctScalar:F4} ms vector256={fdctVector:F4} ms speedup={ratio:F2}x");
            Console.WriteLine(ratio >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return ratio >= 1.3 ? 0 : 1;
        }

        if (string.Equals(kernel, "pixelops", StringComparison.Ordinal))
        {
            const int width = 1920;
            const int height = 1080;
            var random = new Random(11);
            var rgba = new byte[width * height * 4];
            random.NextBytes(rgba);
            for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
            var rgb = new byte[width * height * 3];
            var gray = new byte[width * height];
            var bits = new byte[(width / 8) * height];
            new Random(13).NextBytes(bits);

            var toRgbScalar = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.rgba-to-rgb.scalar", () => ImgCs.Core.Pixels.PixelOps.RgbaToRgbScalar(rgba, width * 4, rgb, width * 3, width, height, false)));
            var toRgbSimd = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.rgba-to-rgb.simd", () => ImgCs.Core.Pixels.PixelOps.RgbaToRgbVector128(rgba, width * 4, rgb, width * 3, width, height, false)));
            var fromRgbScalar = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.rgb-to-rgba.scalar", () => ImgCs.Core.Pixels.PixelOps.Rgb24ToRgbaScalar(rgb, width * 3, rgba, width * 4, width, height, false)));
            var fromRgbSimd = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.rgb-to-rgba.simd", () => ImgCs.Core.Pixels.PixelOps.Rgb24ToRgbaVector128(rgb, width * 3, rgba, width * 4, width, height, false)));
            var bitScalar = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.bit-expand.scalar", () => ImgCs.Core.Pixels.PixelOps.Expand1BitToRgbaScalar(bits, width / 8, rgba, width * 4, width, height)));
            var bitSimd = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.bit-expand.simd", () => ImgCs.Core.Pixels.PixelOps.Expand1BitToRgbaVector128(bits, width / 8, rgba, width * 4, width, height)));
            var grayScalar = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.gray-to-rgba.scalar", () => ImgCs.Core.Pixels.PixelOps.GrayToRgbaScalar(gray, width, rgba, width * 4, width, height)));
            var graySimd = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.gray-to-rgba.simd", () => ImgCs.Core.Pixels.PixelOps.GrayToRgbaVector128(gray, width, rgba, width * 4, width, height)));

            // 本机写带宽参照：同一块 8.29 MB 目标的纯填充，用于判断转换内核是否已贴住内存下限
            var fill = CaseRunner.MeasureKernel(new ActionKernelCase("memory.fill", () => rgba.AsSpan().Fill(0x5A)));
            var hasAlpha = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.has-alpha", () => ImgCs.Core.Pixels.PixelOps.HasAlpha(rgba, width * 4, width, height)));
            var hasAlphaScalar = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.has-alpha.scalar", () => ImgCs.Core.Pixels.PixelOps.HasAlphaScalar(rgba, width * 4, width, height)));
            var scanGray = CaseRunner.MeasureKernel(new ActionKernelCase("pixels.scan-gray-alpha", () => ImgCs.Core.Pixels.PixelOps.ScanGrayAndAlpha(rgba, width * 4, width, height)));

            // 端到端路径成本：同一目标缓冲反复解码 PBM 二进制位图，区分内核耗时与门面/框架开销
            // 对照 GC 屏障形态，识别矩阵测量里每迭代前 gen2 回收是否引入伪影
            var header = System.Text.Encoding.ASCII.GetBytes($"P4\n{width} {height}\n");
            var pbm = new byte[header.Length + (width / 8) * height];
            header.CopyTo(pbm);
            var pbmDecode = CaseRunner.MeasureKernel(new ActionKernelCase("decode.pbm", () =>
                ImgCs.ImageCodec.TryDecodeInto(pbm, rgba, width * 4, out _, out _)));
            var pbmDecodeGc = CaseRunner.MeasureKernel(new ActionKernelCase("decode.pbm.gc", () =>
            {
                GcBarrier.Run();
                ImgCs.ImageCodec.TryDecodeInto(pbm, rgba, width * 4, out _, out _);
            }));

            var rgbSpeedup = toRgbScalar / toRgbSimd;
            var fromRgbSpeedup = fromRgbScalar / fromRgbSimd;
            var bitSpeedup = bitScalar / bitSimd;
            var graySpeedup = grayScalar / graySimd;
            Console.WriteLine($"pixels.rgba-to-rgb scalar={toRgbScalar:F4} ms simd={toRgbSimd:F4} ms speedup={rgbSpeedup:F2}x");
            Console.WriteLine($"pixels.rgb-to-rgba scalar={fromRgbScalar:F4} ms simd={fromRgbSimd:F4} ms speedup={fromRgbSpeedup:F2}x");
            Console.WriteLine($"pixels.bit-expand scalar={bitScalar:F4} ms simd={bitSimd:F4} ms speedup={bitSpeedup:F2}x");
            Console.WriteLine($"pixels.gray-to-rgba scalar={grayScalar:F4} ms simd={graySimd:F4} ms speedup={graySpeedup:F2}x");
            Console.WriteLine($"memory.fill 8.29MB {fill:F4} ms（{(width * height * 4) / (fill * 1e6):F1} GB/s 写带宽参照）");
            Console.WriteLine($"decode.pbm 端到端路径 {pbmDecode:F4} ms（内核位展开 {bitSimd:F4} ms，差值为框架开销）");
            Console.WriteLine($"decode.pbm.gc 每迭代前 gen2 回收形态 {pbmDecodeGc:F4} ms（矩阵测量形态）");

            // 编码路径成本：TGA 类型 2（非 RLE）直写，区分内核与框架开销
            var tga = new byte[18 + (width * height * 5) + (height * 6) + 1024];
            var tgaEncode = CaseRunner.MeasureKernel(new ActionKernelCase("encode.tga", () =>
                ImgCs.Codecs.Tga.TgaCodec.TryEncode(rgba, width, height, width * 4, new ImgCs.TgaEncodeOptions { UseRle = false }, tga, out _, out _)));
            Console.WriteLine($"encode.tga 端到端路径 {tgaEncode:F4} ms（内核 rgba-to-bgr {toRgbSimd:F4} ms，alpha 扫描 {hasAlpha:F4} / 标量 {hasAlphaScalar:F4} ms，灰度扫描 {scanGray:F4} ms，hasAlpha={ImgCs.Core.Pixels.PixelOps.HasAlpha(rgba, width * 4, width, height)}）");
            var pass = Math.Min(Math.Min(rgbSpeedup, fromRgbSpeedup), Math.Min(bitSpeedup, graySpeedup)) >= 1.3;
            Console.WriteLine(pass ? "阶段 2 准入：达标（全部 ≥1.3×）" : "阶段 2 准入：未达标（存在 <1.3×）");
            return pass ? 0 : 1;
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

        if (string.Equals(kernel, "jpeg-fdct-quant", StringComparison.Ordinal))
        {
            // 分离 FDCT 与量化：同一批 8×8 块，开关 SkipQuantize 前后对比。
            // 实测结论（2026-11-21）：量化段 <2%（1.291 vs 1.309 ms，差异在噪声内），
            // 故「FDCT+量化 27.22 ms」里几乎全是 FDCT 本身，量化的 SIMD 化没有意义。
            var random = new Random(7);
            var blocks = new List<int[]>();
            for (var i = 0; i < 4096; i++)
            {
                var b = new int[64];
                for (var k = 0; k < 64; k++) b[k] = random.Next(-512, 512);
                blocks.Add(b);
            }

            var quantTable = new byte[64];
            for (var i = 0; i < 64; i++) quantTable[i] = (byte)Math.Clamp(10 + (i % 7) * 5, 1, 255);
            var scratch = new int[64];

            double Measure(bool skip)
            {
                ImgCs.Codecs.Jpeg.Kernels.ForwardDct.SkipQuantize = skip;
                var ms = CaseRunner.MeasureKernel(new ActionKernelCase($"fdct.quant.skip={skip}", () =>
                {
                    foreach (var b in blocks) ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Transform(b, scratch, quantTable);
                }), warmup: 3, iterations: 21);
                ImgCs.Codecs.Jpeg.Kernels.ForwardDct.SkipQuantize = false;
                return ms;
            }

            var int32Both = CaseRunner.MeasureKernel(new ActionKernelCase("fdct.int32both", () =>
            {
                foreach (var b in blocks) ImgCs.Codecs.Jpeg.Kernels.ForwardDct.TransformInt32Both(b, scratch, quantTable);
            }), warmup: 3, iterations: 21);

            var int32Shared = CaseRunner.MeasureKernel(new ActionKernelCase("fdct.int32shared", () =>
            {
                foreach (var b in blocks) ImgCs.Codecs.Jpeg.Kernels.ForwardDct.TransformInt32Shared(b, scratch, quantTable);
            }), warmup: 3, iterations: 21);

            var full0 = Measure(false);
            Console.WriteLine($"fdct 当前 {full0:F3} ms | int32+转置 {int32Both:F3} | int32 无转置 {int32Shared:F3} ms | {full0 / int32Shared:F2}x");

            // 数值一致性：同一批块，两种实现量化后的系数逐项对比
            var maxDiff = 0;
            var diffCount = 0;
            var total = 0;
            foreach (var source in blocks)
            {
                var a = (int[])source.Clone();
                var b = (int[])source.Clone();
                ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Transform(a, scratch, quantTable);
                ImgCs.Codecs.Jpeg.Kernels.ForwardDct.TransformInt32Shared(b, scratch, quantTable);
                for (var i = 0; i < 64; i++)
                {
                    var diff = Math.Abs(a[i] - b[i]);
                    if (diff > maxDiff) maxDiff = diff;
                    if (diff != 0) diffCount++;
                    total++;
                }
            }

            Console.WriteLine($"量化系数对比：最大差 {maxDiff}，不同项 {diffCount}/{total}（{diffCount * 100.0 / total:F2}%）");
            var full = Measure(false);
            var transformOnly = Measure(true);

            ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Pass1Ticks = 0;
            ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Pass2Ticks = 0;
            ImgCs.Codecs.Jpeg.Kernels.ForwardDct.QuantTicks = 0;
            ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Profile = true;
            var profiled = CaseRunner.MeasureKernel(new ActionKernelCase("fdct.profile", () =>
            {
                foreach (var b in blocks) ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Transform(b, scratch, quantTable);
            }), warmup: 1, iterations: 1);
            ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Profile = false;
            var toMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            var p1 = ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Pass1Ticks * toMs;
            var p2 = ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Pass2Ticks * toMs;
            var qt = ImgCs.Codecs.Jpeg.Kernels.ForwardDct.QuantTicks * toMs;
            Console.WriteLine($"fdct 变换+量化 {full:F3} ms | 仅变换 {transformOnly:F3} ms | 量化调用 {full - transformOnly:F3} ms（{(full - transformOnly) / full * 100:F1}%）");
            Console.WriteLine($"fdct 内部：一趟 {p1:F3} | 二趟 {p2:F3} | 量化+提取 {qt:F3} ms（单次 {profiled:F3}，含计时开销）");
            return 0;
        }

        if (string.Equals(kernel, "jpeg-fdct-magic", StringComparison.Ordinal))
        {
            // FDCT 量化 magic 除法沙盒：基准 = 生产 TransformVector256，候选 = magic 乘法。
            Console.WriteLine($"magic 表构建期验证失败数 {JpegFdctMagic.BuildFailures}（应为 0）");

            // 用真实图像内容构块：从 Photo/WhiteNoise 语料取样块，保证系数范围贴近生产
            const int width = 1920;
            const int height = 1080;
            var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
            var quant = new byte[64];
            for (var i = 0; i < 64; i++) quant[i] = (byte)(4 + i % 12);

            var blocks = new List<int[]>();
            for (var by = 0; by + 8 <= height && blocks.Count < 20000; by += 8)
            {
                for (var bx = 0; bx + 8 <= width && blocks.Count < 20000; bx += 8)
                {
                    var block = new int[64];
                    for (var y = 0; y < 8; y++)
                    {
                        for (var x = 0; x < 8; x++)
                        {
                            var o = ((by + y) * width + bx + x) * 4;
                            var luma = (19595 * rgba[o] + 38470 * rgba[o + 1] + 7471 * rgba[o + 2] + 32768) >> 16;
                            block[y * 8 + x] = luma - 128;
                        }
                    }

                    blocks.Add(block);
                }
            }

            var scratch = new int[128];
            var baseline = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.fdct.baseline", () =>
            {
                var sum = 0;
                foreach (var block in blocks)
                {
                    ImgCs.Codecs.Jpeg.Kernels.ForwardDct.TransformVector256(block, scratch, quant);
                    sum += block[0];
                }

                Volatile.Write(ref _sink, sum);
            }), warmup: 3, iterations: 11);

            var magic = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.fdct.magic", () =>
            {
                var sum = 0;
                foreach (var block in blocks)
                {
                    JpegFdctMagic.Transform(block, scratch, quant);
                    sum += block[0];
                }

                Volatile.Write(ref _sink, sum);
            }), warmup: 3, iterations: 11);

            // 逐值等价：同一批块分别跑两条路径，比较 64 个系数
            var mismatches = 0;
            foreach (var source in blocks.Take(2000))
            {
                var a = (int[])source.Clone();
                var b = (int[])source.Clone();
                ImgCs.Codecs.Jpeg.Kernels.ForwardDct.TransformVector256(a, scratch, quant);
                JpegFdctMagic.Transform(b, scratch, quant);
                for (var i = 0; i < 64; i++) if (a[i] != b[i]) mismatches++;
            }

            var fdctSpeedup = baseline / magic;
            Console.WriteLine($"jpeg.fdct {blocks.Count} blocks baseline={baseline:F4} magic={magic:F4} ms speedup={fdctSpeedup:F2}x mismatches={mismatches}");
            var pass = mismatches == 0 && JpegFdctMagic.BuildFailures == 0 && fdctSpeedup >= 1.3;
            Console.WriteLine(pass ? "阶段 2 准入：达标（≥1.3× 且逐值一致）" : "阶段 2 准入：未达标");
            return pass ? 0 : 1;
        }

        if (string.Equals(kernel, "jpeg-writebits", StringComparison.Ordinal))
        {
            // 写位内核沙盒：真实量级的 AC 符号序列（码长 2–16、振幅 0–10 位），共 200 万组。
            var random = new Random(971);
            const int groupCount = 2_000_000;
            var symbols = new (int Code, int CodeBits, int Amp, int AmpBits)[groupCount];
            for (var i = 0; i < groupCount; i++)
            {
                var codeBits = 2 + random.Next(15);
                var ampBits = random.Next(11);
                symbols[i] = (random.Next(1 << codeBits), codeBits, random.Next(1 << ampBits), ampBits);
            }

            var buffer = new byte[groupCount * 8];
            var perBit = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.writebits.perbit", () =>
            {
                Volatile.Write(ref _sink, JpegBitWriterVariants.WritePerBit(buffer, symbols));
            }));
            var accumulator = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.writebits.accumulator", () =>
            {
                Volatile.Write(ref _sink, JpegBitWriterVariants.WriteAccumulator(buffer, symbols));
            }));
            var merged = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.writebits.merged", () =>
            {
                Volatile.Write(ref _sink, JpegBitWriterVariants.WriteMerged(buffer, symbols));
            }));

            var batched = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.writebits.batched", () =>
            {
                Volatile.Write(ref _sink, JpegBitWriterVariants.WriteBatchedBlocks(buffer, symbols));
            }));
            Console.WriteLine($"jpeg.writebits {groupCount} groups | perbit {perBit:F4} | accumulator {accumulator:F4}（{perBit / accumulator:F2}x）| merged {merged:F4}（{perBit / merged:F2}x）| batched {batched:F4} ms（{merged / batched:F2}x vs merged）");
            Console.WriteLine($"   产物一致性：merged={JpegBitWriterVariants.WriteMerged(buffer, symbols)} batched={JpegBitWriterVariants.WriteBatchedBlocks(buffer, symbols)}");
            var best = Math.Min(perBit / accumulator, perBit / merged);
            Console.WriteLine(best >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标");
            return best >= 1.3 ? 0 : 1;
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
                var ok = ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var decodeError);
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
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _);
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
                ImgCs.ImageCodec.TryDecodeInto(sharpWebp, dstA, width * 4, out _, out _);
                var blocksA = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.BlockBitLog.Where(e => e.Mb == firstDiv).ToList();
                ImgCs.ImageCodec.TryDecodeInto(libWebP, dstA, width * 4, out _, out _);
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
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _);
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
                var ok = ImgCs.ImageCodec.TryDecodeInto(webp, destination, w * 4, out _, out var decodeError);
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

            if (!ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out var info, out var decodeError))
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
            foreach (var profile in new[] { TestCorpusProfile.WhiteNoise, TestCorpusProfile.PhotoLike, TestCorpusProfile.UiLowEntropy, TestCorpusProfile.Gradient, TestCorpusProfile.TextLike })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Gif, null);
                var destination = new byte[bound];

                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"gif-enc.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Gif, null, destination, out _, out _);
                }), warmup: 3, iterations: 11);

                ImgCs.Codecs.Gif.GifCodec.PhaseTrace = true;
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Gif, null, destination, out var written, out var encodeError);
                ImgCs.Codecs.Gif.GifCodec.PhaseTrace = false;
                var phases = ImgCs.Codecs.Gif.GifCodec.EncodePhaseMs;
                var sum = phases.AlphaScanMs + phases.QuantizeMs + phases.LzwMs;
                Console.WriteLine(
                    $"{profile,-14} bytes {written,8} | 热态 {hot,7:F2} | 透明扫描 {phases.AlphaScanMs,5:F2} | 量化 {phases.QuantizeMs,6:F2}（{(ImgCs.Codecs.Gif.GifCodec.QuantizeDiag.UseHistogram ? "直方图" : "精确 " + ImgCs.Codecs.Gif.GifCodec.QuantizeDiag.UniqueColors + " 色")}：统计 {ImgCs.Codecs.Gif.GifCodec.QuantizeBreakdown.HistogramMs:F1} / 切分 {ImgCs.Codecs.Gif.GifCodec.QuantizeBreakdown.MedianCutMs:F1} / 映射 {ImgCs.Codecs.Gif.GifCodec.QuantizeBreakdown.MapMs:F1}） | LZW {phases.LzwMs,6:F2} | 三段和 {sum,6:F2} | 总 {phases.TotalMs,6:F2} ms | err={encodeError}");
            }

            return 0;
        }

        if (string.Equals(kernel, "jpeg-enc-dec", StringComparison.Ordinal))
        {
            // JPEG 编码段归因：色彩采样 / FDCT 与量化 / Huffman 写位。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.WhiteNoise, TestCorpusProfile.PhotoLike, TestCorpusProfile.UiLowEntropy, TestCorpusProfile.Gradient, TestCorpusProfile.TextLike })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var options = new ImgCs.JpegEncodeOptions { Quality = 85 };
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Jpeg, options);
                var destination = new byte[Math.Max(bound, 1024)];

                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"jpeg-enc.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Jpeg, options, destination, out _, out _);
                }), warmup: 3, iterations: 11);

                // 归因单独跑一次（PhaseTrace 引入计时开销，不能混进热态测量）
                ImgCs.Codecs.Jpeg.JpegEncoder.PhaseTrace = true;
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Jpeg, options, destination, out var written, out var encodeError);
                ImgCs.Codecs.Jpeg.JpegEncoder.PhaseTrace = false;
                var phases = ImgCs.Codecs.Jpeg.JpegEncoder.EncodePhaseMs;
                var sum = phases.SampleMs + phases.DctMs + phases.HuffmanMs;
                ImgCs.Codecs.Jpeg.JpegBitWriter.WriteTicks = 0;
                ImgCs.Codecs.Jpeg.JpegBitWriter.ProfileWrites = true;
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Jpeg, options, destination, out _, out _);
                ImgCs.Codecs.Jpeg.JpegBitWriter.ProfileWrites = false;
                var writeMs = ImgCs.Codecs.Jpeg.JpegBitWriter.WriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                Console.WriteLine(
                    $"{profile,-14} bytes {written,8} | 热态 {hot,7:F2} | 采样 {phases.SampleMs,6:F2} | FDCT {phases.DctMs,7:F2} | 熵编码 {phases.HuffmanMs,6:F2}（其中位写 {writeMs:F2}，占熵段 {writeMs * 100 / Math.Max(0.01, phases.HuffmanMs):F0}%） | 三段和 {sum,7:F2} | 总 {phases.TotalMs,7:F2} ms | err={encodeError}");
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
            var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Jpeg, options);
            var destination = new byte[Math.Max(bound, 1024)];
            var decoded = new byte[width * height * 4];
            if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Jpeg, options, destination, out var written, out var encodeError))
            {
                Console.Error.WriteLine($"encode failed: {encodeError}");
                return ExitSelfCheckFailed;
            }

            var encodeSmall = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.enc256", () =>
            {
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Jpeg, options, destination, out _, out _);
            }));
            Directory.CreateDirectory("tmp");
            File.WriteAllBytes("tmp/jpeg256-ours.bin", destination.AsSpan(0, written));
            var decodeSmall = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.dec256", () =>
            {
                ImgCs.ImageCodec.TryDecodeInto(destination.AsSpan(0, written), decoded, width * 4, out _, out _);
            }));
            Console.WriteLine($"jpeg.enc256 {encodeSmall:F4} ms（产物 {written} B，无 GC 屏障）");
            Console.WriteLine($"jpeg.dec256 {decodeSmall:F4} ms（无 GC 屏障）");
            return 0;
        }

        if (string.Equals(kernel, "tga-write", StringComparison.Ordinal))
        {
            // 像素写出寻址：每像素除法（现状）对行列递推
            const int width = 1920;
            const int height = 1080;
            var stride = width * 4;
            var target = new byte[stride * height];

            var div = CaseRunner.MeasureKernel(new ActionKernelCase("tga.write.div", () =>
            {
                for (var pixel = 0; pixel < width * height; pixel++)
                {
                    var row = pixel / width;
                    var col = pixel % width;
                    var offset = (row * stride) + (col * 4);
                    target[offset] = 0xFF;
                    target[offset + 1] = 0xFF;
                    target[offset + 2] = 0xFF;
                    target[offset + 3] = 0xFF;
                }
            }));
            var walk = CaseRunner.MeasureKernel(new ActionKernelCase("tga.write.walk", () =>
            {
                var row = 0;
                var col = 0;
                for (var pixel = 0; pixel < width * height; pixel++)
                {
                    var offset = (row * stride) + (col * 4);
                    target[offset] = 0xFF;
                    target[offset + 1] = 0xFF;
                    target[offset + 2] = 0xFF;
                    target[offset + 3] = 0xFF;
                    if (++col == width)
                    {
                        col = 0;
                        row++;
                    }
                }
            }));
            var writeSpeedup = div / walk;
            Console.WriteLine($"tga.write div={div:F4} ms walk={walk:F4} ms speedup={writeSpeedup:F2}x");
            Console.WriteLine(writeSpeedup >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return writeSpeedup >= 1.3 ? 0 : 1;
        }

        if (string.Equals(kernel, "tga-rle", StringComparison.Ordinal))
        {
            // 行程展开：逐像素通用路径（现状）对按段整段写（候选，重复段 Span<uint>.Fill + 字面量段 PixelOps）
            var profiles = new[]
            {
                TestCorpusProfile.WhiteNoise, TestCorpusProfile.Gradient, TestCorpusProfile.UiLowEntropy,
                TestCorpusProfile.PhotoLike, TestCorpusProfile.TextLike,
            };
            var width = TgaRleKernel.Width;
            var height = TgaRleKernel.Height;
            var stride = width * 4;
            var minSpeedup = double.MaxValue;
            foreach (var profile in profiles)
            {
                var stream = TgaRleKernel.BuildStream(profile);
                var referenceStream = TgaRleKernel.BuildReferenceStream(profile);
                Console.WriteLine($"{profile} 本库流 {TgaRleKernel.Header(stream)}；参考流 {TgaRleKernel.Header(referenceStream)}");
                Console.WriteLine($"{profile} 参考流形态：{TgaRleKernel.Describe(referenceStream, width, height)}");
                var reference = new byte[stride * height];
                var candidate = new byte[stride * height];
                var production = new byte[stride * height];
                if (!TgaRleKernel.DecodeScalar(stream, reference, width, height) ||
                    !TgaRleKernel.DecodeRowBatch(stream, candidate, width, height))
                {
                    Console.Error.WriteLine($"{profile}: 解码失败");
                    return ExitSelfCheckFailed;
                }

                if (!reference.AsSpan().SequenceEqual(candidate))
                {
                    Console.Error.WriteLine($"{profile}: 两版产物不一致");
                    return ExitSelfCheckFailed;
                }

                if (!ImgCs.ImageCodec.TryDecodeInto(stream, production, stride, out _, out var decodeError))
                {
                    Console.Error.WriteLine($"{profile}: 生产路径解码失败：{decodeError}");
                    return ExitSelfCheckFailed;
                }

                if (!reference.AsSpan().SequenceEqual(production))
                {
                    Console.Error.WriteLine($"{profile}: 沙盒路径与生产路径产物不一致");
                    return ExitSelfCheckFailed;
                }

                var productionMs = CaseRunner.MeasureKernel(new ActionKernelCase("tga.rle.production", () =>
                    ImgCs.ImageCodec.TryDecodeInto(referenceStream, production, stride, out _, out _)));
                var (productionEndToEnd, _) = CaseRunner.Measure(new OurDecodeCase("tga-rle", referenceStream, width, height));
                Console.WriteLine($"tga.rle.{profile} production(参考流)={productionMs:F3} ms 端到端规程={productionEndToEnd:F3} ms");
                var rleScalar = CaseRunner.MeasureKernel(new TgaRleDecodeCase($"tga.rle.{profile}.scalar", stream, reference, width, height, batched: false));
                var rleBatched = CaseRunner.MeasureKernel(new TgaRleDecodeCase($"tga.rle.{profile}.rowbatch", stream, candidate, width, height, batched: true));
                var candidate256 = new byte[stride * height];
                if (!TgaRleKernel.DecodeRowBatch256(stream, candidate256, width, height) || !reference.AsSpan().SequenceEqual(candidate256))
                {
                    Console.Error.WriteLine($"{profile}: Vector256 路径产物不一致");
                    return ExitSelfCheckFailed;
                }

                var rleBatched256 = CaseRunner.MeasureKernel(new ActionKernelCase("tga.rle.rowbatch256",
                    () => TgaRleKernel.DecodeRowBatch256(stream, candidate256, width, height)));
                var candidateShort = new byte[stride * height];
                if (!TgaRleKernel.DecodeRowBatchShort(stream, candidateShort, width, height) || !reference.AsSpan().SequenceEqual(candidateShort))
                {
                    Console.Error.WriteLine($"{profile}: 短段内联路径产物不一致");
                    return ExitSelfCheckFailed;
                }

                var rleShort = CaseRunner.MeasureKernel(new ActionKernelCase("tga.rle.rowbatchshort",
                    () => TgaRleKernel.DecodeRowBatchShort(stream, candidateShort, width, height)));
                var candidateStore4 = new byte[stride * height];
                if (!TgaRleKernel.DecodeRowBatchStore4(stream, candidateStore4, width, height) || !reference.AsSpan().SequenceEqual(candidateStore4))
                {
                    Console.Error.WriteLine($"{profile}: 4 像素整块写路径产物不一致");
                    return ExitSelfCheckFailed;
                }

                var rleStore4 = CaseRunner.MeasureKernel(new ActionKernelCase("tga.rle.rowbatchstore4",
                    () => TgaRleKernel.DecodeRowBatchStore4(stream, candidateStore4, width, height)));
                var candidateCombined = new byte[stride * height];
                if (!TgaRleKernel.DecodeCombined(stream, candidateCombined, width, height) || !reference.AsSpan().SequenceEqual(candidateCombined))
                {
                    Console.Error.WriteLine($"{profile}: 合成路径产物不一致");
                    return ExitSelfCheckFailed;
                }

                var rleCombined = CaseRunner.MeasureKernel(new ActionKernelCase("tga.rle.combined",
                    () => TgaRleKernel.DecodeCombined(stream, candidateCombined, width, height)));
                var rleSpeedup = rleScalar / rleBatched;
                var rleSpeedup256 = rleScalar / rleBatched256;
                var rleSpeedupShort = rleScalar / rleShort;
                var rleSpeedupStore4 = rleScalar / rleStore4;
                var rleSpeedupCombined = rleScalar / rleCombined;
                // 准入按采纳的合成变体计；其余变体只作参照打印
                minSpeedup = Math.Min(minSpeedup, rleSpeedupCombined);
                Console.WriteLine($"{profile}: {TgaRleKernel.Describe(stream, width, height)}");
                Console.WriteLine($"tga.rle.{profile} scalar={rleScalar:F3} rowbatch={rleBatched:F3} ({rleSpeedup:F2}x) v256={rleBatched256:F3} ({rleSpeedup256:F2}x) store4={rleStore4:F3} ({rleSpeedupStore4:F2}x) combined={rleCombined:F3} ({rleSpeedupCombined:F2}x)");
            }

            Console.WriteLine($"tga-rle 五语料最小加速比 {minSpeedup:F2}x");
            Console.WriteLine(minSpeedup >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return minSpeedup >= 1.3 ? 0 : 1;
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
            foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike, TestCorpusProfile.TextLike, TestCorpusProfile.Gradient, TestCorpusProfile.WhiteNoise })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Webp, null);
                var encoded = new byte[bound];
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, encoded, out var written, out _);
                var stream = encoded.AsSpan(0, written).ToArray();
                var destination = new byte[width * height * 4];
                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"webp-dec.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                }), warmup: 3, iterations: 11);
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out var decodeError);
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
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                tracedWatch.Stop();
                var tracedAllocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                var tracedTotalMs = tracedWatch.Elapsed.TotalMilliseconds;
                // 连续再解两次，确认分配是「池预热一次」还是「每轮都有」。
                var repeatBefore = GC.GetAllocatedBytesForCurrentThread();
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                var repeatAllocated = (GC.GetAllocatedBytesForCurrentThread() - repeatBefore) / 2;
                var lastPredictorMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs;
                var lastColorMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastColorTransformMs;
                var lastSubtractGreenMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastSubtractGreenMs;
                var lastOtherMs = ImgCs.Codecs.Webp.Vp8lDecoder.LastOtherTransformMs;
                var lastSymbols = ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts;
                var copyShape = ImgCs.Codecs.Webp.Vp8lDecoder.CopyShape;
                ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = false;
                var hits = ImgCs.Codecs.Webp.Vp8lDecoder.HuffmanHitCount;
                var misses = ImgCs.Codecs.Webp.Vp8lDecoder.HuffmanMissCount;
                var total = hits + misses;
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
                    + $" / 重叠 {copyShape.OverlapPixels} 像素");
                Console.WriteLine(
                    $"               单次全链路 {tracedTotalMs:F2} ms（两段之和 {phases.EntropyMs + phases.InverseMs:F2}，"
                    + $"段内未覆盖 {Math.Max(0, tracedTotalMs - phases.EntropyMs - phases.InverseMs):F2}），"
                    + $"热态差额 {hot - tracedTotalMs:F2}，本次分配 {tracedAllocated:N0} B，稳态分配 {repeatAllocated:N0} B");
                if (modeHistogram.Length > 0) Console.WriteLine($"               mode 直方图 {modeHistogram}");
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-lossy-token-oracle", StringComparison.Ordinal))
        {
            // 独立对拍：Vp8TokenProbe 按 RFC 6386 独立重写 token 解码，与生产实现逐宏块比对起始位偏移。
            foreach (var size in new[] { 512, 1920 })
            {
                var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, size, size, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, size, size);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
                var webp = stream.ToArray();

                var destination = new byte[size * size * 4];
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeSnapshotReady = false;
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, size * 4, out _, out var decodeError);
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;

                if (!ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeSnapshotReady)
                {
                    Console.WriteLine($"{size}x{size} 快照未就绪（err={decodeError}）");
                    continue;
                }

                var production = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.MbStartBitLog.ToArray();
                var (probeProdDecoder, probeProdFailed) = Vp8TokenProbe.RunWithProductionDecoder(
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePayload!,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePartitionOffset,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePartitionLength,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeCoeffProbs!,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbModes,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbColumns);
                Console.WriteLine($"   变体（对拍块解码 + 生产 bool 解码器）末位 {probeProdDecoder[^1]} failed={probeProdFailed}");
                var (probe, probeFailed) = Vp8TokenProbe.Run(
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePayload!,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePartitionOffset,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePartitionLength,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeCoeffProbs!,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbModes,
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbColumns);

                // 两边 BitsConsumed 的预读基准差一个字节，用相对偏移比对
                var diff = -1;
                var count = Math.Min(production.Length, probe.Length);
                var baseProd = production[0];
                var baseProbe = probe[0];
                for (var i = 0; i < count; i++)
                {
                    if (production[i] - baseProd != probe[i] - baseProbe)
                    {
                        diff = i;
                        break;
                    }
                }

                var partOff = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePartitionOffset;
                var partLen = ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePartitionLength;
                using var refImg = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(new MemoryStream(webp));
                var refBytes = new byte[size * size * 4];
                refImg.CopyPixelDataTo(refBytes);
                var quality = ImgCs.TestKit.Oracle.Compare(refBytes, destination);
                Console.WriteLine($"{size}x{size} 宏块 {count} | 生产末位 {production[^1]} | 声明 {ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePartitionLength * 8} | PSNR {quality.Psnr:F2}");
                Console.WriteLine($"   分区: offset={partOff} len={partLen} 结束={partOff + partLen} 载荷={ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePayload!.Length} | 未覆盖尾部 {ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbePayload.Length - (partOff + partLen)} 字节");
                if (diff < 0)
                {
                    Console.WriteLine("   逐宏块起始位偏移完全一致");
                }
                else
                {
                    Console.WriteLine($"   第一个分歧宏块 {diff}（行 {diff / ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbColumns} 列 {diff % ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ProbeMbColumns}）：相对偏移 生产 {production[diff] - baseProd} vs 对拍 {probe[diff] - baseProbe}");
                }
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-dumpy", StringComparison.Ordinal) && streamPath is not null)
        {
            // 导出本库解码后的亮度平面（原始 Y，非 RGB 反算），供与参考解码逐像素比对。
            var webp = File.ReadAllBytes(streamPath);
            var (width, height) = ImgCs.Codecs.Webp.WebpCodec.TryReadInfo(webp, out var info, out _)
                ? (info.Width, info.Height)
                : (1920, 1080);
            var destination = new byte[width * height * 4];
            var dumpForcedMb = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_FORCE_MODE_MB"), out var dumpMb) ? dumpMb : -1;
            var dumpForcedMode = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_FORCE_MODE"), out var dumpMode) ? dumpMode : 0;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ForcedYModeMb = dumpForcedMb;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.ForcedYMode = dumpForcedMode;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
            ImgCs.Codecs.Webp.Vp8.Vp8Decoder.DumpY = null;
            ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var decodeError);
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
            for (var i = 0; i < 2; i++) ImgCs.ImageCodec.TryDecodeInto(stream, destination, 1920 * 4, out _, out _);

            ImgCs.Codecs.Tiff.TiffDecoder.PhaseTrace = true;
            var times = new List<double>();
            var info = default(ImgCs.ImageInfo);
            for (var i = 0; i < 5; i++)
            {
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, 1920 * 4, out info, out _);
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
            var (width, height) = ImgCs.Codecs.Webp.WebpCodec.TryReadInfo(webp, out var info, out _)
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
            ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var decodeError);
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
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, size * 4, out _, out var decodeError);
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
            foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike, TestCorpusProfile.TextLike, TestCorpusProfile.Gradient, TestCorpusProfile.WhiteNoise })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
                var webp = stream.ToArray();

                var ours = new byte[width * height * 4];
                if (!ImgCs.ImageCodec.TryDecodeInto(webp, ours, width * 4, out _, out var decodeError))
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
                    ImgCs.ImageCodec.TryDecodeInto(webp, new byte[width * height * 4], width * 4, out _, out _);
                    ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = false;
                    if (ImgCs.Codecs.Webp.Vp8.Vp8Decoder.DumpY is { } yPlane)
                    {
                        File.WriteAllBytes(Path.Combine("tmp", "grad-ours-y.raw"), yPlane);
                    }
                }
            }

            return 0;
        }

        if (string.Equals(kernel, "png-enc-idat-ab", StringComparison.Ordinal))
        {
            // 同进程交替：PNG 编码的 IDAT 零拷贝 对 压缩进池缓冲再整块写，24 轮丢弃前 3 轮取中位。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.WhiteNoise, TestCorpusProfile.TextLike, TestCorpusProfile.Gradient, TestCorpusProfile.UiLowEntropy })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png, null);
                var first = new byte[bound];
                ImgCs.Codecs.Png.PngCodec.ZeroCopyIdat = true;
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Png, null, first, out var referenceLength, out _);
                var reference = first.AsSpan(0, referenceLength).ToArray();

                var zeroCopySamples = new List<double>();
                var copiedSamples = new List<double>();
                var buffer = new byte[bound];
                for (var round = 0; round < 24; round++)
                {
                    foreach (var enabled in new[] { true, false })
                    {
                        ImgCs.Codecs.Png.PngCodec.ZeroCopyIdat = enabled;
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Png, null, buffer, out var written, out _);
                        watch.Stop();
                        if (written != referenceLength || !buffer.AsSpan(0, written).SequenceEqual(reference))
                        {
                            Console.WriteLine($"png.enc.idat.ab {profile}：零拷贝={enabled} 时产物与基线不一致");
                            return 1;
                        }

                        if (round < 3) continue;
                        (enabled ? zeroCopySamples : copiedSamples).Add(watch.Elapsed.TotalMilliseconds);
                    }
                }

                ImgCs.Codecs.Png.PngCodec.ZeroCopyIdat = true;
                static double Median(List<double> values)
                {
                    values.Sort();
                    return values[values.Count / 2];
                }

                var copied = Median(copiedSamples);
                var zeroCopy = Median(zeroCopySamples);
                Console.WriteLine($"png.enc.idat.ab {profile,-14} 池缓冲={copied,6:F2} ms 零拷贝={zeroCopy,6:F2} ms speedup={copied / zeroCopy:F3}x 产物一致=True");
            }

            return 0;
        }

        if (string.Equals(kernel, "zlib-span-ab", StringComparison.Ordinal))
        {
            // 编码侧链路的两种候选：跨度压缩 API（产物可能与流式不同）与「流式直写目标缓冲」。
            const int width = 1920;
            const int height = 1080;
            var raw = new byte[width * height * 3];
            new Random(7).NextBytes(raw);
            for (var i = 0; i < raw.Length; i += 3) raw[i] = (byte)((i / 3) % 251);

            var bound = raw.Length + 4096 + raw.Length / 512;

            foreach (var (name, level, quality) in new[]
                     {
                         ("Optimal", System.IO.Compression.CompressionLevel.Optimal, 6),
                         ("NoCompression", System.IO.Compression.CompressionLevel.NoCompression, 0),
                     })
            {
                byte[] streamBytes;
                using (var pool = new MemoryStream(bound))
                {
                    using (var zlib = new System.IO.Compression.ZLibStream(pool, level, leaveOpen: true)) zlib.Write(raw);
                    streamBytes = pool.ToArray();
                }

                // 候选 A：跨度 API 直接写目标
                var destinationA = new byte[bound];
                using (var encoder = new System.IO.Compression.ZLibEncoder(quality))
                {
                    var status = encoder.Compress(raw, destinationA, out var consumed, out var written, isFinalBlock: true);
                    var spanBytes = destinationA.AsSpan(0, written).ToArray();
                    var sameA = streamBytes.AsSpan().SequenceEqual(spanBytes);
                    Console.WriteLine($"zlib.ab {name,-14} 跨度API={written,9} B 一致={sameA,-5} status={status} 消费={consumed}");
                }

                // 候选 B：流式直写目标缓冲（同一实现、同一级别）
                var destinationB = new byte[bound];
                using (var direct = new MemoryStream(destinationB, 0, bound, writable: true))
                {
                    using (var zlib = new System.IO.Compression.ZLibStream(direct, level, leaveOpen: true)) zlib.Write(raw);
                    var directBytes = destinationB.AsSpan(0, (int)direct.Position).ToArray();
                    var sameB = streamBytes.AsSpan().SequenceEqual(directBytes);
                    Console.WriteLine($"zlib.ab {name,-14} 直写目标={directBytes.Length,9} B 一致={sameB,-5}（池缓冲+拷贝 对 直写）");
                }
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-alpha-mem", StringComparison.Ordinal))
        {
            // 带 alpha 的 WebP 解码分配：ALPH 路径原为每次 new 一整帧字节数组（1080p 即 2 MB 大对象）。
            // 分配量是确定性的，可跨进程对比（改前 / 改后各跑一次）。
            const int width = 1920;
            const int height = 1080;
            var rgba = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var i = (y * width + x) * 4;
                    rgba[i] = (byte)x;
                    rgba[i + 1] = (byte)y;
                    rgba[i + 2] = (byte)((x + y) >> 1);
                    rgba[i + 3] = (byte)(x * 255 / (width - 1));
                }
            }

            foreach (var lossless in new[] { true, false })
            {
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder
                {
                    FileFormat = lossless
                        ? SixLabors.ImageSharp.Formats.Webp.WebpFileFormatType.Lossless
                        : SixLabors.ImageSharp.Formats.Webp.WebpFileFormatType.Lossy,
                });
                var webp = stream.ToArray();
                var destination = new byte[width * height * 4];
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out var info, out var decodeError);
                if (!info.HasAlpha)
                {
                    Console.WriteLine($"webp.alpha.mem {(lossless ? "无损" : "有损")}：解码失败（{decodeError}）或无 alpha");
                    return 1;
                }

                const int iterations = 20;
                for (var i = 0; i < 3; i++) ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _);
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < iterations; i++) ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _);
                var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Console.WriteLine($"webp.alpha.mem {(lossless ? "无损" : "有损"),-4} 流 {webp.Length,8} B | 解码分配 {allocated / (double)iterations / 1024,8:F1} KB/次 | {allocated / (double)iterations / (width * height),6:F3} B/px");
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
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Tiff, new ImgCs.TiffEncodeOptions { UseDeflate = true });
                var buffer = new byte[bound];
                var options = new ImgCs.TiffEncodeOptions { UseDeflate = true };
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Tiff, options, buffer, out var written, out var error);

                // 直接压同一份 RGB 原始流，对比压缩产物长度
                var rgb = new byte[width * height * 3];
                ImgCs.Core.Pixels.PixelOps.RgbaToRgb(rgba, width * 4, rgb, width * 3, width, height);
                var packed = ImgCs.Core.ZlibCompressor.Compress(rgb, out var packedLength);

                Console.WriteLine($"tiff.enc.size {profile,-13} 原始 RGB {rgb.Length,8} B | deflate 产物 {packedLength,8} B | TIFF bytesWritten {written,8} B | 比值 {(double)packedLength / rgb.Length:F3} | err={error}");
            }

            return 0;
        }

        if (string.Equals(kernel, "gif-palette-ab", StringComparison.Ordinal))
        {
            // GIF 调色板行展开的内核对比：生产标量形态 对 AVX2 gather 形态。
            // src 未开 AllowUnsafeBlocks，gather 只有指针重载，故在 bench（允许 unsafe）里取证，
            // 收益够大再请示是否在 src 按点开启。索引分两种分布：随机（gather 最坏）与分块（真实 GIF 形态）。
            const int width = 1920;
            const int rows = 1080;
            var random = new Random(5);
            var palette = new byte[256 * 4];
            random.NextBytes(palette);
            var table = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(palette.AsSpan()).ToArray();
            var destination = new byte[width * rows * 4];

            foreach (var (name, blocked) in new[] { ("随机索引", false), ("16x16 分块索引", true) })
            {
                var indices = new byte[width * rows];
                if (blocked)
                {
                    for (var by = 0; by < rows; by += 16)
                    {
                        for (var bx = 0; bx < width; bx += 16)
                        {
                            var color = (byte)random.Next(256);
                            for (var y = by; y < by + 16 && y < rows; y++)
                            {
                                Array.Fill(indices, color, y * width + bx, Math.Min(16, width - bx));
                            }
                        }
                    }
                }
                else
                {
                    random.NextBytes(indices);
                }

                var scalarMs = CaseRunner.MeasureKernel(new ActionKernelCase("gif.palette.scalar", () =>
                    GifPaletteExpandProbe.Scalar(indices, width, rows, table, destination)), warmup: 3, iterations: 21);
                var gatherMs = CaseRunner.MeasureKernel(new ActionKernelCase("gif.palette.gather", () =>
                    GifPaletteExpandProbe.Gather(indices, width, rows, table, destination)), warmup: 3, iterations: 21);

                var reference = new byte[destination.Length];
                GifPaletteExpandProbe.Scalar(indices, width, rows, table, reference);
                GifPaletteExpandProbe.Gather(indices, width, rows, table, destination);
                var same = reference.AsSpan().SequenceEqual(destination);
                Console.WriteLine($"gif.palette {name,-14} 标量={scalarMs,6:F2} ms gather={gatherMs,6:F2} ms speedup={scalarMs / gatherMs:F2}x 一致={same}");
            }

            return 0;
        }

        if (string.Equals(kernel, "alpha-scan", StringComparison.Ordinal))
        {
            // Alpha 扫描的 SIMD 批宽对照：标量 对 Vector128（16B）对 Vector256（32B）
            return AlphaScanProbe.Run();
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
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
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
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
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

        if (string.Equals(kernel, "webp-chain", StringComparison.Ordinal))
        {
            // WebP 无损整链同进程基准：改前改后各跑一次比末 6 轮中位
            return WebpChainBench.Run(streamPath ?? Path.Combine("bench", "corpus", "streams", "WebP"));
        }

        if (string.Equals(kernel, "bmp-unpack", StringComparison.Ordinal))
        {
            // BMP 32 位 BGRA→RGBA 展开的三档对照（含 alpha=0 抬升分支）
            return BmpUnpackProbe.Run();
        }

        if (string.Equals(kernel, "qoi-enc-ab", StringComparison.Ordinal))
        {
            // QOI 编码两态：直写目标 对 池租借 + 整产物拷贝（交替 24 轮取末 6 轮中位，校验产物逐字节一致）
            return QoiEncProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "jpeg-fdct-ab", StringComparison.Ordinal))
        {
            // 生产 FDCT 两态：AAN 8 列并行 对 矩阵法（真实调用链、真实量化表）
            return JpegFdctAbProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "tiff-enc-ab", StringComparison.Ordinal))
        {
            // TIFF 无压缩档两态：直写目标 对 池租借 raw + 整产物拷贝（同法交替 24 轮、末 6 轮中位）
            return TiffEncProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "qoi-write-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // 分离 QOI 解码的两段成本：完整 对 跳过像素写出（只留操作码分派与索引维护）。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * 1080 * 4];
            for (var i = 0; i < 3; i++) ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);


            ImgCs.Codecs.Qoi.QoiCodec.SkipWriteForProbe = false;
            var full = CaseRunner.MeasureKernel(new ActionKernelCase("qoi.full", () =>
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _)), warmup: 3, iterations: 21);
            ImgCs.Codecs.Qoi.QoiCodec.SkipWriteForProbe = true;
            var noWrite = CaseRunner.MeasureKernel(new ActionKernelCase("qoi.nowrite", () =>
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _)), warmup: 3, iterations: 21);
            ImgCs.Codecs.Qoi.QoiCodec.SkipWriteForProbe = false;

            Console.WriteLine($"qoi.write.ab {Path.GetFileName(streamPath),-38} 完整={full,6:F2} ms 跳过写出={noWrite,6:F2} ms 写出边际={full - noWrite,5:F2} ms（{(full - noWrite) / full:P0}）");
            return 0;
        }

        if (string.Equals(kernel, "qoi-run-ab", StringComparison.Ordinal) && streamPath is not null)
        {
            // 同进程交替：RUN 段批量写出（Span.Fill）对 逐像素写出，24 轮取末 6 轮中位，逐字节校验。
            const int width = 1920;
            var stream = File.ReadAllBytes(streamPath);
            var destination = new byte[width * 1080 * 4];
            var reference = new byte[destination.Length];
            ImgCs.Codecs.Qoi.QoiCodec.RunBatchEnabled = true;
            ImgCs.ImageCodec.TryDecodeInto(stream, reference, width * 4, out _, out _);

            var batchSamples = new List<double>();
            var pixelSamples = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                foreach (var enabled in new[] { true, false })
                {
                    ImgCs.Codecs.Qoi.QoiCodec.RunBatchEnabled = enabled;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
                    watch.Stop();
                    if (!destination.AsSpan().SequenceEqual(reference))
                    {
                        Console.WriteLine($"qoi.run.ab 批量={enabled} 时输出与基线不一致");
                        return 1;
                    }

                    if (round >= 18) (enabled ? batchSamples : pixelSamples).Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            ImgCs.Codecs.Qoi.QoiCodec.RunBatchEnabled = true;
            static double Median6(List<double> v)
            {
                v.Sort();
                var m = v.Count / 2;
                return v.Count % 2 == 1 ? v[m] : (v[m - 1] + v[m]) / 2;
            }

            var pixelMs = Median6(pixelSamples);
            var batchMs = Median6(batchSamples);
            Console.WriteLine($"qoi.run.ab {Path.GetFileName(streamPath),-38} 逐像素={pixelMs,6:F2} ms 批量={batchMs,6:F2} ms speedup={pixelMs / batchMs:F3}x 逐字节一致=True");
            return 0;
        }

        if (string.Equals(kernel, "vp8-dequant-ab", StringComparison.Ordinal))
        {
            // 同进程交替：VP8 反量化的整块向量化 对 逐系数标量。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike, TestCorpusProfile.WhiteNoise, TestCorpusProfile.Gradient })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 85 });
                var webp = stream.ToArray();
                var destination = new byte[width * height * 4];
                var reference = new byte[destination.Length];
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.VectorDequantEnabled = true;
                ImgCs.ImageCodec.TryDecodeInto(webp, reference, width * 4, out _, out _);

                var vectorSamples = new List<double>();
                var scalarSamples = new List<double>();
                for (var round = 0; round < 24; round++)
                {
                    foreach (var enabled in new[] { true, false })
                    {
                        ImgCs.Codecs.Webp.Vp8.Vp8Decoder.VectorDequantEnabled = enabled;
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _);
                        watch.Stop();
                        if (!destination.AsSpan().SequenceEqual(reference))
                        {
                            Console.WriteLine($"vp8.dequant.ab {profile}：向量={enabled} 时输出与基线不一致");
                            return 1;
                        }

                        if (round < 3) continue;
                        (enabled ? vectorSamples : scalarSamples).Add(watch.Elapsed.TotalMilliseconds);
                    }
                }

                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.VectorDequantEnabled = true;
                static double Median(List<double> values)
                {
                    values.Sort();
                    return values[values.Count / 2];
                }

                var scalarMs = Median(scalarSamples);
                var vectorMs = Median(vectorSamples);
                Console.WriteLine($"vp8.dequant.ab {profile,-13} 标量={scalarMs,7:F2} ms 向量={vectorMs,7:F2} ms speedup={scalarMs / vectorMs:F3}x 逐字节一致=True");
            }

            return 0;
        }

        if (string.Equals(kernel, "vp8-bool-ab", StringComparison.Ordinal))
        {
            // 同进程交替：布尔解码器无分支形态 对 原带分支形态，24 轮丢弃前 3 轮取中位。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.TextLike, TestCorpusProfile.PhotoLike, TestCorpusProfile.WhiteNoise, TestCorpusProfile.Gradient })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 85 });
                var webp = stream.ToArray();
                var destination = new byte[width * height * 4];
                var reference = new byte[destination.Length];
                ImgCs.Codecs.Webp.Vp8.Vp8BoolDecoder.BranchlessEnabled = true;
                ImgCs.ImageCodec.TryDecodeInto(webp, reference, width * 4, out _, out _);

                var branchlessSamples = new List<double>();
                var branchedSamples = new List<double>();
                for (var round = 0; round < 24; round++)
                {
                    foreach (var enabled in new[] { true, false })
                    {
                        ImgCs.Codecs.Webp.Vp8.Vp8BoolDecoder.BranchlessEnabled = enabled;
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _);
                        watch.Stop();
                        if (!destination.AsSpan().SequenceEqual(reference))
                        {
                            Console.WriteLine($"vp8.bool.ab {profile}：无分支={enabled} 时输出与基线不一致");
                            return 1;
                        }

                        if (round < 3) continue;
                        (enabled ? branchlessSamples : branchedSamples).Add(watch.Elapsed.TotalMilliseconds);
                    }
                }

                ImgCs.Codecs.Webp.Vp8.Vp8BoolDecoder.BranchlessEnabled = true;
                static double Median(List<double> values)
                {
                    values.Sort();
                    return values[values.Count / 2];
                }

                var branched = Median(branchedSamples);
                var branchless = Median(branchlessSamples);
                Console.WriteLine($"vp8.bool.ab {profile,-12} 带分支={branched,7:F2} ms 无分支={branchless,7:F2} ms speedup={branched / branchless:F3}x 逐字节一致=True");
            }

            return 0;
        }

        if (string.Equals(kernel, "gif-bits-ab", StringComparison.Ordinal))
        {
            // GIF LZW 位读取批量补位对照：逐字节 refill（生产形态）对 2 字节批量，同进程交替
            return GifBitsAbProbe.Run(streamPath);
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
            for (var i = 0; i < 3; i++) ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);

            var totals = new List<double>();
            var lzws = new List<double>();
            var expands = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                ImgCs.Codecs.Gif.LzwDecoder.ProfileLzw = true;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out var err)) { Console.WriteLine($"解码失败：{err}"); return 1; }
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
            foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike, TestCorpusProfile.TextLike, TestCorpusProfile.Gradient, TestCorpusProfile.WhiteNoise })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
                var webp = stream.ToArray();

                var destination = new byte[width * height * 4];
                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"webp-lossy-dec.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out _);
                }), warmup: 3, iterations: 11);
                // 段内归因单独跑一次（PhaseTrace 会引入计时开销，不能混进热态测量）。
                ImgCs.Codecs.Webp.Vp8.Vp8Decoder.PhaseTrace = true;
                ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var decodeError);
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
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(1920, 1080, ImgCs.ImageFormat.Webp, null);
                var encoded = new byte[bound];
                ImgCs.ImageCodec.TryEncode(rgba, 1920, 1080, 1920 * 4, ImgCs.ImageFormat.Webp, null, encoded, out var written, out _);
                var st = ImgCs.Codecs.Webp.Vp8lEncoder.LastStats;
                // 第二遍残差归因（插桩跑一次，不计入热态）
                ImgCs.Codecs.Webp.Vp8lEncoder.ProfileResidual = true;
                ImgCs.Codecs.Webp.Vp8lEncoder.LastResidualMs = 0;
                Array.Clear(ImgCs.Codecs.Webp.Vp8lEncoder.BestModeHist);
                ImgCs.Codecs.Webp.Vp8lEncoder.ProfilePhase = true;
                ImgCs.Codecs.Webp.Vp8lEncoder.LastPhaseSplit = default;
                ImgCs.ImageCodec.TryEncode(rgba, 1920, 1080, 1920 * 4, ImgCs.ImageFormat.Webp, null, encoded, out _, out _);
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

        if (string.Equals(kernel, "webp-color", StringComparison.Ordinal))
        {
            WebpColorProbe.Run();
            return 0;
        }

        if (string.Equals(kernel, "jpeg-dec", StringComparison.Ordinal))
        {
            // JPEG dec 段归因：解析 / 熵解码 / 反量化与 IDCT / 行写出（上采样与色彩转换）。
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.WhiteNoise, TestCorpusProfile.PhotoLike, TestCorpusProfile.UiLowEntropy, TestCorpusProfile.Gradient, TestCorpusProfile.TextLike })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85 });
                var jpeg = stream.ToArray();

                var destination = new byte[width * height * 4];
                var hot = CaseRunner.MeasureKernel(new ActionKernelCase($"jpeg-dec.{profile}", () =>
                {
                    ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, width * 4, out _, out _);
                }), warmup: 3, iterations: 11);
                ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, width * 4, out var info, out var decodeError);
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
                foreach (var profile in new[] { TestCorpusProfile.WhiteNoise, TestCorpusProfile.PhotoLike, TestCorpusProfile.UiLowEntropy, TestCorpusProfile.Gradient, TestCorpusProfile.TextLike })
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
                    ImgCs.ImageCodec.TryDecodeInto(source.Stream, destination, width * 4, out _, out decodeError);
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
                    $"{source.Name,-46} {source.Stream.Length,8}B | 总 {Med(totalSamples),6:F2} | 解析 {Med(parseSamples),5:F2}（CRC {ImgCs.Codecs.Png.PngParser.LastCrcMs,5:F2}/{ImgCs.Codecs.Png.PngParser.LastCrcBytes}B） | inflate {Med(inflateSamples),5:F2} | 反滤波 {Med(unfilterSamples),5:F2}（展开 {expandMs:F2}） | 其余 {Med(totalSamples) - Med(parseSamples) - Med(inflateSamples) - Med(unfilterSamples),5:F2} | pass {passes} | 滤波 0:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[0]} 1:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[1]} 2:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[2]} 3:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[3]} 4:{ImgCs.Codecs.Png.PngDecoder.FilterHistogram[4]}");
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
                var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png, null);
                var ours = new byte[bound];
                ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Png, null, ours, out var ourLen, out _);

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

        if (string.Equals(kernel, "webp-replay", StringComparison.Ordinal))
        {
            // PhotoLike 往返失败定位：指令流重放对拍。重放语义 = 解码器语义（逐像素回溯），
            // 重放结果与编码器内部残差不一致 → 指令流/匹配器 bug；一致 → 位流写入或解码器 bug。
            const int width = 1920;
            const int height = 1080;
            var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
            var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Webp, null);
            var encoded = new byte[bound];
            foreach (var (useMatch, step) in new[] { (false, 2), (true, 1) })
            {
                ImgCs.Codecs.Webp.Vp8lEncoder.LiteralTrace = new List<(int Position, uint Value)>();
                ImgCs.Codecs.Webp.Vp8lEncoder.InstructionTrace = new List<(int Type, int Pos, int Len, int Dist)>();
                ImgCs.Codecs.Webp.Vp8lEncoder.TryEncodeSingle(rgba, width, height, width * 4, encoded, 1, useMatch, step, out var written, out _);
                var trace = ImgCs.Codecs.Webp.Vp8lEncoder.InstructionTrace;
                var lits = ImgCs.Codecs.Webp.Vp8lEncoder.LiteralTrace;
                var main = ImgCs.Codecs.Webp.Vp8lEncoder.LastMainPixels;
                var mainWidth = ImgCs.Codecs.Webp.Vp8lEncoder.LastMainWidth;
                ImgCs.Codecs.Webp.Vp8lEncoder.LiteralTrace = null;
                ImgCs.Codecs.Webp.Vp8lEncoder.InstructionTrace = null;

                var rebuilt = new uint[main!.Length];
                var litIndex = 0;
                var divergedAt = -1;
                var divergedInstr = -1;
                for (var ii = 0; ii < trace.Count && divergedAt < 0; ii++)
                {
                    var (type, pos, len, dist) = trace[ii];
                    if (pos < 0 || pos + len > rebuilt.Length || pos - dist < 0)
                    {
                        divergedAt = pos;
                        divergedInstr = ii;
                        Console.WriteLine($"越界指令 #{ii}: type={type} pos={pos} len={len} dist={dist}");
                        break;
                    }

                    if (type == 0)
                    {
                        rebuilt[pos] = lits[litIndex++].Value;
                        continue;
                    }

                    for (var i = 0; i < len; i++) rebuilt[pos + i] = rebuilt[pos + i - dist];

                    // 逐指令增量对比（分歧指令 = 刚执行完就首次不一致的那条）
                    for (var p = pos; p < pos + len; p++)
                    {
                        if (rebuilt[p] != main[p])
                        {
                            divergedAt = p;
                            divergedInstr = ii;
                            break;
                        }
                    }
                }

                if (divergedAt < 0)
                {
                    // 全量兜底对比（末尾字面量等）
                    for (var p = 0; p < main.Length; p++)
                    {
                        if (rebuilt[p] != main[p]) { divergedAt = p; break; }
                    }
                }

                var tag = useMatch ? "稠密" : "稀疏";
                if (divergedAt < 0)
                {
                    Console.WriteLine($"{tag}形态（{written} B，{trace.Count} 条指令）：重放与编码器残差一致 → 分歧在位流或解码器");
                }
                else
                {
                    Console.WriteLine($"{tag}形态（{written} B）：重放首差在域位置 {divergedAt}（x={divergedAt % mainWidth}, y={divergedAt / mainWidth}），分歧指令 #{divergedInstr}");
                    for (var j = Math.Max(0, divergedInstr - 3); j <= Math.Min(trace.Count - 1, divergedInstr + 2); j++)
                    {
                        var t = trace[j];
                        Console.WriteLine($"  指令 #{j}: type={t.Type} pos={t.Pos}（x={t.Pos % mainWidth},y={t.Pos / mainWidth}） len={t.Len} dist={t.Dist}{(j == divergedInstr ? "  ← 分歧" : "")}");
                    }
                }
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-pmode", StringComparison.Ordinal))
        {
            // PhotoLike 模式分布取证：判据 × 抽样步长四组合在各语料上的模式分布与体积对照
            foreach (var useMatch in new[] { true, false })
            foreach (var step in new[] { 1, 2 })
            {
                foreach (var profile in new[] { TestCorpusProfile.PhotoLike, TestCorpusProfile.UiLowEntropy })
                {
                    var rgba = TestCorpus.Build(profile, 1920, 1080, 0xBEEF);
                    var bound = ImgCs.ImageCodec.GetMaxEncodedSize(1920, 1080, ImgCs.ImageFormat.Webp, null);
                    var encoded = new byte[bound];
                    ImgCs.Codecs.Webp.Vp8lEncoder.LastPredictorModeGrid = new int[120 * 68];
                    ImgCs.Codecs.Webp.Vp8lEncoder.TryEncodeSingle(rgba, 1920, 1080, 1920 * 4, encoded, 1, useMatch, step, out var written, out _);
                    var grid = ImgCs.Codecs.Webp.Vp8lEncoder.LastPredictorModeGrid;
                    ImgCs.Codecs.Webp.Vp8lEncoder.LastPredictorModeGrid = null;
                    var histogram = new Dictionary<int, int>();
                    foreach (var m in grid) { var c = histogram.TryGetValue(m, out var n) ? n : 0; histogram[m] = c + 1; }
                    var st = ImgCs.Codecs.Webp.Vp8lEncoder.LastStats;
                    Console.WriteLine($"{profile}（{(useMatch ? "匹配" : "幅度")}判据/步长{step}）: {written} B，字面量 {st.Literals}，{string.Join("、", histogram.OrderBy(kv => kv.Key).Select(kv => $"mode{kv.Key}={kv.Value}"))}");
                }
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-coord", StringComparison.Ordinal))
        {
            // R7 取证（e1de835 指定）：字面量来源坐标统计。随机段应解释 259,200 个字面量，
            // 底色区多出的部分即撕裂载体；按残差值区分「匹配器缺陷（残差 0 未走匹配）」
            // 与「预测缺陷（残差非 0）」，按周期内偏移看撕裂的空间形态。
            const int width = 1920;
            const int height = 1080;
            var rgba = TestCorpus.Build(TestCorpusProfile.UiLowEntropy, width, height, 0xBEEF);
            var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Webp, null);
            var encoded = new byte[bound];
            ImgCs.Codecs.Webp.Vp8lEncoder.LiteralTrace = new List<(int Position, uint Value)>();
            ImgCs.Codecs.Webp.Vp8lEncoder.LastPredictorModeGrid = new int[((width + 15) / 16) * ((height + 15) / 16)];
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, encoded, out var written, out _);
            var trace = ImgCs.Codecs.Webp.Vp8lEncoder.LiteralTrace;
            var grid = ImgCs.Codecs.Webp.Vp8lEncoder.LastPredictorModeGrid;
            ImgCs.Codecs.Webp.Vp8lEncoder.LiteralTrace = null;
            ImgCs.Codecs.Webp.Vp8lEncoder.LastPredictorModeGrid = null;

            var inRandom = 0;
            var flatZero = 0; // 底色区、残差 0：匹配器放过的零残差
            var flatNonZero = 0; // 底色区、残差非 0：预测缺陷
            var flatOffsetBuckets = new int[16]; // 周期内偏移 128..1023 分 16 桶（每桶 56 像素）
            var flatBlockX = new int[16]; // 块内 x%16 热点
            var flatBlockY = new int[16]; // 块内 y%16 热点
            foreach (var (p, v) in trace)
            {
                var cyc = p % 1024;
                if (cyc < 128)
                {
                    inRandom++;
                    continue;
                }

                if (v == 0) flatZero++;
                else flatNonZero++;
                flatOffsetBuckets[Math.Min(15, (cyc - 128) * 16 / 896)]++;
                flatBlockX[p % width % 16]++;
                flatBlockY[p / width % 16]++;
            }

            Console.WriteLine($"总字面量 {trace.Count}（随机段 {inRandom}、底色区 {flatZero + flatNonZero}）");
            Console.WriteLine($"底色区构成：残差0（匹配器放过）{flatZero}、残差非0（预测缺陷）{flatNonZero}");
            Console.WriteLine("周期内偏移分布（桶宽 56 像素，自随机段尾起）：" + string.Join(",", flatOffsetBuckets));
            Console.WriteLine("块内 x%16 热点：" + string.Join(",", flatBlockX));
            Console.WriteLine("块内 y%16 热点：" + string.Join(",", flatBlockY));

            // 残差值 top8：区分「常量偏差」（模式选择系统误差）与「随机值」（邻居被随机污染）；只统计底色区
            var valueCounts = new Dictionary<uint, int>();
            foreach (var (p, v) in trace) if (v != 0 && p % 1024 >= 128) { var c = valueCounts.TryGetValue(v, out var n) ? n : 0; valueCounts[v] = c + 1; }
            Console.WriteLine("非零残差 top8：" + string.Join("、", valueCounts.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"0x{kv.Key:X8}×{kv.Value}")));

            // 样例行：y=100 的底色区字面量前 24 个（x、距下一随机段起点距离、残差）
            Console.WriteLine("样例行 y=100（x, 距下段, 残差）：" + string.Join(" ", trace.Where(t => t.Position / width == 100 && t.Position % 1024 >= 128).Take(24).Select(t => $"({t.Position % width},{((t.Position / 1024 + 1) * 1024 - t.Position)},{t.Value:X8})")));

            // 相邻行对照 + 块模式：y=99..102 各行底色区字面量分簇；块行 6（y 96..111）的每块模式
            for (var y = 99; y <= 102; y++)
            {
                var rowLits = trace.Where(t => t.Position / width == y && t.Position % 1024 >= 128).ToArray();
                var clusters = "";
                var runStart = -1;
                for (var i = 0; i <= rowLits.Length; i++)
                {
                    var end = i == rowLits.Length || (i > 0 && rowLits[i].Position - rowLits[i - 1].Position > 1);
                    if (end && runStart >= 0)
                    {
                        clusters += $"[{rowLits[runStart].Position % width}..{rowLits[i - 1].Position % width}]";
                        runStart = -1;
                    }

                    if (i < rowLits.Length && runStart < 0) runStart = i;
                }

                Console.WriteLine($"y={y}: 底色区字面量 {rowLits.Length} 个，簇 {clusters}");
            }

            if (grid is not null)
            {
                var blocksWide = (width + 15) / 16;
                var row6 = "";
                for (var bx = 30; bx < 42; bx++) row6 += grid[6 * blocksWide + bx] + ",";
                Console.WriteLine($"块行 6（y 96..111）块列 30..41 模式：{row6}");
                var row6All = "";
                for (var bx = 14; bx < 26; bx++) row6All += grid[6 * blocksWide + bx] + ",";
                Console.WriteLine($"块行 6（y 96..111）块列 14..25 模式：{row6All}");
                var histogram = new Dictionary<int, int>();
                foreach (var m in grid) { var c = histogram.TryGetValue(m, out var n) ? n : 0; histogram[m] = c + 1; }
                Console.WriteLine("全图模式分布：" + string.Join("、", histogram.OrderBy(kv => kv.Key).Select(kv => $"mode{kv.Key}={kv.Value}块")));
            }

            return 0;
        }

        if (string.Equals(kernel, "webp-debug", StringComparison.Ordinal))
        {
            WebpDebugProbe.Run();
            return 0;
        }

        if (string.Equals(kernel, "webp-size", StringComparison.Ordinal))
        {
            // 体积域探针：扫描哈希链深度对五形态体积的影响（R7 的 UiLow 1.369× / TextLike 1.50× 缺口）
            WebpSizeProbe.Run();
            return 0;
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

        if (string.Equals(kernel, "crc32", StringComparison.Ordinal))
        {
            // 8 MB 数据：当前生产实现吞吐（剖面显示 Crc32.Compute 占 PNG 解码主线程 9.39%）。
            // 切片 by-8 曾试 3.85–4.14×，但改回同一进程与逐字节版对比只得 0.84–1.06×，
            // 差异归因于 JIT/机器状态而非写法，按纪律未采纳（BL-9）。
            var data = new byte[1 << 23];
            new Random(41).NextBytes(data);
            uint crcSink = 0;
            var slice = CaseRunner.MeasureKernel(new ActionKernelCase("crc32.slice16", () =>
            {
                crcSink = ImgCs.Core.Crc32.Compute(data);
            }));
            var bytewise = CaseRunner.MeasureKernel(new ActionKernelCase("crc32.bytewise", () =>
            {
                crcSink = ImgCs.Core.Crc32.ComputeBytewise(data);
            }));
            Console.WriteLine($"crc32 8MB slice16 {slice:F4} ms（{(8.0 * 1024 * 1024) / (slice * 1e6):F2} GB/s）| bytewise {bytewise:F4} ms（{(8.0 * 1024 * 1024) / (bytewise * 1e6):F2} GB/s）| 加速 {bytewise / slice:F2}x | 结果一致={ImgCs.Core.Crc32.Compute(data) == ImgCs.Core.Crc32.ComputeBytewise(data)} result=0x{crcSink:X8}");
            return 0;
        }

        if (string.Equals(kernel, "crc32-cold", StringComparison.Ordinal))
        {
            return CrcColdProbe.Run();
        }

        if (string.Equals(kernel, "crc-shape", StringComparison.Ordinal))
        {
            return CrcShapeProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "crc-chunked", StringComparison.Ordinal))
        {
            return CrcChunkProbe.Run(streamPath);
        }

        if (string.Equals(kernel, "zlib-levels", StringComparison.Ordinal))
        {
            return ZlibLevelProbe.Run();
        }

        if (string.Equals(kernel, "deflate-gate", StringComparison.Ordinal))
        {
            return DeflateGateProbe.Run();
        }

        if (string.Equals(kernel, "jpeg-fdct-pmaddwd", StringComparison.Ordinal))
        {
            return JpegFdctPmaddwdProbe.Run();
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

        if (string.Equals(kernel, "jpeg-chroma444", StringComparison.Ordinal))
        {
            // 整帧 4:4:4 色度采样：1920/8 × 1080/8 = 240 × 135 块，Cb 与 Cr 各一遍
            const int width = 1920;
            const int height = 1080;
            var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
            var block = new int[64];
            var blocksX = width / 8;
            var blocksY = height / 8;

            var scalar444 = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.chroma444.scalar", () =>
            {
                for (var by = 0; by < blocksY; by++)
                {
                    for (var bx = 0; bx < blocksX; bx++)
                    {
                        var offset = (by * 8 * width * 4) + (bx * 8 * 4);
                        ImgCs.Codecs.Jpeg.Kernels.ChromaSample.SampleBlock444(rgba.AsSpan(offset), width * 4, block, false);
                        ImgCs.Codecs.Jpeg.Kernels.ChromaSample.SampleBlock444(rgba.AsSpan(offset), width * 4, block, true);
                    }
                }
            }));
            var simd444 = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.chroma444.vector128", () =>
            {
                for (var by = 0; by < blocksY; by++)
                {
                    for (var bx = 0; bx < blocksX; bx++)
                    {
                        var offset = (by * 8 * width * 4) + (bx * 8 * 4);
                        ImgCs.Codecs.Jpeg.Kernels.ChromaSample.SampleBlock444Vector128(rgba.AsSpan(offset), width * 4, block, false);
                        ImgCs.Codecs.Jpeg.Kernels.ChromaSample.SampleBlock444Vector128(rgba.AsSpan(offset), width * 4, block, true);
                    }
                }
            }));
            var speedup444 = scalar444 / simd444;
            Console.WriteLine($"jpeg.chroma444 scalar={scalar444:F4} ms vector128={simd444:F4} ms speedup={speedup444:F2}x blocks={blocksX * blocksY * 2}");
            Console.WriteLine(speedup444 >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return speedup444 >= 1.3 ? 0 : 1;
        }

        if (string.Equals(kernel, "jpeg-chroma", StringComparison.Ordinal))
        {
            // 整帧色度采样（4:2:0）：块覆盖 16×16 像素，Cb 与 Cr 各一遍
            const int width = 1920;
            const int height = 1080;
            var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
            var block = new int[64];
            var blocksX = width / 16;
            var blocksY = height / 16;

            var chromaScalar = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.chroma.scalar", () =>
            {
                for (var by = 0; by < blocksY; by++)
                {
                    for (var bx = 0; bx < blocksX; bx++)
                    {
                        var offset = (by * 16 * width * 4) + (bx * 16 * 4);
                        ImgCs.Codecs.Jpeg.Kernels.ChromaSample.SampleBlock(rgba.AsSpan(offset), width * 4, block, false);
                        ImgCs.Codecs.Jpeg.Kernels.ChromaSample.SampleBlock(rgba.AsSpan(offset), width * 4, block, true);
                    }
                }
            }));
            var chromaSimd = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.chroma.vector128", () =>
            {
                for (var by = 0; by < blocksY; by++)
                {
                    for (var bx = 0; bx < blocksX; bx++)
                    {
                        var offset = (by * 16 * width * 4) + (bx * 16 * 4);
                        ImgCs.Codecs.Jpeg.Kernels.ChromaSample.SampleBlockVector128(rgba.AsSpan(offset), width * 4, block, false);
                        ImgCs.Codecs.Jpeg.Kernels.ChromaSample.SampleBlockVector128(rgba.AsSpan(offset), width * 4, block, true);
                    }
                }
            }));
            var chromaSpeedup = chromaScalar / chromaSimd;
            Console.WriteLine($"jpeg.chroma scalar={chromaScalar:F4} ms vector128={chromaSimd:F4} ms speedup={chromaSpeedup:F2}x blocks={blocksX * blocksY * 2}");
            Console.WriteLine(chromaSpeedup >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return chromaSpeedup >= 1.3 ? 0 : 1;
        }

        if (string.Equals(kernel, "jpeg-sample", StringComparison.Ordinal))
        {
            // 整帧亮度采样：1920×1080 按 8×8 块切分，共 135×240 块
            const int width = 1920;
            const int height = 1080;
            var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
            var block = new int[64];

            var sampleScalar = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.sample.scalar", () =>
            {
                for (var by = 0; by < height; by += 8)
                {
                    for (var bx = 0; bx < width; bx += 8)
                    {
                        ImgCs.Codecs.Jpeg.Kernels.LumaSample.SampleBlock(rgba.AsSpan(by * width * 4 + bx * 4), width * 4, block);
                    }
                }
            }));
            var sampleSimd = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.sample.vector128", () =>
            {
                for (var by = 0; by < height; by += 8)
                {
                    for (var bx = 0; bx < width; bx += 8)
                    {
                        ImgCs.Codecs.Jpeg.Kernels.LumaSample.SampleBlockVector128(rgba.AsSpan(by * width * 4 + bx * 4), width * 4, block);
                    }
                }
            }));
            var sampleSpeedup = sampleScalar / sampleSimd;
            Console.WriteLine($"jpeg.sample scalar={sampleScalar:F4} ms vector128={sampleSimd:F4} ms speedup={sampleSpeedup:F2}x blocks={(width / 8) * (height / 8)}");
            Console.WriteLine(sampleSpeedup >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return sampleSpeedup >= 1.3 ? 0 : 1;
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

        if (string.Equals(kernel, "jpeg-color", StringComparison.Ordinal))
        {
            const int width = 1920;
            const int rows = 1080;
            var random = new Random(17);
            var luma = new byte[width];
            var cb = new byte[width];
            var cr = new byte[width];
            random.NextBytes(luma);
            random.NextBytes(cb);
            random.NextBytes(cr);
            var rgbaOut = new byte[width * 4];

            var current = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.color.current", () =>
            {
                for (var row = 0; row < rows; row++) ImgCs.Codecs.Jpeg.Kernels.ColorConvert.YCbCrToRgbaVector256(luma, cb, cr, rgbaOut, width);
            }));
            var packed = CaseRunner.MeasureKernel(new ActionKernelCase("jpeg.color.packed", () =>
            {
                for (var row = 0; row < rows; row++) ImgCs.Codecs.Jpeg.Kernels.ColorConvert.YCbCrToRgbaPacked(luma, cb, cr, rgbaOut, width);
            }));
            var colorSpeedup = current / packed;
            Console.WriteLine($"jpeg.color current={current:F4} ms packed={packed:F4} ms speedup={colorSpeedup:F2}x");
            Console.WriteLine(colorSpeedup >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
            return colorSpeedup >= 1.3 ? 0 : 1;
        }

        if (string.Equals(kernel, "jpeg-upsample", StringComparison.Ordinal))
        {
            // 4:2:0 上采样两档对拍：1080 行（判定语料高度）× 960 源宽。
            const int chromaWidth = 960;
            const int rows = 1080;
            var random = new Random(23);
            var above = new byte[chromaWidth + 16];
            var current = new byte[chromaWidth + 16];
            var below = new byte[chromaWidth + 16];
            random.NextBytes(above);
            random.NextBytes(current);
            random.NextBytes(below);
            var wide = new byte[chromaWidth * 2 + 16];

            var h128 = CaseRunner.MeasureKernel(new ActionKernelCase("upsample.h128", () =>
            {
                for (var r = 0; r < rows; r++)
                {
                    ImgCs.Codecs.Jpeg.Kernels.Upsample.Horizontal2Vector128(current.AsSpan(0, chromaWidth), wide);
                }
            }));
            var h256 = CaseRunner.MeasureKernel(new ActionKernelCase("upsample.h256", () =>
            {
                for (var r = 0; r < rows; r++)
                {
                    ImgCs.Codecs.Jpeg.Kernels.Upsample.Horizontal2Vector256(current.AsSpan(0, chromaWidth), wide);
                }
            }));
            var v128 = CaseRunner.MeasureKernel(new ActionKernelCase("upsample.v128", () =>
            {
                for (var r = 0; r < rows; r++)
                {
                    ImgCs.Codecs.Jpeg.Kernels.Upsample.VerticalRowVector128(
                        above.AsSpan(0, chromaWidth), current.AsSpan(0, chromaWidth), below.AsSpan(0, chromaWidth), (r & 1) == 0, wide);
                }
            }));
            var v256 = CaseRunner.MeasureKernel(new ActionKernelCase("upsample.v256", () =>
            {
                for (var r = 0; r < rows; r++)
                {
                    ImgCs.Codecs.Jpeg.Kernels.Upsample.VerticalRowVector256(
                        above.AsSpan(0, chromaWidth), current.AsSpan(0, chromaWidth), below.AsSpan(0, chromaWidth), (r & 1) == 0, wide);
                }
            }));

            var parityH = new byte[chromaWidth * 2];
            var parityH2 = new byte[chromaWidth * 2];
            ImgCs.Codecs.Jpeg.Kernels.Upsample.Horizontal2Vector128(current.AsSpan(0, chromaWidth), parityH);
            ImgCs.Codecs.Jpeg.Kernels.Upsample.Horizontal2Vector256(current.AsSpan(0, chromaWidth), parityH2);
            var parityV = new byte[chromaWidth];
            var parityV2 = new byte[chromaWidth];
            ImgCs.Codecs.Jpeg.Kernels.Upsample.VerticalRowVector128(
                above.AsSpan(0, chromaWidth), current.AsSpan(0, chromaWidth), below.AsSpan(0, chromaWidth), true, parityV);
            ImgCs.Codecs.Jpeg.Kernels.Upsample.VerticalRowVector256(
                above.AsSpan(0, chromaWidth), current.AsSpan(0, chromaWidth), below.AsSpan(0, chromaWidth), true, parityV2);
            var same = parityH.AsSpan().SequenceEqual(parityH2) && parityV.AsSpan().SequenceEqual(parityV2);
            Console.WriteLine($"jpeg.upsample h128={h128:F4} h256={h256:F4} ({h128 / h256:F2}x) | v128={v128:F4} v256={v256:F4} ({v128 / v256:F2}x) | 逐字节一致={same}");

            // 判定语料的实际采样因子：只有 MaxH != 色度 H 时才会上采样
            const int width = 1920;
            const int height = 1080;
            foreach (var profile in new[] { TestCorpusProfile.PhotoLike, TestCorpusProfile.WhiteNoise })
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
                using var stream = new MemoryStream();
                image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85 });
                var bytes = stream.ToArray();
                var sampling = new List<int>();
                for (var p = 2; p + 12 < bytes.Length;)
                {
                    if (bytes[p] != 0xFF) { p++; continue; }
                    var marker = bytes[p + 1];
                    if (marker == 0xD8 || marker == 0xD9 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { p += 2; continue; }
                    var length = (bytes[p + 2] << 8) | bytes[p + 3];
                    if (marker is 0xC0 or 0xC1 or 0xC2)
                    {
                        var count = bytes[p + 9];
                        for (var k = 0; k < count; k++) sampling.Add(bytes[p + 11 + k * 3]);
                        break;
                    }

                    p += 2 + length;
                }

                var factors = string.Join(" / ", sampling.Select(s => $"{s >> 4}x{s & 15}"));
                Console.WriteLine($"jpeg.upsample {profile} 采样因子 {factors}");
            }

            return same ? 0 : 1;
        }

        if (string.Equals(kernel, "crc-bits", StringComparison.Ordinal))
        {
            // 诊断：SIMD 位反转与逐字节位运算的语义对比
            var sample = new byte[16];
            for (var i = 0; i < 16; i++) sample[i] = (byte)(i * 17 + 1);
            var raw = System.Runtime.Intrinsics.Vector128.Create(sample);
            var simd = ImgCs.Core.Crc32.ReverseBitsInBytes(raw);
            var simdBytes = new byte[16];
            System.Runtime.InteropServices.MemoryMarshal.Cast<byte, System.Runtime.Intrinsics.Vector128<byte>>(simdBytes.AsSpan())[0] = simd;
            var table = new byte[16];
            for (var i = 0; i < 16; i++) table[i] = (byte)(ImgCs.Core.Crc32.ReverseBits((uint)sample[i]) >> 24);
            Console.WriteLine($"输入 {BitConverter.ToString(sample)}");
            Console.WriteLine($"SIMD {BitConverter.ToString(simdBytes)}");
            Console.WriteLine($"表算 {BitConverter.ToString(table)}");
            Console.WriteLine($"一致={simdBytes.AsSpan().SequenceEqual(table)}");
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

        if (!string.Equals(kernel, "idct", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"未知的内核沙盒：{kernel}（可选：idct、idct-fast、fdct、png-paeth、pixelops、jpeg-color）");
            return ExitUsage;
        }

        var scalar = CaseRunner.MeasureKernel(new IdctBatchScalarKernel(), warmup: 3, iterations: 21);
        var vector256 = CaseRunner.MeasureKernel(new IdctBatchVector256Kernel(), warmup: 3, iterations: 21);
        var vector128 = CaseRunner.MeasureKernel(new IdctBatchVector128Kernel(), warmup: 3, iterations: 21);
        var speedup = scalar / vector256;
        Console.WriteLine($"jpeg.idct.batch scalar={scalar:F4} ms vector128={vector128:F4} ms vector256={vector256:F4} ms speedup={speedup:F2}x");
        Console.WriteLine(speedup >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
        return speedup >= 1.3 ? 0 : 1;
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
                var ok = ImgCs.ImageCodec.TryDecodeInto(data, destination, stride, out _, out var error);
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
        Console.Error.WriteLine("  --selfcheck <sentinel|timing|corpus|oracle|all>");
        Console.Error.WriteLine("  --matrix [宽 高] [--all-sizes] [--format <JPEG|PNG|GIF|WebP|BMP|TIFF|TGA|PBM|QOI>] [--from-streams] [--quick] [键名过滤]");
        Console.Error.WriteLine("  --matrix --corpus external [--format <格式>] [--quick]  （真实图观察口径，不进判定）");
        Console.Error.WriteLine("  --kernel idct");
        Console.Error.WriteLine("  --fuzz <jpeg|png|gif|bmp|tga|tiff|qoi|pbm|webp> <分钟>");
        Console.Error.WriteLine("  --profile <格式> <秒>");
        Console.Error.WriteLine("  --bdn [BenchmarkDotNet 过滤参数]（工具链暂不支持 net11，见 perf-budgets 2.1）");
    }
}

file static class GifPaletteExpandProbe
{
    // 与 src 的生产形态同构：每像素一次 32 位查表、一次 32 位写
    public static void Scalar(byte[] indices, int width, int rows, uint[] table, byte[] destination)
    {
        ref var targetRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(destination.AsSpan());
        ref var tableRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(table.AsSpan());
        ref var sourceRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(indices.AsSpan());
        for (var row = 0; row < rows; row++)
        {
            var first = row * width;
            for (var x = 0; x < width; x++)
            {
                var color = System.Runtime.CompilerServices.Unsafe.Add(ref tableRef, System.Runtime.CompilerServices.Unsafe.Add(ref sourceRef, first + x));
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref targetRef, (first + x) * 4), color);
            }
        }
    }

    // AVX2 gather：8 像素一批
    public static unsafe void Gather(byte[] indices, int width, int rows, uint[] table, byte[] destination)
    {
        ref var targetRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(destination.AsSpan());
        ref var sourceRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(indices.AsSpan());
        fixed (uint* tablePtr = &System.Runtime.InteropServices.MemoryMarshal.GetReference(table.AsSpan()))
        {
            for (var row = 0; row < rows; row++)
            {
                var first = row * width;
                var x = 0;
                for (; x + 8 <= width; x += 8)
                {
                    ulong rawValue = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<ulong>(
                        ref System.Runtime.CompilerServices.Unsafe.Add(ref sourceRef, first + x));
                    var rawUlong = System.Runtime.Intrinsics.Vector128.Create(rawValue);
                    var raw = System.Runtime.CompilerServices.Unsafe.BitCast<System.Runtime.Intrinsics.Vector128<ulong>, System.Runtime.Intrinsics.Vector128<byte>>(rawUlong);
                    var index = System.Runtime.Intrinsics.X86.Avx2.ConvertToVector256Int32(raw);
                    System.Runtime.Intrinsics.Vector256<uint> pixels = System.Runtime.Intrinsics.X86.Avx2.GatherVector256(tablePtr, index, 4);
                    System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref targetRef, (first + x) * 4), pixels);
                }

                for (; x < width; x++)
                {
                    var color = table[System.Runtime.CompilerServices.Unsafe.Add(ref sourceRef, first + x)];
                    System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref targetRef, (first + x) * 4), color);
                }
            }
        }
    }
}
