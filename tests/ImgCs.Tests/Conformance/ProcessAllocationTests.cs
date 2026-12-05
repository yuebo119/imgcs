using System.Diagnostics;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
[Collection("BufferPool")]
public class ProcessAllocationTests
{
    private const string ChildFlag = "IMGCS_PROCESS_ALLOCATION_CHILD";
    private const string ResultPathVariable = "IMGCS_PROCESS_ALLOCATION_RESULT";

    [Fact]
    public async Task Decode_ProcessAllocation_IsMeasuredInIsolatedChild()
    {
        if (Environment.GetEnvironmentVariable(ChildFlag) == "1")
        {
            MeasureAndAssert();
            return;
        }

        var resultPath = Path.Combine(Path.GetTempPath(), $"imgcs-allocation-{Guid.NewGuid():N}.txt");
        try
        {
            var startInfo = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("无法定位测试宿主进程。"))
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            // dotnet test 的宿主是 dotnet；直接运行测试 exe 时不需要再传程序集路径。
            if (string.Equals(Path.GetFileNameWithoutExtension(startInfo.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                startInfo.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            }

            startInfo.ArgumentList.Add("-method");
            startInfo.ArgumentList.Add("*Decode_ProcessAllocation_IsMeasuredInIsolatedChild*");
            startInfo.Environment[ChildFlag] = "1";
            startInfo.Environment[ResultPathVariable] = resultPath;

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动分配测量子进程。");
            var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("分配测量子进程超过 30 秒未退出。");
            }

            var standardOutput = await stdout;
            var standardError = await stderr;
            Assert.True(process.ExitCode == 0, $"分配测量子进程失败（exit {process.ExitCode}）。{Environment.NewLine}{standardOutput}{Environment.NewLine}{standardError}");
            Assert.True(File.Exists(resultPath), "分配测量子进程未写出结果。");
            Assert.Contains("ALLOC_CHILD_OK", File.ReadAllText(resultPath));
        }
        finally
        {
            if (File.Exists(resultPath)) File.Delete(resultPath);
        }
    }

    private static void MeasureAndAssert()
    {
        const int width = 320;
        const int height = 240;
        const int iterations = 50;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
        var encodedBuffer = new byte[Math.Max(bound, 4096)];
        Assert.True(ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, encodedBuffer, out var written, out var encodeError), encodeError.ToString());
        var encoded = encodedBuffer.AsSpan(0, written).ToArray();
        var destination = new byte[width * height * 4];

        var coldBefore = GC.GetTotalAllocatedBytes(precise: true);
        var coldOk = ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out var coldError, DecodeOptions.Default);
        var cold = GC.GetTotalAllocatedBytes(precise: true) - coldBefore;
        Assert.True(coldOk, coldError.ToString());

        for (var i = 0; i < 10; i++)
        {
            Assert.True(ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out var warmupError, DecodeOptions.Default), warmupError.ToString());
        }

        var totalBefore = GC.GetTotalAllocatedBytes(precise: true);
        var totalFailures = 0;
        DecodeError totalError = DecodeError.None;
        for (var i = 0; i < iterations; i++)
        {
            if (!ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out totalError, DecodeOptions.Default)) totalFailures++;
        }

        var total = (GC.GetTotalAllocatedBytes(precise: true) - totalBefore) / iterations;
        Assert.True(totalFailures == 0, totalError.ToString());

        var threadBefore = GC.GetAllocatedBytesForCurrentThread();
        var threadFailures = 0;
        DecodeError threadError = DecodeError.None;
        for (var i = 0; i < iterations; i++)
        {
            if (!ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out threadError, DecodeOptions.Default)) threadFailures++;
        }

        var thread = (GC.GetAllocatedBytesForCurrentThread() - threadBefore) / iterations;
        Assert.True(threadFailures == 0, threadError.ToString());

        var tooSmall = new byte[16];
        var fallbackBefore = GC.GetTotalAllocatedBytes(precise: true);
        var fallbackFailures = 0;
        DecodeError fallbackError = DecodeError.None;
        for (var i = 0; i < iterations; i++)
        {
            var decoded = ImageCodec.TryDecodeInto(encoded, tooSmall, width * 4, out _, out fallbackError, DecodeOptions.Default);
            if (decoded || fallbackError != DecodeError.DestinationTooSmall) fallbackFailures++;
        }

        var fallback = (GC.GetTotalAllocatedBytes(precise: true) - fallbackBefore) / iterations;
        Assert.True(fallbackFailures == 0, fallbackError.ToString());
        File.WriteAllText(
            Environment.GetEnvironmentVariable(ResultPathVariable) ?? throw new InvalidOperationException("缺少子进程结果路径。"),
            $"ALLOC_CHILD_OK cold={cold} hotTotal={total} hotThread={thread} fallback={fallback}");

        Assert.InRange(cold, 0, 16_000_000);
        Assert.True(total <= 12_000, $"进程总分配 {total} B/次，超过 12,000 B 门限。");
        Assert.True(thread <= 11_448, $"主线程分配 {thread} B/次，超过现有 PNG 基线的 10% 上限。");
        Assert.True(fallback <= 4_096, $"目标不足路径分配 {fallback} B/次，超过 4,096 B 门限。");
    }
}
