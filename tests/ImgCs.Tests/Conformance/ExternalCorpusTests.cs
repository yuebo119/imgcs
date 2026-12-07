// 外部真实图对拍（GB82 照片 25 张 + GB82-SC 截图 10 张）：本库解码与参照解码器逐字节一致（requirements 2.4 无损判据）。
// 语料不随仓库分发：本地运行 dotnet tools/scripts/fetch-corpus.cs 下载到 testdata/（.gitignore 内）；未下载时用例标记跳过。
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

public class ExternalCorpusTests
{
    private const string MissingCorpus = "__missing__";

    public static TheoryData<string> ExternalPngs()
    {
        var data = new TheoryData<string>();
        foreach (var source in new[] { "gb82", "gb82-sc" })
        {
            var directory = Path.Combine("testdata", "png", source);
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.GetFiles(directory, "*.png").Order())
            {
                data.Add($"{source}/{Path.GetFileName(file)}");
            }
        }

        if (data.Count == 0) data.Add(MissingCorpus);
        return data;
    }

    [Theory]
    [MemberData(nameof(ExternalPngs))]
    public void ExternalPng_Decode_MatchesReferenceByteForByte(string relativePath)
    {
        if (relativePath == MissingCorpus)
        {
            Assert.Skip("外部语料未下载：运行 dotnet tools/scripts/fetch-corpus.cs 后重试。");
            return;
        }

        var png = File.ReadAllBytes(Path.Combine("testdata", "png", relativePath));

        Assert.True(ImageCodec.TryDecode(png, out var ours, out var info, out var error, DecodeOptions.Default), $"本库解码失败：{error}");

        using var image = Image.Load<Rgba32>(png);
        Assert.Equal(image.Width, info.Width);
        Assert.Equal(image.Height, info.Height);

        var reference = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(reference);
        Assert.Equal(reference, ours);
    }
}
