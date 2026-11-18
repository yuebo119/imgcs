// 语料生成工具（T-M0-10）。语料实现复用 TestKit，本工具只负责落盘与清单。
// 判据：两次运行产物哈希相同；三个以上合成语料的 SHA-256 登记在 docs/corpus-registry.md。
using System.Globalization;
using System.Text.Json;
using ImgCs.TestKit;

namespace ImgCs.CorpusGen;

public static class Program
{
    private const int DefaultWidth = 1920;
    private const int DefaultHeight = 1080;
    private const ulong Seed = 0xC0FFEE;

    public static int Main(string[] args)
    {
        if (args.Length > 1)
        {
            Console.Error.WriteLine("用法：dotnet run --project tools/ImgCs.CorpusGen [输出目录]");
            return 2;
        }

        var outputDirectory = args.Length == 1 ? args[0] : Path.Combine("bench", "corpus");
        Directory.CreateDirectory(outputDirectory);

        var entries = new List<Entry>();
        foreach (var profile in Enum.GetValues<TestCorpusProfile>())
        {
            var pixels = TestCorpus.Build(profile, DefaultWidth, DefaultHeight, Seed);
            var hash = TestCorpus.Sha256Hex(pixels);
            var fileName = profile.ToString().ToLowerInvariant() + ".rgba";
            File.WriteAllBytes(Path.Combine(outputDirectory, fileName), pixels);
            entries.Add(new Entry(profile.ToString(), fileName, pixels.Length, hash));
            Console.WriteLine($"{profile,-14} {DefaultWidth}x{DefaultHeight} {hash}");
        }

        WriteManifest(Path.Combine(outputDirectory, "manifest.json"), entries);
        Console.WriteLine($"清单已写入：{Path.Combine(outputDirectory, "manifest.json")}");
        return 0;
    }

    private static void WriteManifest(string path, List<Entry> entries)
    {
        using var stream = File.Create(path);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });

        writer.WriteStartObject();
        writer.WriteString("generator", "tools/ImgCs.CorpusGen");
        writer.WriteString("algorithm", "SplitMix64");
        writer.WriteString("seed", "0x" + Seed.ToString("X", CultureInfo.InvariantCulture));
        writer.WriteNumber("width", DefaultWidth);
        writer.WriteNumber("height", DefaultHeight);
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

    private sealed record Entry(string Name, string FileName, int ByteCount, string Sha256);
}
