// 解码输入流仓库：MATRIX_DUMP 落盘流的索引与哈希校验，供 --from-streams 消费。
// 目的：解码输入两侧逐字节同源（perf-test-system 已知缺口的对照解）；manifest 缺失或哈希不符即失败，不静默降级。
using System.Security.Cryptography;
using System.Text.Json;

namespace ImgCs.Benchmarks;

internal sealed class StreamStore
{
    private readonly string _root;
    private readonly Dictionary<string, (string File, string Sha256, string Reference)> _index = [];

    private StreamStore(string root) => _root = root;

    public static StreamStore Load(string root)
    {
        var manifestPath = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException($"流清单不存在：{manifestPath}。先 MATRIX_DUMP=<目录> dotnet run --project bench/ImgCs.Benchmarks -- --matrix 生成。");
        }

        var store = new StreamStore(root);
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        foreach (var stream in doc.RootElement.GetProperty("streams").EnumerateArray())
        {
            var lookup = LookupKey(
                stream.GetProperty("key").GetString()!,
                stream.GetProperty("profile").GetString()!,
                stream.GetProperty("width").GetInt32(),
                stream.GetProperty("height").GetInt32());
            store._index[lookup] = (
                stream.GetProperty("file").GetString()!,
                stream.GetProperty("sha256").GetString()!,
                stream.GetProperty("reference").GetString()!);
        }

        return store;
    }

    public (byte[] Encoded, string Reference) Get(string key, string profile, int width, int height)
    {
        var lookup = LookupKey(key, profile, width, height);
        if (!_index.TryGetValue(lookup, out var entry))
        {
            throw new KeyNotFoundException($"流仓库缺 {lookup}。重新生成：清空目录后 MATRIX_DUMP={_root} 跑一遍矩阵。");
        }

        var bytes = File.ReadAllBytes(Path.Combine(_root, entry.File.Replace('/', Path.DirectorySeparatorChar)));
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"流 {entry.File} 哈希不匹配（manifest {entry.Sha256[..12]}…，实际 {hash[..12]}…）");
        }

        return (bytes, entry.Reference);
    }

    /// <summary>仓库是否覆盖指定键（只查索引，不读文件）；自动模式的预检用。</summary>
    public bool Covers(string key, string profile, int width, int height) =>
        _index.ContainsKey(LookupKey(key, profile, width, height));

    private static string LookupKey(string key, string profile, int width, int height) => $"{key}|{profile}|{width}x{height}";
}
