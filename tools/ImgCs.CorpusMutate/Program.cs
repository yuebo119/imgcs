// 畸形样本生成（T-M0-11）：种子由脚本生成，变异策略可组合，每样本产出 6 个变体与清单。
// 用法：dotnet run --project tools/ImgCs.CorpusMutate -- --make-seeds <目录>
//       dotnet run --project tools/ImgCs.CorpusMutate -- <样本目录>
using System.Text.Json;
using ImgCs;
using ImgCs.TestKit;

namespace ImgCs.CorpusMutate;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Usage();
            return 2;
        }

        if (string.Equals(args[0], "--make-seeds", StringComparison.Ordinal))
        {
            if (args.Length != 2)
            {
                Usage();
                return 2;
            }

            return MakeSeeds(args[1]);
        }

        if (args.Length != 1)
        {
            Usage();
            return 2;
        }

        return Mutate(args[0]);
    }

    private static int MakeSeeds(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            Console.Error.WriteLine("样本目录不能为空");
            return 2;
        }

        Directory.CreateDirectory(directory);
        var entries = new List<SeedEntry>();

        foreach (var (format, data) in Seeds.BuildAll())
        {
            var fileName = $"seed-{format}.{FormatExtension(format)}";
            var path = Path.Combine(directory, fileName);
            File.WriteAllBytes(path, data);
            entries.Add(new SeedEntry(format, fileName, data.Length, Oracle.Sha256Hex(data)));
            Console.WriteLine($"{format,-5} {fileName,-18} {data.Length,5} 字节  {entries[^1].Sha256}");
        }

        WriteSeedManifest(Path.Combine(directory, "seed-manifest.json"), entries);
        Console.WriteLine($"种子清单：{Path.Combine(directory, "seed-manifest.json")}");
        return 0;
    }

    private static int Mutate(string sampleDirectory)
    {
        if (!Directory.Exists(sampleDirectory))
        {
            Console.Error.WriteLine($"样本目录不存在：{sampleDirectory}");
            return 1;
        }

        var samples = Directory
            .EnumerateFiles(sampleDirectory, "*", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}mutants{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        if (samples.Length == 0)
        {
            Console.Error.WriteLine($"样本目录为空：{sampleDirectory}");
            return 1;
        }

        var mutantRoot = Path.Combine(sampleDirectory, "mutants");
        Directory.CreateDirectory(mutantRoot);

        var entries = new List<MutantEntry>();
        var variants = 0;
        foreach (var sample in samples)
        {
            var source = File.ReadAllBytes(sample);
            var format = DetectFormatName(sample, source);
            var formatDirectory = Path.Combine(mutantRoot, format);
            Directory.CreateDirectory(formatDirectory);

            foreach (var strategy in Mutations.All)
            {
                var (data, offset) = Mutations.Apply(strategy, source, format);
                var fileName = Path.Combine(format, $"{Path.GetFileNameWithoutExtension(sample)}-{strategy}.bin");
                File.WriteAllBytes(Path.Combine(mutantRoot, fileName), data);
                entries.Add(new MutantEntry(
                    Path.GetFileName(sample),
                    format,
                    strategy.ToString(),
                    offset,
                    data.Length,
                    Oracle.Sha256Hex(data)));
                variants++;
            }
        }

        WriteMutantManifest(Path.Combine(mutantRoot, "manifest.json"), entries);
        Console.WriteLine($"样本 {samples.Length} 个，变体 {variants} 个（每个样本 {Mutations.All.Length} 个），清单：{Path.Combine(mutantRoot, "manifest.json")}");
        return 0;
    }

    private static string DetectFormatName(string path, byte[] data)
    {
        var detected = ImageCodec.DetectFormat(data);
        if (detected != ImageFormat.Unknown)
        {
            return detected.ToString().ToLowerInvariant();
        }

        var extension = Path.GetExtension(path).TrimStart('.');
        return string.IsNullOrEmpty(extension) ? "unknown" : extension.ToLowerInvariant();
    }

    private static string FormatExtension(string format) => format switch
    {
        "qoi" => "qoi",
        "bmp" => "bmp",
        "pbm" => "ppm",
        "tga" => "tga",
        "png" => "png",
        "tiff" => "tif",
        _ => "bin",
    };

    private static void WriteSeedManifest(string path, List<SeedEntry> entries)
    {
        using var stream = File.Create(path);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("generator", "tools/ImgCs.CorpusMutate --make-seeds");
        writer.WriteNumber("seedCount", entries.Count);
        writer.WriteStartArray("seeds");
        foreach (var entry in entries)
        {
            writer.WriteStartObject();
            writer.WriteString("format", entry.Format);
            writer.WriteString("file", entry.FileName);
            writer.WriteNumber("bytes", entry.ByteCount);
            writer.WriteString("sha256", entry.Sha256);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteMutantManifest(string path, List<MutantEntry> entries)
    {
        using var stream = File.Create(path);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("generator", "tools/ImgCs.CorpusMutate");
        writer.WriteNumber("variantCount", entries.Count);
        writer.WriteStartArray("variants");
        foreach (var entry in entries)
        {
            writer.WriteStartObject();
            writer.WriteString("source", entry.Source);
            writer.WriteString("format", entry.Format);
            writer.WriteString("strategy", entry.Strategy);
            writer.WriteNumber("offset", entry.Offset);
            writer.WriteNumber("bytes", entry.ByteCount);
            writer.WriteString("sha256", entry.Sha256);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void Usage()
    {
        Console.Error.WriteLine("用法：");
        Console.Error.WriteLine("  --make-seeds <目录>   生成六个格式的种子样本");
        Console.Error.WriteLine("  <样本目录>            对目录内每个样本产出 6 个变体到 mutant/ 子目录");
    }

    private sealed record SeedEntry(string Format, string FileName, int ByteCount, string Sha256);

    private sealed record MutantEntry(string Source, string Format, string Strategy, int Offset, int ByteCount, string Sha256);
}
