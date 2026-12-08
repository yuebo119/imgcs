// 语料生成工具（T-M0-10）。语料实现复用 TestKit，本工具只负责落盘与清单。
// 判据：两次运行产物哈希相同；三个以上合成语料的 SHA-256 登记在 docs/corpus-registry.md。
// --png 模式：跨项目分发测试集（PNG 容器 + 双哈希 + 生成时往返校验，容器由本库编码器写出后解码回读逐字节比对）。
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ImgCs.TestKit;

namespace ImgCs.CorpusGen;

public static class Program
{
    private const int DefaultWidth = 1920;
    private const int DefaultHeight = 1080;
    private const ulong DefaultSeed = 0xC0FFEE;

    public static int Main(string[] args)
    {
        string? outputDirectory = null;
        ulong seed = DefaultSeed;
        var sizes = new List<(int Width, int Height)> { (DefaultWidth, DefaultHeight) };
        var png = false;
        var capability = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--capability":
                    capability = true;
                    break;
                case "--out":
                    outputDirectory = Arg(args, ref i);
                    break;
                case "--seed":
                    var raw = Arg(args, ref i);
                    if (!raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                        !ulong.TryParse(raw[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out seed))
                    {
                        Console.Error.WriteLine($"--seed 需要 0x 前缀十六进制，收到 {raw}");
                        return 2;
                    }
                    break;
                case "--sizes":
                    sizes.Clear();
                    foreach (var part in Arg(args, ref i).Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var dim = part.Split('x', StringSplitOptions.RemoveEmptyEntries);
                        if (dim.Length != 2 || !int.TryParse(dim[0], out var w) || !int.TryParse(dim[1], out var h))
                        {
                            Console.Error.WriteLine($"--sizes 项格式为 宽x高，收到 {part}");
                            return 2;
                        }
                        sizes.Add((w, h));
                    }
                    break;
                case "--png":
                    png = true;
                    break;
                default:
                    Console.Error.WriteLine($"未知参数 {args[i]}。用法：--out <目录> --seed 0x.. --sizes 1920x1080,256x256 --png | --capability");
                    return 2;
            }
        }

        outputDirectory ??= Path.Combine("bench", "corpus");
        Directory.CreateDirectory(outputDirectory);

        if (capability)
        {
            return CapabilityCorpus.Generate(outputDirectory);
        }

        return png
            ? GeneratePngSet(outputDirectory, seed, sizes)
            : GenerateRgba(outputDirectory, seed, sizes[0]);
    }

    private static string Arg(string[] args, ref int i)
    {
        if (i + 1 >= args.Length)
        {
            Console.Error.WriteLine($"{args[i]} 缺少值");
            Environment.Exit(2);
        }
        return args[++i];
    }

    // PNG 测试集：每尺寸一个子目录，文件为 <profile 小写>.png；manifest 含像素与文件双哈希。
    // 往返校验：本库 PNG 编码器写出 → 本库解码器读回 → 与源 RGBA 逐字节比对；PNG 无损，任何差异即失败。
    private static int GeneratePngSet(string outputDirectory, ulong seed, List<(int Width, int Height)> sizes)
    {
        var entries = new List<PngEntry>();
        foreach (var (width, height) in sizes)
        {
            var sizeDirectory = Path.Combine(outputDirectory, $"{width}x{height}");
            Directory.CreateDirectory(sizeDirectory);
            foreach (var profile in Enum.GetValues<TestCorpusProfile>())
            {
                var pixels = TestCorpus.Build(profile, width, height, seed);
                var pixelsHash = TestCorpus.Sha256Hex(pixels);

                var maxSize = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
                var destination = new byte[maxSize];
                if (!ImageCodec.TryEncodePng(pixels, width, height, width * 4, PngEncodeOptions.Default, destination, out var written, out var error))
                {
                    Console.Error.WriteLine($"{profile} {width}x{height} 编码失败：{error}");
                    return 1;
                }

                if (!ImageCodec.TryDecode(destination.AsSpan(0, written), out var decoded, out var info, out var decodeError, DecodeOptions.Default) ||
                    info.Width != width || info.Height != height ||
                    !decoded.AsSpan().SequenceEqual(pixels))
                {
                    Console.Error.WriteLine($"{profile} {width}x{height} 往返校验失败：{(decoded is null ? "解码失败 " + decodeError : "像素不一致")}");
                    return 1;
                }

                var fileName = Path.Combine($"{width}x{height}", profile.ToString().ToLowerInvariant() + ".png");
                File.WriteAllBytes(Path.Combine(outputDirectory, fileName), destination.AsSpan(0, written).ToArray());
                var pngHash = Convert.ToHexString(SHA256.HashData(destination.AsSpan(0, written)));
                entries.Add(new PngEntry(profile.ToString(), width, height, fileName, pixels.Length, pixelsHash, written, pngHash));
                Console.WriteLine($"{profile,-14} {width}x{height} 往返一致 png={written} pixelsSha256={pixelsHash[..12]}…");
            }
        }

        var manifestPath = Path.Combine(outputDirectory, "manifest.json");
        using (var stream = File.Create(manifestPath))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("generator", "tools/ImgCs.CorpusGen");
            writer.WriteString("algorithm", "SplitMix64");
            writer.WriteString("seed", "0x" + seed.ToString("X", CultureInfo.InvariantCulture));
            writer.WriteString("pixelFormat", "RGBA8");
            writer.WriteString("container", "png-lossless");
            writer.WriteBoolean("roundTripVerified", true);
            writer.WriteStartArray("files");
            foreach (var entry in entries)
            {
                writer.WriteStartObject();
                writer.WriteString("name", entry.Name);
                writer.WriteNumber("width", entry.Width);
                writer.WriteNumber("height", entry.Height);
                writer.WriteString("file", entry.FileName);
                writer.WriteNumber("pixelsBytes", entry.PixelsByteCount);
                writer.WriteString("pixelsSha256", entry.PixelsSha256);
                writer.WriteNumber("pngBytes", entry.PngByteCount);
                writer.WriteString("pngSha256", entry.PngSha256);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        Console.WriteLine($"清单已写入：{manifestPath}");
        return 0;
    }

    private static int GenerateRgba(string outputDirectory, ulong seed, (int Width, int Height) size)
    {
        var entries = new List<Entry>();
        foreach (var profile in Enum.GetValues<TestCorpusProfile>())
        {
            var pixels = TestCorpus.Build(profile, size.Width, size.Height, seed);
            var hash = TestCorpus.Sha256Hex(pixels);
            var fileName = profile.ToString().ToLowerInvariant() + ".rgba";
            File.WriteAllBytes(Path.Combine(outputDirectory, fileName), pixels);
            entries.Add(new Entry(profile.ToString(), fileName, pixels.Length, hash));
            Console.WriteLine($"{profile,-14} {size.Width}x{size.Height} {hash}");
        }

        var manifestPath = Path.Combine(outputDirectory, "manifest.json");
        using (var stream = File.Create(manifestPath))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("generator", "tools/ImgCs.CorpusGen");
            writer.WriteString("algorithm", "SplitMix64");
            writer.WriteString("seed", "0x" + seed.ToString("X", CultureInfo.InvariantCulture));
            writer.WriteNumber("width", size.Width);
            writer.WriteNumber("height", size.Height);
            writer.WriteString("pixelFormat", "RGBA8");
            writer.WriteStartArray("profiles");
            foreach (var entry in entries)
            {
                writer.WriteStartObject();
                writer.WriteString("name", entry.Name);
                writer.WriteString("file", entry.FileName);
                writer.WriteNumber("bytes", entry.ByteCount);
                writer.WriteString("sha256", entry.Sha256);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        Console.WriteLine($"清单已写入：{manifestPath}");
        return 0;
    }

    private sealed record Entry(string Name, string FileName, int ByteCount, string Sha256);

    private sealed record PngEntry(string Name, int Width, int Height, string FileName, int PixelsByteCount, string PixelsSha256, int PngByteCount, string PngSha256);
}
