// 批有效性核对：
//   dotnet tools/scripts/compare-batches.cs <新批.json> <旧批.json>   逐键对比（±0.15 门 + 带宽 + fromStreams + worst 翻转）
//   dotnet tools/scripts/compare-batches.cs --check-latest            门禁形态：取最近两批入库判定批，校验结构完整性
//
// 门禁形态只检查「这一批能不能作为判定依据」，不比较耗时数值（跨批漂移 2.6× 下比值差异不构成判据）。
// 检查项：fromStreams=true、非 quick、键集合一致、每键 ratio/worstProfile/耗时字段有效、
// 带宽起止未塌陷（末值 ≥ 起值 50%）。不足两批时 SKIP（退出 0），坏批退出 1。
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

internal static class CompareBatches
{
    public const string ResultsDir = "bench/results";

    public static int Run(string[] args)
    {
        if (args.Contains("--check-latest"))
        {
            return CheckLatest();
        }

        if (args.Length < 2)
        {
            Console.Error.WriteLine("用法: dotnet tools/scripts/compare-batches.cs <新批.json> <旧批.json> | --check-latest");
            return Tool.Usage;
        }

        return Compare(args[0], args[1]);
    }

    private static JsonNode Load(string file) =>
        JsonNode.Parse(Tool.ReadText(file).TrimStart('\uFEFF')) ?? throw new InvalidOperationException($"无法解析 {file}");

    private static List<(string Id, JsonNode Key)> KeyList(JsonNode batch)
    {
        var list = new List<(string, JsonNode)>();
        if (batch["keys"] is JsonArray keys)
        {
            foreach (var key in keys)
            {
                if (key is null)
                {
                    continue;
                }

                list.Add(($"{key["key"]?.GetValue<string>()}:{key["op"]?.GetValue<string>()}", key));
            }
        }

        return list;
    }

    private static double? Number(JsonNode? node, string name)
    {
        var value = node?[name];
        if (value is null)
        {
            return null;
        }

        try
        {
            return value.GetValue<double>();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static List<string> BatchProblems(string name, JsonNode batch)
    {
        var problems = new List<string>();
        var meta = batch["meta"];
        if (meta is null)
        {
            return [$"{name}: 缺 meta"];
        }

        if (meta["fromStreams"]?.GetValue<bool>() != true)
        {
            problems.Add($"{name}: fromStreams={meta["fromStreams"]?.ToJsonString() ?? "null"}（判定批要求 true）");
        }

        if (meta["quick"]?.GetValue<bool>() == true)
        {
            problems.Add($"{name}: quick 批不得入判定");
        }

        var start = Number(meta, "fillBandwidthGBpsStart");
        var end = Number(batch, "fillBandwidthGBpsEnd"); // 末值是顶层字段（与旧脚本一致）
        if (start is null || !(start > 0) || end is null || !(end > 0))
        {
            problems.Add($"{name}: 带宽起止缺失（{meta["fillBandwidthGBpsStart"]?.ToJsonString() ?? "null"}/{meta["fillBandwidthGBpsEnd"]?.ToJsonString() ?? "null"}）");
        }
        else if (end < start * 0.5)
        {
            problems.Add($"{name}: 带宽末值塌陷 {start} → {end} GB/s（批已失效）");
        }

        if (batch["keys"] is not JsonArray keyArray || keyArray.Count == 0)
        {
            problems.Add($"{name}: 无键");
        }

        if (batch["keys"] is JsonArray keys)
        {
            foreach (var key in keys)
            {
                if (key is null)
                {
                    continue;
                }

                var id = $"{key["key"]?.GetValue<string>()}:{key["op"]?.GetValue<string>()}";
                var ratio = Number(key, "ratio");
                if (ratio is null || !(ratio > 0) || !double.IsFinite(ratio.Value))
                {
                    problems.Add($"{name}: {id} ratio 无效（{key["ratio"]?.ToJsonString() ?? "null"}）");
                }

                var ours = Number(key, "oursMs");
                var reference = Number(key, "refMs");
                if (ours is null || !(ours >= 0) || reference is null || !(reference > 0))
                {
                    problems.Add($"{name}: {id} 耗时字段无效");
                }

                var worst = key["worstProfile"];
                if (worst is not JsonValue value || value.TryGetValue<string>(out var text) is false || text.Length == 0)
                {
                    problems.Add($"{name}: {id} worstProfile 缺失");
                }
            }
        }

        return problems;
    }

    /** 找最近两批可比的入库判定批：文件名时间戳倒序、fromStreams=true、非 quick、键集合相同。 */
    private static (string Name, JsonNode Batch, List<(string Id, JsonNode Key)> Keys)[]? PickLatestPair()
    {
        if (!Directory.Exists(ResultsDir))
        {
            return null;
        }

        var files = Directory.EnumerateFiles(ResultsDir)
            .Select(Path.GetFileName)
            .Where(name => name is not null
                && name.EndsWith(".json", StringComparison.Ordinal)
                && name.StartsWith("matrix-", StringComparison.Ordinal)
                && !name.Contains("-quick-", StringComparison.Ordinal))
            .OrderByDescending(name => name, StringComparer.Ordinal)
            .ToList();

        var loaded = new List<(string Name, JsonNode Batch, List<(string Id, JsonNode Key)> Keys)>();
        foreach (var name in files)
        {
            try
            {
                var batch = Load(Path.Combine(ResultsDir, name!));
                if (batch["meta"]?["fromStreams"]?.GetValue<bool>() != true || batch["meta"]?["quick"]?.GetValue<bool>() == true)
                {
                    continue;
                }

                loaded.Add((name!, batch, KeyList(batch)));
            }
            catch (Exception error) when (error is InvalidOperationException or IOException)
            {
                Console.Error.WriteLine($"跳过不可读批 {name}：{error.Message}");
            }
        }

        for (var i = 0; i < loaded.Count; i++)
        {
            for (var j = i + 1; j < loaded.Count; j++)
            {
                if (loaded[i].Keys.Count != loaded[j].Keys.Count)
                {
                    continue;
                }

                var otherIds = loaded[j].Keys.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
                if (loaded[i].Keys.All(entry => otherIds.Contains(entry.Id)))
                {
                    return [loaded[i], loaded[j]];
                }
            }
        }

        return null;
    }

    private static int CheckLatest()
    {
        var pair = PickLatestPair();
        if (pair is null)
        {
            Console.WriteLine("批有效性：SKIP（bench/results 中没有两批键集合相同的入库判定批）");
            return Tool.Ok;
        }

        var (a, b) = (pair[0], pair[1]);
        var problems = new List<string>();
        problems.AddRange(BatchProblems(a.Name, a.Batch));
        problems.AddRange(BatchProblems(b.Name, b.Batch));
        foreach (var (id, key) in a.Keys)
        {
            var other = b.Keys.FirstOrDefault(entry => entry.Id == id);
            if (other.Key is null)
            {
                problems.Add($"{a.Name} 独有键 {id}");
            }
            else if (key["op"]?.GetValue<string>() != other.Key["op"]?.GetValue<string>())
            {
                problems.Add($"{id}: op 不一致");
            }
        }

        Console.WriteLine($"批有效性：{a.Name} vs {b.Name}（各 {a.Keys.Count} 键）");
        if (problems.Count == 0)
        {
            Console.WriteLine("批有效性：PASS");
            return Tool.Ok;
        }

        foreach (var problem in problems)
        {
            Console.WriteLine($"  ! {problem}");
        }

        Console.WriteLine($"批有效性：FAIL（{problems.Count} 项）");
        return Tool.Fail;
    }

    private static int Compare(string newFile, string oldFile)
    {
        var a = Load(newFile); // 新
        var b = Load(oldFile); // 旧

        Console.WriteLine($"新批 {Path.GetFileName(newFile)}");
        Console.WriteLine($"  fromStreams={a["meta"]?["fromStreams"]?.ToJsonString() ?? "null"} quick={a["meta"]?["quick"]?.ToJsonString() ?? "null"} fill {a["meta"]?["fillBandwidthGBpsStart"]?.ToJsonString() ?? "null"} -> {a["fillBandwidthGBpsEnd"]?.ToJsonString() ?? "null"} GB/s 内存负载 {a["meta"]?["memoryLoadPct"]?.ToJsonString() ?? "null"}%");
        Console.WriteLine($"旧批 {Path.GetFileName(oldFile)}");
        Console.WriteLine($"  fromStreams={b["meta"]?["fromStreams"]?.ToJsonString() ?? "null"} quick={b["meta"]?["quick"]?.ToJsonString() ?? "null"} fill {b["meta"]?["fillBandwidthGBpsStart"]?.ToJsonString() ?? "null"} -> {b["fillBandwidthGBpsEnd"]?.ToJsonString() ?? "null"} GB/s 内存负载 {b["meta"]?["memoryLoadPct"]?.ToJsonString() ?? "null"}%");

        var amap = KeyList(a);
        var bmap = KeyList(b).ToDictionary(entry => entry.Id, entry => entry.Key, StringComparer.Ordinal);
        if (amap.Count != bmap.Count)
        {
            Console.WriteLine($"!! 键数不同：新 {amap.Count} 旧 {bmap.Count}");
        }

        var within = 0;
        var outRows = new List<string>();
        var flipped = 0;
        var oursShift = new List<string>();
        foreach (var (id, newKey) in amap)
        {
            if (!bmap.TryGetValue(id, out var ok))
            {
                Console.WriteLine($"!! 新批独有键 {id}");
                continue;
            }

            var newRatio = Number(newKey, "ratio") ?? double.NaN;
            var oldRatio = Number(ok, "ratio") ?? double.NaN;
            var delta = Math.Abs(newRatio - oldRatio);
            if (delta <= 0.15)
            {
                within++;
            }
            else
            {
                var shift = newRatio - oldRatio;
                outRows.Add($"{id} {Tool.Fixed(oldRatio, 3)} -> {Tool.Fixed(newRatio, 3)} (Δ{(shift >= 0 ? "+" : "")}{Tool.Fixed(shift, 3)}) ours {Tool.Fixed(Number(ok, "oursMs") ?? 0, 2)} -> {Tool.Fixed(Number(newKey, "oursMs") ?? 0, 2)} ref {Tool.Fixed(Number(ok, "refMs") ?? 0, 2)} -> {Tool.Fixed(Number(newKey, "refMs") ?? 0, 2)}");
            }

            if (newKey["worstProfile"]?.GetValue<string>() != ok["worstProfile"]?.GetValue<string>())
            {
                flipped++;
            }

            var oldOurs = Number(ok, "oursMs") ?? 0;
            var newOurs = Number(newKey, "oursMs") ?? 0;
            var oursRatio = oldOurs == 0 ? double.NaN : newOurs / oldOurs;
            if (oursRatio > 1.2 || oursRatio < 0.83)
            {
                oursShift.Add($"{id} ours ×{Tool.Fixed(oursRatio, 2)}");
            }
        }

        Console.WriteLine($"\n逐键 |Δratio| ≤ 0.15：{within}/{amap.Count}");
        Console.WriteLine($"worst 语料翻转：{flipped} 键");
        if (outRows.Count > 0)
        {
            Console.WriteLine("越门键（|Δratio| > 0.15）：");
            foreach (var row in outRows)
            {
                Console.WriteLine("  " + row);
            }
        }
        else
        {
            Console.WriteLine("越门键：无");
        }

        if (oursShift.Count > 0)
        {
            Console.WriteLine("ours 绝对耗时跨批漂移 >20% 的键：");
            foreach (var row in oursShift)
            {
                Console.WriteLine("  " + row);
            }
        }
        else
        {
            Console.WriteLine("ours 绝对耗时漂移 >20% 的键：无");
        }

        // 未改动键方向统计（越门键里 ours 与 ref 同向 = 机器状态，反向 = 本库行为变化）
        foreach (var row in outRows)
        {
            var match = Regex.Match(row, @"ours ([0-9.]+) -> ([0-9.]+) ref ([0-9.]+) -> ([0-9.]+)");
            if (!match.Success)
            {
                continue;
            }

            var o = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) / double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var r = double.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) / double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            var clue = o > 0.83 && o < 1.2 && r > 0.83 && r < 1.2
                ? "（两侧同向噪声内）"
                : o > 1.2 && r > 1.2
                    ? "（三方同步慢，机器状态）"
                    : o < 0.83 && r < 0.83 ? "（三方同步快，机器状态）" : "（单侧变化，需归因）";
            Console.WriteLine($"  归因线索：{row[..row.IndexOf("ours", StringComparison.Ordinal)]} ours ×{Tool.Fixed(o, 2)} ref ×{Tool.Fixed(r, 2)} {clue}");
        }

        return Tool.Ok;
    }
}
