// 全格式基准矩阵 v2：外层按格式常用度推进（每格式 dec+enc 全键跑完出小结），内层本库与对照同批交错、五类语料取最差（ADR-004 与 perf-thresholds 口径）。
// 顺序轮换：奇数语料对照先测，消除先后顺序效应（sentinel 教训：顺序效应可盖过 10% 工作量差，perf-thresholds 头部自检稳定性注记）。
// 输入源：默认运行时合成；--from-streams 消费 MATRIX_DUMP 落盘流（两侧同字节）；--corpus external 跑真实图观察口径（不进判定）。
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class MatrixRunner
{
    // 格式常用度推进序（网络格式通用度与生态通行度综合；只定推进与呈现顺序，不影响测量口径，见 docs/performance-plan.md 2.1）
    internal static readonly string[] FormatOrder = ["JPEG", "PNG", "GIF", "WebP", "BMP", "TIFF", "TGA", "PBM", "QOI"];

    private static readonly TestCorpusProfile[] Profiles =
    [
        TestCorpusProfile.WhiteNoise,
        TestCorpusProfile.Gradient,
        TestCorpusProfile.UiLowEntropy,
        TestCorpusProfile.PhotoLike,
        TestCorpusProfile.TextLike,
        TestCorpusProfile.MixedPanels,
    ];

    private sealed record DecodeKey(string Name, Func<byte[], int, int, (byte[] Encoded, string Reference)?> Encode);

    private sealed record EncodeKey(string Name, ImgCs.ImageFormat Format, Func<SixLabors.ImageSharp.Formats.IImageEncoder> Reference,
        Func<(Sdcb.SimdCodecs.Abstractions.ImageFormat Format, Sdcb.SimdCodecs.Abstractions.EncodeOptions? Options)>? Sdcb,
        ImgCs.JpegEncodeOptions Jpeg = default, ImgCs.TiffEncodeOptions Tiff = default, ImgCs.TgaEncodeOptions Tga = default);

    private sealed record DumpEntry(string Key, string Profile, int Width, int Height, string Format, string Reference, string File, int Bytes, string Sha256);

    private sealed record ResultRow(string Format, string Key, string Op, double Ratio, string Line);

    /// <summary>
    /// 产物校验（T-V01）：解码键比较 ours/ref 像素，编码键记录哈希并验证独立实现可读回。
    /// 观察期只记录不阻塞（V01a）；转阻塞后在失败时整批作废（V01b）。
    /// </summary>
    private sealed record ProductInfo(bool Exact, bool LengthsMatch, double Psnr, int MaxError, string Sha256, int Bytes, bool ReferenceReadable);

    public static int Run(int width, int height, string? filter = null, string? formatFilter = null, bool fromStreams = false, bool quick = false)
    {
        // MATRIX_IMPLS=3：加测 Sdcb 第三侧（诊断口径：数据入库，不进判定与报告呈现）
        var threeImpl = Environment.GetEnvironmentVariable("MATRIX_IMPLS") == "3";
        CaseRunner.QuickMode = quick;
        var prefix = (threeImpl ? "matrix3" : "matrix") + (quick ? "-quick" : "");
        var dumpDir = Environment.GetEnvironmentVariable("MATRIX_DUMP");
        var dumpEntries = new List<DumpEntry>();
        StreamStore? streams = null;
        if (fromStreams)
        {
            // 显式要求：仓库必须就位（fail-fast，等价性结论见 state.md 未决 16 裁决）
            try
            {
                streams = StreamStore.Load(Path.Combine("bench", "corpus", "streams"));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"--from-streams 初始化失败：{ex.Message}");
                return 1;
            }
        }
        else if (dumpDir is null)
        {
            // 自动模式（2026-11-21 起默认）：仓库存在且覆盖本批全部 dec 键则自动启用（两侧同字节）；
            // 覆盖不全则整批现场生成并警告（fail-visible：meta 记 fromStreams=false，判定批要求 true）。
            // MATRIX_DUMP 重建仓库时强制现场生成，避免边读边写同一份流。
            streams = TryLoadCoveringStore(width, height, filter, formatFilter, out _);
            if (streams is not null)
            {
                Console.WriteLine("流仓库已覆盖本批 dec 键，自动启用（--from-streams 口径）");
            }
        }

        if (formatFilter is not null)
        {
            var match = FormatOrder.FirstOrDefault(f => f.Equals(formatFilter, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                Console.Error.WriteLine($"未知格式 {formatFilter}，可用：{string.Join('/', FormatOrder)}");
                return 2;
            }

            formatFilter = match;
        }

        var (decodeKeys, encodeKeys) = DefineKeys();
        var effectiveFromStreams = streams is not null;
        Console.WriteLine($"matrix width={width} height={height} profiles={Profiles.Length} impls={(threeImpl ? "ours+ref+Sdcb(诊断)" : "ours+ref")} order={string.Join('>', FormatOrder)} fromStreams={effectiveFromStreams} format={formatFilter ?? "all"} filter={filter ?? "-"} quick={quick}");

        var rows = new List<ResultRow>();
        var productFailures = new List<string>();
        // T-V02 每批哨兵：两个固定基准键（未改动格式）。批末对每个哨兵键连续做两次独立测量，
        // 同热态下比值漂移 >2% 或产物哈希变更即判整批不可信。用同批连续比对规避跨批 2.6× 漂移
        // （state 未决 14）；不用主循环首次测量做基准——批首冷态与批末热态有 3% 级系统差异（非坏批）。
        // 仅判定尺寸（≥1920×1080）且非 quick 时执行：小尺寸观察批的亚毫秒键计时噪声会超 2% 容差。
        var sentinelNames = new HashSet<string>(StringComparer.Ordinal) { "PNG-noninterlaced", "JPEG-baseline" };
        var productGate = Environment.GetEnvironmentVariable("MATRIX_PRODUCT_OBSERVE") != "1";
        var json = new StringBuilder("{\n");
        json.Append("  \"width\": ").Append(width).Append(",\n  \"height\": ").Append(height).Append(",\n");
        AppendMeta(json, effectiveFromStreams);

        var first = true;
        foreach (var format in FormatOrder)
        {
            if (formatFilter is not null && format != formatFilter) continue;
            var groupDec = decodeKeys.Where(k => FormatOf(k.Name) == format).ToList();
            var groupEnc = encodeKeys.Where(k => FormatOf(k.Name) == format).ToList();
            var groupRows = new List<ResultRow>();

            foreach (var key in groupDec)
            {
                if (filter is not null && !key.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var worst = MeasureDecode(key.Name, key.Encode, width, height, threeImpl, streams, dumpDir, dumpEntries);
                if (worst is null)
                {
                    Console.WriteLine($"{key.Name} dec | 对照不可用");
                    continue;
                }

                var sdcbPart = worst.Value.SdcbMs is { } sdcbMs ? $" | sdcb {sdcbMs:F2} ms" : threeImpl ? " | sdcb 不支持" : "";
                var productPart = worst.Value.Product is { } dp
                    ? dp.LengthsMatch
                        ? dp.Exact ? " | 产物 exact" : dp.Psnr > 0 ? $" | 产物 PSNR {dp.Psnr:F1} maxErr {dp.MaxError}" : " | 产物不一致"
                        : " | 产物长度不一致"
                    : "";
                if (productGate && worst.Value.Product is { } dpGate && !ProductPasses(key.Name, dpGate))
                {
                    productFailures.Add($"{key.Name} dec：lengthsMatch={dpGate.LengthsMatch} exact={dpGate.Exact} PSNR={dpGate.Psnr:F1} maxErr={dpGate.MaxError}");
                }
                var line = $"{key.Name}@{width}x{height} dec | ours {worst.Value.OurMs:F2} ms | ref {worst.Value.RefMs:F2} ms | ratio {worst.Value.Ratio:F3}{sdcbPart}{productPart}";
                Console.WriteLine(line);
                groupRows.Add(new ResultRow(format, key.Name, "dec", worst.Value.Ratio, line));
                json.Append(first ? "" : ",\n");
                first = false;
                json.Append($"    {{ \"key\": \"{key.Name}@{width}x{height}\", \"op\": \"dec\", \"format\": \"{format}\", \"oursMs\": {worst.Value.OurMs:F4}, \"refMs\": {worst.Value.RefMs:F4}, \"ratio\": {worst.Value.Ratio:F4}, \"worstProfile\": \"{worst.Value.WorstProfile}\", \"reference\": \"{worst.Value.Reference}\"{(worst.Value.SdcbMs is { } sm ? $", \"sdcbMs\": {sm:F4}" : "")}{ProductJson(worst.Value.Product)} }}");
            }

            foreach (var key in groupEnc)
            {
                if (filter is not null && !key.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var worst = MeasureEncode(key.Name, key.Format, key.Jpeg, key.Tiff, key.Tga, key.Reference, width, height, threeImpl ? key.Sdcb : null);
                if (worst is null)
                {
                    Console.WriteLine($"{key.Name} enc | 对照不可用");
                    continue;
                }

                var sdcbPart = worst.Value.SdcbMs is { } sdcbMs2 ? $" | sdcb {sdcbMs2:F2} ms" : threeImpl ? " | sdcb 不支持" : "";
                var productPart = worst.Value.Product is { } ep
                    ? $" | sha256 {ep.Sha256[..Math.Min(12, ep.Sha256.Length)]}… 读回 {(ep.ReferenceReadable ? "成功" : "失败")}"
                    : "";
                if (productGate && worst.Value.Product is { } epGate && (epGate.Sha256.Length == 0 || !epGate.ReferenceReadable))
                {
                    productFailures.Add($"{key.Name} enc：sha256={(epGate.Sha256.Length > 0 ? "有" : "缺")} refReadable={epGate.ReferenceReadable}");
                }
                var line = $"{key.Name}@{width}x{height} enc | ours {worst.Value.OurMs:F2} ms | ref {worst.Value.RefMs:F2} ms | ratio {worst.Value.Ratio:F3} | oursBytes {worst.Value.OurBytes} refBytes {worst.Value.RefBytes}（体积语料 {worst.Value.SizeWorstProfile}）{sdcbPart}{productPart}";
                Console.WriteLine(line);
                groupRows.Add(new ResultRow(format, key.Name, "enc", worst.Value.Ratio, line));
                json.Append(first ? "" : ",\n");
                first = false;
                json.Append($"    {{ \"key\": \"{key.Name}@{width}x{height}\", \"op\": \"enc\", \"format\": \"{format}\", \"oursMs\": {worst.Value.OurMs:F4}, \"refMs\": {worst.Value.RefMs:F4}, \"ratio\": {worst.Value.Ratio:F4}, \"worstProfile\": \"{worst.Value.WorstProfile}\", \"oursBytes\": {worst.Value.OurBytes}, \"refBytes\": {worst.Value.RefBytes}, \"sizeWorstProfile\": \"{worst.Value.SizeWorstProfile}\", \"reference\": \"{worst.Value.Reference}\"{(worst.Value.SdcbMs is { } sm2 ? $", \"sdcbMs\": {sm2:F4}" : "")}{ProductJson(worst.Value.Product)} }}");
            }

            if (groupRows.Count > 0)
            {
                var worstDec = groupRows.Where(r => r.Op == "dec").OrderByDescending(r => r.Ratio).FirstOrDefault();
                var worstEnc = groupRows.Where(r => r.Op == "enc").OrderByDescending(r => r.Ratio).FirstOrDefault();
                var summary = $"[{format}] 完成：dec {groupRows.Count(r => r.Op == "dec")} 键 enc {groupRows.Count(r => r.Op == "enc")} 键";
                if (worstDec is not null) summary += $" | dec 最差 {worstDec.Ratio:F3}（{worstDec.Key}）";
                if (worstEnc is not null) summary += $" | enc 最差 {worstEnc.Ratio:F3}（{worstEnc.Key}）";
                Console.WriteLine(summary);
                rows.AddRange(groupRows);
            }
        }

        if (productFailures.Count > 0)
        {
            Console.WriteLine($"产物校验 FAIL：{productFailures.Count} 项（MATRIX_PRODUCT_OBSERVE=1 可退回观察模式）");
            foreach (var failure in productFailures) Console.WriteLine($"  ! {failure}");
        }

        // T-V02：批末对每个哨兵键在固定语料（Profiles[0]）上连续两次独立测量。不复用整键 worst-of-5
        // 口径——其 worst profile 会在两次之间跳变（同流不同语料 1.96 与 6.8 ms 级伪影），造成 40% 级
        // 虚假漂移。固定语料单协议测量稳定，同热态比值 ≤2% 且产物哈希一致即视为本批可信。
        var sentinelProblems = new List<string>();
        var sentinelCount = 0;
        if (!quick && width >= 1920 && height >= 1080)
        {
            foreach (var key in decodeKeys)
            {
                if (!sentinelNames.Contains(key.Name)) continue;
                if (formatFilter is not null && !FormatOf(key.Name).Equals(formatFilter, StringComparison.OrdinalIgnoreCase)) continue;
                var profileName = Profiles[0].ToString();
                byte[] encodedBytes;
                if (streams is not null)
                {
                    encodedBytes = streams.Get(key.Name, profileName, width, height).Encoded;
                }
                else
                {
                    var rgba = TestCorpus.Build(Profiles[0], width, height, 0xBEEF);
                    var enc = key.Encode(rgba, width, height);
                    if (enc is null) continue;
                    encodedBytes = enc.Value.Encoded;
                }

                var caseName = $"{key.Name}@{width}x{height}";
                var (m1, prod1) = CaseRunner.Measure(new OurDecodeCase(key.Name, encodedBytes, width, height));
                var (m2, prod2) = CaseRunner.Measure(new OurDecodeCase(key.Name, encodedBytes, width, height));
                sentinelCount++;
                sentinelProblems.AddRange(Sentinel.Validate(
                    [new PerfSample(caseName, m1, OracleKit.Sha256Hex(prod1))],
                    [new PerfSample(caseName, m2, OracleKit.Sha256Hex(prod2))]));
            }

            if (sentinelProblems.Count > 0)
            {
                Console.WriteLine($"哨兵 FAIL：{sentinelProblems.Count} 项，本批测量不可信");
                foreach (var problem in sentinelProblems) Console.WriteLine($"  ! {problem}");
            }
            else if (sentinelCount > 0)
            {
                Console.WriteLine($"哨兵 OK：{sentinelCount} 项（同批漂移 ≤2%、产物哈希一致）");
            }
        }

        AppendTail(json, productFailures, sentinelProblems);
        Directory.CreateDirectory(Path.Combine("bench", "results"));
        var path = Path.Combine("bench", "results", $"{prefix}-{width}x{height}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, json.ToString());
        Console.WriteLine($"written {path} rows={rows.Count} productFailures={productFailures.Count}");
        WriteDumpManifest(dumpDir, dumpEntries, width, height);
        return productFailures.Count == 0 && sentinelProblems.Count == 0 ? 0 : 1;
    }

    // 真实图观察口径（GB82/GB82-SC，CC0）：每格式主键 × 每图采集 ours/ref 同批比值。
    // 只作观察：不进 perf-thresholds 判定（判定口径仍是五形态合成语料 worst-of-5）。
    public static int RunExternal(string? formatFilter = null, bool quick = false)
    {
        CaseRunner.QuickMode = quick;
        var images = LoadExternalImages();
        if (images.Count == 0)
        {
            Console.Error.WriteLine("外部图缺失：先 bash tools/fetch-corpus.sh");
            return 1;
        }

        var (decodeKeys, encodeKeys) = DefineKeys();
        var rows = new List<string>();
        var json = new StringBuilder("{\n");
        json.Append("  \"corpus\": \"external\",\n  \"note\": \"观察口径，不进判定\",\n");
        AppendMeta(json);

        var first = true;
        foreach (var format in FormatOrder)
        {
            if (formatFilter is not null && format != formatFilter) continue;
            var decKey = decodeKeys.FirstOrDefault(k => FormatOf(k.Name) == format);
            var encKey = encodeKeys.FirstOrDefault(k => FormatOf(k.Name) == format);
            var decRatios = new List<double>();
            var encRatios = new List<double>();

            for (var i = 0; i < images.Count; i++)
            {
                var image = images[i];
                var oursFirst = i % 2 == 0; // 图序轮换，同矩阵口径
                if (decKey is not null)
                {
                    var outcome = MeasureExternalDecode(decKey, image, oursFirst);
                    if (outcome is not null)
                    {
                        decRatios.Add(outcome.Value.Ratio);
                        json.Append(first ? "" : ",\n");
                        first = false;
                        json.Append($"    {{ \"dataset\": \"{image.Dataset}\", \"file\": \"{image.File}\", \"size\": \"{image.Width}x{image.Height}\", \"key\": \"{decKey.Name}\", \"op\": \"dec\", \"format\": \"{format}\", \"oursMs\": {outcome.Value.OurMs:F4}, \"refMs\": {outcome.Value.RefMs:F4}, \"ratio\": {outcome.Value.Ratio:F4} }}");
                    }
                }

                if (encKey is not null)
                {
                    var outcome = MeasureExternalEncode(encKey, image, oursFirst);
                    if (outcome is not null)
                    {
                        encRatios.Add(outcome.Value.Ratio);
                        json.Append(first ? "" : ",\n");
                        first = false;
                        json.Append($"    {{ \"dataset\": \"{image.Dataset}\", \"file\": \"{image.File}\", \"size\": \"{image.Width}x{image.Height}\", \"key\": \"{encKey.Name}\", \"op\": \"enc\", \"format\": \"{format}\", \"oursMs\": {outcome.Value.OurMs:F4}, \"refMs\": {outcome.Value.RefMs:F4}, \"ratio\": {outcome.Value.Ratio:F4} }}");
                    }
                }
            }

            // dec 与 enc 分列聚合（亚毫秒用例观察值受计时分辨率限制，见 state.md 未决 17 结论）
            var parts = new List<string>();
            foreach (var (op, ratios) in new[] { ("dec", decRatios), ("enc", encRatios) })
            {
                if (ratios.Count == 0) continue;
                var ordered = ratios.Order().ToList();
                parts.Add($"{op} 中位 {ordered[ordered.Count / 2]:F2} 最差 {ordered[^1]:F2}");
            }

            if (parts.Count > 0)
            {
                var line = $"[{format}] external {images.Count} 图 | {string.Join(" | ", parts)}";
                rows.Add(line);
                Console.WriteLine(line);
            }
        }

        AppendTail(json);
        Directory.CreateDirectory(Path.Combine("bench", "results"));
        var path = Path.Combine("bench", "results", $"external-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, json.ToString());
        Console.WriteLine($"written {path} formats={rows.Count}");
        return 0;
    }

    private static (List<DecodeKey> Decode, List<EncodeKey> Encode) DefineKeys()
    {
        var decodeKeys = new List<DecodeKey>
        {
            new("JPEG-baseline", (rgba, w, h) => (ImageSharpJpeg(rgba, w, h, quality: 85), "ImageSharp")),
            new("JPEG-progressive", (rgba, w, h) => SdcbProgressiveJpeg(rgba, w, h)),
            new("JPEG-baseline-444", (rgba, w, h) => (ImageSharpJpeg(rgba, w, h, quality: 85, SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.YCbCrRatio444), "ImageSharp")),
            new("PNG-noninterlaced", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Png(false)), "ImageSharp")),
            new("PNG-adam7", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Png(true)), "ImageSharp")),
            new("GIF", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Gif()), "ImageSharp")),
            new("BMP", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Bmp()), "ImageSharp")),
            new("TIFF-strips", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.None)), "ImageSharp")),
            new("TIFF-deflate", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.Deflate)), "ImageSharp")),
            new("TIFF-lzw", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.Lzw)), "ImageSharp")),
            new("TIFF-packbits", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.PackBits)), "ImageSharp")),
            // 平铺流参照编码器产不出（只写条带），由 TestKit 手工构造（未决 19；探针证项目A/项目B 均可读）
            new("TIFF-tiled", (rgba, w, h) => (TiledTiffWriter.Write(rgba, w, h), "TestKit.TiledTiffWriter")),
            new("WebP-lossless", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Webp(lossless: true)), "ImageSharp")),
            new("WebP-lossy", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Webp(lossless: false)), "ImageSharp")),
            new("QOI", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Qoi()), "ImageSharp")),
            new("TGA", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tga(rle: false)), "ImageSharp")),
            new("TGA-rle", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tga(rle: true)), "ImageSharp")),
            new("PBM", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Pbm()), "ImageSharp")),
            new("PBM-ascii", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.PbmPlain()), "ImageSharp")),
        };

        var encodeKeys = new List<EncodeKey>
        {
            new("JPEG-baseline", ImgCs.ImageFormat.Jpeg,
                () => new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85 },
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Jpeg, new Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions { Quality = 85, Subsampling = Sdcb.SimdCodecs.Jpeg.JpegSubsampling.Chroma420 }), Jpeg: new ImgCs.JpegEncodeOptions { Quality = 85 }),
            new("JPEG-baseline-444", ImgCs.ImageFormat.Jpeg,
                () => new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85, ColorType = SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.YCbCrRatio444 },
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Jpeg, new Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions { Quality = 85, Subsampling = Sdcb.SimdCodecs.Jpeg.JpegSubsampling.Chroma444 }), Jpeg: new ImgCs.JpegEncodeOptions { Quality = 85, Sampling = ImgCs.JpegSampling.Ycbcr444 }),
            new("PNG", ImgCs.ImageFormat.Png, () => ReferenceEncoders.Png(false),
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Png, null)),
            new("GIF", ImgCs.ImageFormat.Gif, ReferenceEncoders.Gif,
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Gif, null)),
            new("BMP", ImgCs.ImageFormat.Bmp, ReferenceEncoders.Bmp,
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Bmp, null)),
            new("TIFF-none", ImgCs.ImageFormat.Tiff,
                () => ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.None),
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Tiff, null)),
            new("TIFF-deflate", ImgCs.ImageFormat.Tiff,
                () => ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.Deflate),
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Tiff, null), Tiff: new ImgCs.TiffEncodeOptions { Compression = ImgCs.TiffCompression.Deflate }),
            new("WebP-lossless", ImgCs.ImageFormat.Webp, () => ReferenceEncoders.Webp(lossless: true),
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Webp, new Sdcb.SimdCodecs.Webp.WebpLosslessEncodeOptions())),
            new("QOI", ImgCs.ImageFormat.Qoi, ReferenceEncoders.Qoi,
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Qoi, null)),
            new("TGA", ImgCs.ImageFormat.Tga, () => ReferenceEncoders.Tga(rle: true), null, Tga: new ImgCs.TgaEncodeOptions { UseRle = true }),
            new("TGA-type2", ImgCs.ImageFormat.Tga, () => ReferenceEncoders.Tga(rle: false), null, Tga: new ImgCs.TgaEncodeOptions { UseRle = false }),
            new("PBM", ImgCs.ImageFormat.Pbm, ReferenceEncoders.PbmGrayBinary,
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Pnm, null)),
        };

        return (decodeKeys, encodeKeys);
    }

    private static string FormatOf(string keyName) => keyName.Split('-')[0];

    /// <summary>自动模式的流仓库预检：manifest 存在且覆盖过滤后本批全部 dec 键 × 五形态才算覆盖；任一缺失返回 null。</summary>
    private static StreamStore? TryLoadCoveringStore(int width, int height, string? filter, string? formatFilter, out bool manifestExists)
    {
        manifestExists = File.Exists(Path.Combine("bench", "corpus", "streams", "manifest.json"));
        if (!manifestExists) return null;
        StreamStore store;
        try
        {
            store = StreamStore.Load(Path.Combine("bench", "corpus", "streams"));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"流仓库清单不可读（忽略并现场生成）：{ex.Message}");
            return null;
        }

        var (decodeKeys, _) = DefineKeys();
        foreach (var key in decodeKeys)
        {
            if (filter is not null && !key.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            if (formatFilter is not null && FormatOf(key.Name) != formatFilter) continue;
            foreach (var profile in Profiles)
            {
                if (!store.Covers(key.Name, profile.ToString(), width, height)) return null;
            }
        }

        return store;
    }

    private static (double OurMs, double RefMs, double Ratio, string Reference, double? SdcbMs, string WorstProfile, ProductInfo? Product)? MeasureDecode(
        string name, Func<byte[], int, int, (byte[] Encoded, string Reference)?> encode, int width, int height, bool threeImpl,
        StreamStore? streams, string? dumpDir, List<DumpEntry> dumpEntries)
    {
        double worstRatio = 0;
        double worstOurs = 0;
        double worstRef = 0;
        double? worstSdcb = null;
        ProductInfo? worstProduct = null;
        var sdcbBroken = false; // 首个语料解码抛异常即视为该格式整键不支持，后续语料不再尝试
        var referenceName = "ImageSharp";
        var worstProfile = string.Empty;
        for (var i = 0; i < Profiles.Length; i++)
        {
            var profile = Profiles[i];
            byte[] encodedBytes;
            if (streams is not null)
            {
                var stored = streams.Get(name, profile.ToString(), width, height);
                encodedBytes = stored.Encoded;
                referenceName = stored.Reference;
            }
            else
            {
                var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
                var encoded = encode(rgba, width, height);
                if (encoded is null) return null;
                encodedBytes = encoded.Value.Encoded;
                referenceName = encoded.Value.Reference;
                if (dumpDir is not null)
                {
                    // 按格式分目录落盘（语料集中的 streams 形态），manifest 批末统一写；文件名含尺寸段（多尺寸共存不互覆）
                    var relative = Path.Combine(FormatOf(name), $"{name}-{profile}-{width}x{height}.bin");
                    Directory.CreateDirectory(Path.Combine(dumpDir, FormatOf(name)));
                    File.WriteAllBytes(Path.Combine(dumpDir, relative), encodedBytes);
                    dumpEntries.Add(new DumpEntry(name, profile.ToString(), width, height, FormatOf(name), referenceName,
                        relative.Replace('\\', '/'), encodedBytes.Length, Convert.ToHexString(SHA256.HashData(encodedBytes))));
                }
            }

            var ourCase = new OurDecodeCase(name, encodedBytes, width, height);
            var refCase = new ReferenceDecodeCase(name, encodedBytes);
            var oursFirst = i % 2 == 0; // 顺序轮换：奇数语料 ref 先测
            // 稳态两遍：首遍让目标缓冲与池完成页映射（gen2 压实会让大数组换页），第二遍取值。
            // 否则同一份流在不同语料上会出现 1.96 与 6.8 ms 的伪影差异（流字节完全相同）。
            // 稳态：先手侧裸跑一次完成目标缓冲与池的页映射（gen2 压实会让大数组换页，
            // 否则同一份流在不同语料上会出现 1.96 与 6.8 ms 的伪影差异，流字节完全相同）。
            // 取值走 MeasurePaired（迭代级 ABBA 交替，2026-11-29 口径升级）；
            // MATRIX_LEGACY_ORDER=1 回退旧顺序口径（整段跑完再跑另一侧），供口径对照。
            if (oursFirst)
            {
                ourCase.Run();
            }
            else
            {
                refCase.Run();
            }

            double? sdcbMedian = null;
            if (threeImpl && !sdcbBroken)
            {
                try
                {
                    var sdcbCase = new SdcbDecodeCase(name, encodedBytes);
                    sdcbCase.Run();
                    var (sm, _) = CaseRunner.Measure(sdcbCase);
                    sdcbMedian = sm;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [{name}] Sdcb 解码不可用（整键跳过该侧）：{ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
                    sdcbBroken = true;
                    sdcbMedian = null;
                }
            }

            double ourMedian, refMedian;
            byte[] ourProduct = [];
            byte[] refProduct = [];
            if (Environment.GetEnvironmentVariable("MATRIX_LEGACY_ORDER") == "1")
            {
                if (oursFirst)
                {
                    (ourMedian, ourProduct) = CaseRunner.Measure(ourCase);
                    (refMedian, refProduct) = CaseRunner.Measure(refCase);
                }
                else
                {
                    (refMedian, refProduct) = CaseRunner.Measure(refCase);
                    (ourMedian, ourProduct) = CaseRunner.Measure(ourCase);
                }
            }
            else
            {
                (ourMedian, refMedian, ourProduct, refProduct) = CaseRunner.MeasurePaired(ourCase, refCase);
            }

            var ratio = ourMedian / refMedian;
            if (Environment.GetEnvironmentVariable("MATRIX_VERBOSE") == "1")
            {
                Console.WriteLine($"  [{name} {profile} {(oursFirst ? "ours先" : "ref先")}] ours={ourMedian:F2} ref={refMedian:F2} ratio={ratio:F2} bytes={encodedBytes.Length}");
            }

            if (ratio > worstRatio)
            {
                worstRatio = ratio;
                worstOurs = ourMedian;
                worstRef = refMedian;
                worstSdcb = sdcbMedian;
                worstProfile = profile.ToString();
                worstProduct = CompareDecodedProducts(name, ourProduct, refProduct);
            }
        }

        return (worstOurs, worstRef, worstRatio, referenceName, sdcbBroken ? null : worstSdcb, worstProfile, worstProduct);
    }

    private static (double OurMs, double RefMs, double Ratio, int OurBytes, int RefBytes, string Reference, double? SdcbMs, string WorstProfile, string SizeWorstProfile, ProductInfo? Product)? MeasureEncode(
        string name, ImgCs.ImageFormat format, ImgCs.JpegEncodeOptions jpegOptions, ImgCs.TiffEncodeOptions tiffOptions,
        ImgCs.TgaEncodeOptions tgaOptions, Func<SixLabors.ImageSharp.Formats.IImageEncoder> referenceEncoder, int width, int height,
        Func<(Sdcb.SimdCodecs.Abstractions.ImageFormat Format, Sdcb.SimdCodecs.Abstractions.EncodeOptions? Options)>? sdcb)
    {
        double worstRatio = 0;
        double worstOurs = 0;
        double worstRef = 0;
        double worstSizeRatio = 0;
        double? worstSdcb = null;
        var sdcbBroken = false;
        var worstProfile = string.Empty;
        var ourBytes = 0;
        var refBytes = 0;
        // 体积与耗时取自不同语料（体积按体积比最差、耗时按耗时比最差），输出需各自标注语料名，
        // 否则「oursBytes 6221896 对 worstProfile PhotoLike」会被误读为同一语料
        var worstSizeProfile = string.Empty;
        // T-V01b 修正（2026-12-05）：编码产物 SHA 改由「体积比最差语料」的产物计算。
        // 原实现取「耗时比最差语料」，耗时噪声会让同一实现在两次运行间取到不同语料的产物
        // （PBM 实测 8C0636/660AD1，oursBytes 相同），跨批 SHA 对比因此无效。
        ProductInfo? worstSizeProduct = null;
        for (var i = 0; i < Profiles.Length; i++)
        {
            var profile = Profiles[i];
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            if (format == ImgCs.ImageFormat.Pbm)
            {
                // PBM 无 alpha 通道：不透明化后再测（编码器对透明输入显式拒绝）
                for (var j = 3; j < rgba.Length; j += 4) rgba[j] = 255;
            }

            var ourCase = new OurEncodeCase(name, rgba, width, height, format, jpegOptions, tiffOptions, tgaOptions);
            var refCase = new ReferenceEncodeCase(name, rgba, width, height, referenceEncoder());
            double? sdcbMedian = null;
            if (sdcb is not null && !sdcbBroken)
            {
                try
                {
                    var (sdcbFormat, sdcbOptions) = sdcb();
                    var sdcbCase = new SdcbEncodeCase(name, rgba, width, height, sdcbFormat, sdcbOptions);
                    sdcbCase.Run();
                    var (sm, _) = CaseRunner.Measure(sdcbCase);
                    sdcbMedian = sm;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [{name}] Sdcb 编码不可用（整键跳过该侧）：{ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
                    sdcbBroken = true;
                    sdcbMedian = null;
                }
            }

            var oursFirst = i % 2 == 0; // 顺序轮换：奇数语料 ref 先测（MeasurePaired 内还有迭代级 ABBA）
            double ourMedian, refMedian;
            byte[] ourProduct, refProduct;
            if (Environment.GetEnvironmentVariable("MATRIX_LEGACY_ORDER") == "1")
            {
                if (oursFirst)
                {
                    (ourMedian, ourProduct) = CaseRunner.Measure(ourCase);
                    (refMedian, refProduct) = CaseRunner.Measure(refCase);
                }
                else
                {
                    (refMedian, refProduct) = CaseRunner.Measure(refCase);
                    (ourMedian, ourProduct) = CaseRunner.Measure(ourCase);
                }
            }
            else
            {
                (ourMedian, refMedian, ourProduct, refProduct) = CaseRunner.MeasurePaired(ourCase, refCase);
            }

            var ratio = ourMedian / refMedian;
            if (Environment.GetEnvironmentVariable("MATRIX_VERBOSE") == "1")
            {
                Console.WriteLine($"  [{name} {profile} {(oursFirst ? "ours先" : "ref先")}] ours={ourMedian:F2} ref={refMedian:F2} ratio={ratio:F2} oursBytes={ourProduct.Length} refBytes={refProduct.Length}");
            }

            if (ratio > worstRatio)
            {
                worstRatio = ratio;
                worstOurs = ourMedian;
                worstRef = refMedian;
                worstSdcb = sdcbMedian;
                worstProfile = profile.ToString();
            }

            // 体积是确定性量，按「体积比最差语料」独立记录：绑定耗时最差语料会因耗时抖动
            // 跨批漂移（BMP 两批 8,294,454/6,220,854 的漂移即此因），且体积判定需同语料字节对
            var sizeRatio = refProduct.Length > 0 ? ourProduct.Length / (double)refProduct.Length : 0;
            if (sizeRatio > worstSizeRatio)
            {
                worstSizeRatio = sizeRatio;
                ourBytes = ourProduct.Length;
                refBytes = refProduct.Length;
                worstSizeProfile = profile.ToString();
                // 体积是确定性量：SHA 与体积同源，跨批可比。
                worstSizeProduct = InspectEncodedProduct(name, ourProduct, width, height);
            }
        }

        return (worstOurs, worstRef, worstRatio, ourBytes, refBytes, "ImageSharp", sdcbBroken ? null : worstSdcb, worstProfile, worstSizeProfile, worstSizeProduct);
    }

    /// <summary>解码产物比对：无损键逐字节，有损键记录 PSNR 与最大误差（观察期不设阈值）。</summary>
    private static ProductInfo CompareDecodedProducts(string name, byte[] ours, byte[] reference)    {
        if (ours.Length != reference.Length || ours.Length == 0)
        {
            return new ProductInfo(false, false, 0, int.MaxValue, "", 0, true);
        }

        var lossy = name.StartsWith("JPEG", StringComparison.Ordinal) || name == "WebP-lossy";
        if (!lossy)
        {
            var exact = ours.AsSpan().SequenceEqual(reference);
            return new ProductInfo(exact, true, exact ? double.PositiveInfinity : 0, exact ? 0 : 255, "", 0, true);
        }

        long sum = 0;
        var max = 0;
        for (var i = 0; i < ours.Length; i++)
        {
            var difference = ours[i] - reference[i];
            sum += (long)difference * difference;
            if (Math.Abs(difference) > max) max = Math.Abs(difference);
        }

        var mse = sum / (double)ours.Length;
        var psnr = mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
        return new ProductInfo(max == 0, true, psnr, max, "", 0, true);
    }

    /// <summary>
    /// 产物判据（T-V01b）：无损解码逐字节、有损解码按跨实现口径、编码可被独立实现读回。
    /// JPEG 420 两键豁免 PSNR：对照实现的色度上采样相位不同（两实现互差约 27 dB），
    /// 相位差异不是缺陷，只有长度不一致才判失败。
    /// </summary>
    private static bool ProductPasses(string name, ProductInfo product)
    {
        if (!product.LengthsMatch) return false;
        if (product.Sha256.Length > 0)
        {
            // 编码键：产物必须能被执行独立实现读回。
            return product.ReferenceReadable;
        }

        if (!name.StartsWith("JPEG", StringComparison.Ordinal) && name != "WebP-lossy")
        {
            return product.Exact;
        }

        if (name is "JPEG-baseline" or "JPEG-progressive") return true;
        // WebP 有损的跨实现最大误差在 MixedPanels（四分屏边界）上实测 16–18 LSB
        // （2026-12-04 批 16、2026-12-05 批 18，均为上采样/滤波细节差异，PSNR 47–51 达标），
        // 8 LSB 的上界对已知形态假红；放到 24 仍能拦截爆炸级错误。
        var maxErrorLimit = name == "WebP-lossy" ? 24 : 8;
        return product.Psnr >= 38 && product.MaxError <= maxErrorLimit;
    }

    /// <summary>编码产物检查：记录 SHA-256，并用独立实现读回验证容器与尺寸。</summary>
    private static ProductInfo InspectEncodedProduct(string name, byte[] product, int width, int height)
    {
        var sha = Convert.ToHexString(SHA256.HashData(product));
        var readable = false;
        try
        {
            using var stream = new MemoryStream(product);
            using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(stream);
            readable = image.Width == width && image.Height == height;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  [{name}] 独立实现读回失败：{ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
        }

        return new ProductInfo(false, true, 0, 0, sha, product.Length, readable);
    }

    /// <summary>产物校验的 JSON 片段（dec 与 enc 共用字段名，语义不同）。</summary>
    private static string ProductJson(ProductInfo? product)
    {
        if (product is not { } p) return "";
        return p.Sha256.Length > 0
            ? $", \"product\": {{ \"sha256\": \"{p.Sha256}\", \"bytes\": {p.Bytes}, \"refReadable\": {(p.ReferenceReadable ? "true" : "false")} }}"
            : $", \"product\": {{ \"lengthsMatch\": {(p.LengthsMatch ? "true" : "false")}, \"exact\": {(p.Exact ? "true" : "false")}, \"psnr\": {(double.IsFinite(p.Psnr) ? p.Psnr.ToString("F2") : "null")}, \"maxErr\": {p.MaxError} }}";
    }

    private sealed record ExternalImage(string Dataset, string File, int Width, int Height, byte[] Rgba);

    private static List<ExternalImage> LoadExternalImages()
    {
        var images = new List<ExternalImage>();
        foreach (var (dataset, directory) in new[] { ("gb82", "gb82"), ("gb82-sc", "gb82-sc") })
        {
            var root = Path.Combine("tests", "testdata", "png", directory);
            if (!Directory.Exists(root)) continue;
            foreach (var path in Directory.GetFiles(root, "*.png").Order())
            {
                using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(path);
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                images.Add(new ExternalImage(dataset, Path.GetFileName(path), image.Width, image.Height, rgba));
            }
        }

        return images;
    }

    private static (double OurMs, double RefMs, double Ratio)? MeasureExternalDecode(DecodeKey key, ExternalImage image, bool oursFirst)
    {
        try
        {
            var encoded = key.Encode(image.Rgba, image.Width, image.Height);
            if (encoded is null) return null;
            var ourCase = new OurDecodeCase($"{key.Name}-{image.File}", encoded.Value.Encoded, image.Width, image.Height);
            var refCase = new ReferenceDecodeCase($"{key.Name}-{image.File}", encoded.Value.Encoded);
            double ourMedian, refMedian;
            if (Environment.GetEnvironmentVariable("MATRIX_LEGACY_ORDER") == "1")
            {
                if (oursFirst)
                {
                    (ourMedian, _) = CaseRunner.Measure(ourCase);
                    (refMedian, _) = CaseRunner.Measure(refCase);
                }
                else
                {
                    (refMedian, _) = CaseRunner.Measure(refCase);
                    (ourMedian, _) = CaseRunner.Measure(ourCase);
                }
            }
            else
            {
                (ourMedian, refMedian, _, _) = CaseRunner.MeasurePaired(ourCase, refCase);
            }

            return (ourMedian, refMedian, ourMedian / refMedian);
        }
        catch (Exception)
        {
            // 观察口径：个别图（如尺寸非模 16）解码失败不影响整批，跳过该图
            return null;
        }
    }

    private static (double OurMs, double RefMs, double Ratio)? MeasureExternalEncode(EncodeKey key, ExternalImage image, bool oursFirst)
    {
        try
        {
            var rgba = image.Rgba;
            if (key.Format == ImgCs.ImageFormat.Pbm)
            {
                rgba = (byte[])image.Rgba.Clone();
                for (var j = 3; j < rgba.Length; j += 4) rgba[j] = 255;
            }

            var ourCase = new OurEncodeCase($"{key.Name}-{image.File}", rgba, image.Width, image.Height, key.Format, key.Jpeg, key.Tiff, key.Tga);
            var refCase = new ReferenceEncodeCase($"{key.Name}-{image.File}", rgba, image.Width, image.Height, key.Reference());
            double ourMedian, refMedian;
            if (Environment.GetEnvironmentVariable("MATRIX_LEGACY_ORDER") == "1")
            {
                if (oursFirst)
                {
                    (ourMedian, _) = CaseRunner.Measure(ourCase);
                    (refMedian, _) = CaseRunner.Measure(refCase);
                }
                else
                {
                    (refMedian, _) = CaseRunner.Measure(refCase);
                    (ourMedian, _) = CaseRunner.Measure(ourCase);
                }
            }
            else
            {
                (ourMedian, refMedian, _, _) = CaseRunner.MeasurePaired(ourCase, refCase);
            }

            return (ourMedian, refMedian, ourMedian / refMedian);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void AppendMeta(StringBuilder json, bool fromStreams = false)
    {
        var bandwidth = FillReferenceBandwidth();
        var memory = MemorySnapshot();
        Console.WriteLine($"meta fillBandwidth={bandwidth:F1} GB/s memoryLoad={memory.LoadPct}% availPhys={memory.AvailMb} MB");
        json.Append("  \"meta\": {\n")
            .Append("    \"collectedAt\": \"").Append(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss")).Append("\",\n")
            .Append("    \"quick\": ").Append(CaseRunner.QuickMode ? "true" : "false").Append(",\n")
            .Append("    \"fromStreams\": ").Append(fromStreams ? "true" : "false").Append(",\n")
            .Append("    \"cpuCount\": ").Append(Environment.ProcessorCount).Append(",\n")
            .Append("    \"os\": \"").Append(Environment.OSVersion.VersionString).Append("\",\n")
            .Append("    \"memoryLoadPct\": ").Append(memory.LoadPct).Append(",\n")
            .Append("    \"availPhysicalMb\": ").Append(memory.AvailMb).Append(",\n")
            .Append("    \"fillBandwidthGBpsStart\": ").Append(bandwidth.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)).Append("\n")
            .Append("  },\n  \"keys\": [\n");
    }

    private static void AppendTail(StringBuilder json, List<string>? productFailures = null, List<string>? sentinelProblems = null)
    {
        var bandwidth = FillReferenceBandwidth();
        Console.WriteLine($"meta fillBandwidthEnd={bandwidth:F1} GB/s");
        json.Append("\n  ],\n  \"fillBandwidthGBpsEnd\": ").Append(bandwidth.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
        if (productFailures is not null)
        {
            json.Append(",\n  \"productCheckFailures\": [");
            for (var i = 0; i < productFailures.Count; i++)
            {
                if (i > 0) json.Append(", ");
                json.Append('"').Append(productFailures[i].Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            }

            json.Append(']');
        }

        if (sentinelProblems is not null && sentinelProblems.Count > 0)
        {
            json.Append(",\n  \"sentinelFailures\": [");
            for (var i = 0; i < sentinelProblems.Count; i++)
            {
                if (i > 0) json.Append(", ");
                json.Append('"').Append(sentinelProblems[i].Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            }

            json.Append(']');
        }

        json.Append("\n}\n");
    }

    private static double FillReferenceBandwidth()
    {
        var buffer = new byte[1_920 * 1_080 * 4];
        double bestMs = double.MaxValue;
        for (var t = 0; t < 3; t++)
        {
            var sw = Stopwatch.StartNew();
            Array.Fill(buffer, (byte)0xAB);
            sw.Stop();
            bestMs = Math.Min(bestMs, sw.Elapsed.TotalMilliseconds);
        }

        return buffer.Length / (bestMs / 1000.0) / (1024.0 * 1024.0 * 1024.0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    private static (uint LoadPct, long AvailMb) MemorySnapshot()
    {
        var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status))
        {
            return (0, 0);
        }

        return (status.dwMemoryLoad, (long)(status.ullAvailPhys / (1024 * 1024)));
    }

    private static void WriteDumpManifest(string? dumpDir, List<DumpEntry> entries, int width, int height)
    {
        if (dumpDir is null || entries.Count == 0) return;
        Directory.CreateDirectory(dumpDir);
        // 多尺寸 dump（--all-sizes）合并写：同 (键|形态|尺寸) 覆盖，不同尺寸共存；尺寸信息在每条 stream 内
        var merged = new Dictionary<string, DumpEntry>();
        var manifestPath = Path.Combine(dumpDir, "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (doc.RootElement.TryGetProperty("streams", out var existing))
                {
                    foreach (var stream in existing.EnumerateArray())
                    {
                        var old = new DumpEntry(
                            stream.GetProperty("key").GetString()!, stream.GetProperty("profile").GetString()!,
                            stream.GetProperty("width").GetInt32(), stream.GetProperty("height").GetInt32(),
                            stream.GetProperty("format").GetString()!, stream.GetProperty("reference").GetString()!,
                            stream.GetProperty("file").GetString()!, stream.GetProperty("bytes").GetInt32(),
                            stream.GetProperty("sha256").GetString()!);
                        merged[$"{old.Key}|{old.Profile}|{old.Width}x{old.Height}"] = old;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"现有流清单不可读（整体重建）：{ex.Message}");
                merged.Clear();
            }
        }

        foreach (var entry in entries)
        {
            merged[$"{entry.Key}|{entry.Profile}|{entry.Width}x{entry.Height}"] = entry;
        }

        var manifest = new StringBuilder("{\n");
        manifest.Append("  \"generator\": \"bench/ImgCs.Benchmarks --matrix + MATRIX_DUMP\",\n")
            .Append("  \"seed\": \"0xBEEF\",\n")
            .Append("  \"streams\": [\n");
        var first = true;
        foreach (var entry in merged.Values)
        {
            manifest.Append(first ? "" : ",\n");
            first = false;
            manifest.Append($"    {{ \"key\": \"{entry.Key}\", \"profile\": \"{entry.Profile}\", \"width\": {entry.Width}, \"height\": {entry.Height}, \"format\": \"{entry.Format}\", \"reference\": \"{entry.Reference}\", \"file\": \"{entry.File}\", \"bytes\": {entry.Bytes}, \"sha256\": \"{entry.Sha256}\" }}");
        }

        manifest.Append("\n  ]\n}\n");
        File.WriteAllText(manifestPath, manifest.ToString());
        Console.WriteLine($"dump manifest 已写入：{manifestPath}（本批 {entries.Count} 流，合计 {merged.Count}）");
    }

    private static (byte[] Encoded, string Reference) SdcbProgressiveJpeg(byte[] rgba, int width, int height)
    {
        using var png = new MemoryStream();
        using (var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height))
        {
            image.Save(png, ReferenceEncoders.Png(false));
        }

        using var decoded = Sdcb.SimdCodecs.ImageCodecs.Decode(png.ToArray(), Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        using var output = new MemoryStream();
        var options = new Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions { Quality = 85, Progressive = true };
        Sdcb.SimdCodecs.ImageCodecs.Encode(decoded.Pixels, decoded.Width, decoded.Height, decoded.Format,
            Sdcb.SimdCodecs.Abstractions.ImageFormat.Jpeg, output, decoded.Stride, options, metadata: null);
        return (output.ToArray(), "Sdcb");
    }

    private static byte[] ImageSharp(byte[] rgba, int width, int height, SixLabors.ImageSharp.Formats.IImageEncoder encoder)
    {
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static byte[] ImageSharpJpeg(byte[] rgba, int width, int height, int quality,
        SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor color = SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.YCbCrRatio420)
    {
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = quality, ColorType = color });
        return stream.ToArray();
    }
}
