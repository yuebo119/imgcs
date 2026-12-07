#!/usr/bin/env dotnet
// 读 PE 头的 Machine 字段（替代旧 verify 里的 node -e 内联脚本）。
// 用法：dotnet tools/scripts/pe-machine.cs <dll 路径> [期望值，如 0xaa64]
// 无期望值时打印机器码；有期望值时同时校验，不匹配 exit 1。
#:property PublishAot=false

using System.Globalization;

if (args.Length < 1)
{
    Console.Error.WriteLine("用法：dotnet tools/scripts/pe-machine.cs <dll 路径> [期望值]");
    return 2;
}

var path = args[0];
if (!File.Exists(path))
{
    Console.Error.WriteLine($"文件不存在：{path}");
    return 2;
}

var bytes = File.ReadAllBytes(path);
if (bytes.Length < 0x40)
{
    Console.Error.WriteLine($"不是有效的 PE 文件：{path}");
    return 2;
}

var lfanew = BitConverter.ToInt32(bytes, 0x3c);
if (lfanew <= 0 || lfanew + 6 > bytes.Length)
{
    Console.Error.WriteLine($"PE 头偏移无效：{path}");
    return 2;
}

var machine = BitConverter.ToUInt16(bytes, lfanew + 4);
var hex = "0x" + machine.ToString("x", CultureInfo.InvariantCulture);
if (args.Length > 1)
{
    Console.WriteLine($"PE Machine={hex}（期望 {args[1]}）");
    return hex == args[1] ? 0 : 1;
}

Console.WriteLine(hex);
return 0;
