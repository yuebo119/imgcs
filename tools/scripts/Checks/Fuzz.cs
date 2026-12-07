// 模糊测试入口（T-M1-11）：对合法样本做随机变异并连续解码，统计路径与未处理异常。
// 用法：dotnet tools/scripts/fuzz.cs <格式> <时长>，例如 dotnet tools/scripts/fuzz.cs jpeg 30m
using System.Globalization;

internal static class Fuzz
{
    public static int Run(string[] args)
    {
        var format = args.Length > 0 ? args[0] : "";
        var duration = args.Length > 1 ? args[1] : "1m";
        if (format.Length == 0)
        {
            Console.Error.WriteLine("用法：dotnet tools/scripts/fuzz.cs <格式> <时长，如 30m/90s>");
            return Tool.Usage;
        }

        double minutes;
        try
        {
            if (duration.EndsWith('m'))
            {
                minutes = double.Parse(duration[..^1], CultureInfo.InvariantCulture);
            }
            else if (duration.EndsWith('s'))
            {
                minutes = double.Parse(duration[..^1], CultureInfo.InvariantCulture) / 60;
            }
            else
            {
                Console.Error.WriteLine($"无法识别的时长：{duration}（用 30m 或 90s）");
                return Tool.Usage;
            }
        }
        catch (FormatException)
        {
            Console.Error.WriteLine($"无法识别的时长：{duration}（用 30m 或 90s）");
            return Tool.Usage;
        }

        Console.WriteLine($"fuzz 格式={format} 时长={duration}");
        var (code, stdout, stderr) = Tool.Run(
            "dotnet",
            ["run", "-c", "Release", "--project", "bench/ImgCs.Benchmarks", "--", "--fuzz", format, minutes.ToString("0.0000", CultureInfo.InvariantCulture)],
            Tool.RepoRoot);
        Console.Write(stdout);
        Console.Error.Write(stderr);
        return code;
    }
}
