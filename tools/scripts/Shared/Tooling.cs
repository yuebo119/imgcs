// Shared/Tooling.cs —— file-based 工具脚本的共享基础。
// 各入口通过 `#:include Shared/*.cs` 引入；以独立 source 文件参与编译，可用各自的 using。
// 与旧 .mjs 工具的关键差异：读取文本时保留 BOM 字符（等价 node:fs 的 utf8 解码），
// 需要剥 BOM 的调用方显式 TrimStart('\uFEFF')。
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

internal static class Tool
{
    public const int Ok = 0;
    public const int Fail = 1;
    public const int Usage = 2;

    /// 与 Node JSON.stringify(obj, null, 1) 对齐：1 空格缩进、中文不转义、不转义 <>&'。
    public static readonly JsonSerializerOptions JsonIndented = new()
    {
        WriteIndented = true,
        IndentSize = 1,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string? _repoRoot;

    /// 仓库根：git rev-parse 优先，失败回退当前目录。
    public static string RepoRoot
    {
        get
        {
            if (_repoRoot is not null)
            {
                return _repoRoot;
            }

            try
            {
                var (code, output, _) = Run("git", ["rev-parse", "--show-toplevel"]);
                _repoRoot = code == 0 && output.Trim().Length > 0
                    ? output.Trim().Replace('\\', '/')
                    : Directory.GetCurrentDirectory();
            }
            catch
            {
                _repoRoot = Directory.GetCurrentDirectory();
            }

            return _repoRoot;
        }
    }

    /// 切到仓库根：脚本可从任意目录调用，行为等价旧 verify.sh 的 cd ROOT。
    /// 同时把标准输出/错误统一为 UTF-8 无 BOM、LF 换行（与 Node console.log 输出对齐）。
    public static void EnterRepo()
    {
        try
        {
            Directory.SetCurrentDirectory(RepoRoot);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        Console.SetOut(stdout);
        Console.SetError(stderr);
    }

    /// 与 Node JSON.stringify(obj, null, 1) 对齐的序列化：1 空格缩进、LF 换行、中文不转义。
    public static string ToJson(object value) =>
        JsonSerializer.Serialize(value, value.GetType(), JsonIndented).Replace("\r\n", "\n");

    /// 读文本，保留 BOM 字符（U+FEFF），等价 node:fs 的 utf8 解码。
    public static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return new UTF8Encoding(false).GetString(bytes);
    }

    /// 写 UTF-8 无 BOM、内容原样（LF 由调用方保证）。
    public static void WriteText(string path, string text)
    {
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    /// 换行归一化后再哈希：与旧脚本的 text.replace(/\r\n/g, '\n') 一致。
    public static string Sha256Hex(string text, bool normalizeNewlines = true)
    {
        var normalized = normalizeNewlines ? text.Replace("\r\n", "\n") : text;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// 按行切分（含 \r\n 与 \n 两种）。
    public static string[] SplitLines(string text) => text.Split('\n');

    /// 递归枚举 .cs 文件，跳过 bin/obj；路径使用 / 分隔。
    public static List<string> WalkCs(string root)
    {
        var found = new List<string>();
        Walk(new DirectoryInfo(root), found, fileFilter: name => name.EndsWith(".cs", StringComparison.Ordinal));
        return found;
    }

    /// 递归枚举目录下的指定文件；跳过 bin/obj。
    public static List<string> WalkFiles(string root, Func<string, bool> fileFilter)
    {
        var found = new List<string>();
        Walk(new DirectoryInfo(root), found, fileFilter);
        return found;
    }

    private static void Walk(DirectoryInfo dir, List<string> found, Func<string, bool> fileFilter)
    {
        foreach (var sub in dir.EnumerateDirectories())
        {
            if (sub.Name is "bin" or "obj")
            {
                continue;
            }

            Walk(sub, found, fileFilter);
        }

        foreach (var file in dir.EnumerateFiles())
        {
            if (fileFilter(file.Name))
            {
                found.Add(file.FullName.Replace('\\', '/'));
            }
        }
    }

    /// 相对当前目录的显示路径，统一 / 分隔（等价旧脚本的 relative(process.cwd(), file)）。
    public static string Rel(string path) =>
        Path.GetRelativePath(Directory.GetCurrentDirectory(), path).Replace('\\', '/');

    /// 运行外部命令并收集 stdout/stderr；timeoutMs > 0 时超时杀进程树。
    public static (int Code, string StdOut, string StdErr) Run(
        string exe,
        IReadOnlyList<string> args,
        string? cwd = null,
        int timeoutMs = 0,
        IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd ?? Directory.GetCurrentDirectory(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        if (env is not null)
        {
            foreach (var (key, value) in env)
            {
                psi.Environment[key] = value;
            }
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {exe}");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (timeoutMs > 0)
        {
            if (!process.WaitForExit(timeoutMs))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                return (-1, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
            }
        }
        else
        {
            process.WaitForExit();
        }

        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    /// 数字格式：与 JS toFixed 对齐（四舍五入、远离零）并固定小数位。
    public static string Fixed(double value, int digits) =>
        Math.Round(value, digits, MidpointRounding.AwayFromZero)
            .ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// 正则转义（等价 JS 的 replace(/[.*+?^${}()|[\]\\]/g, '\\$&')）。
    public static string EscapeRegex(string value) => System.Text.RegularExpressions.Regex.Escape(value);
}
