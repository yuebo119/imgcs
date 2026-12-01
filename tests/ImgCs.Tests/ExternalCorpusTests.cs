// 外部真实图对拍（GB82 照片 25 张 + GB82-SC 截图 10 张，CC0）：本库解码与参照解码器逐字节一致（requirements 2.4 无损判据）。
// 数据集按来源分目录（testdata/png/<来源>/），许可与逐文件 manifest 随库；获取脚本 tools/fetch-corpus.sh。
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

public class ExternalCorpusTests
{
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

        return data;
    }

    [Theory]
    [MemberData(nameof(ExternalPngs))]
    public void ExternalPng_Decode_MatchesReferenceByteForByte(string relativePath)
    {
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
