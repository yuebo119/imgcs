// 测试侧公共实现：确定性语料。bench 的语料生成器与语料生成工具都复用本实现，不复制逻辑。
using System.Security.Cryptography;

namespace ImgCs.TestKit;

/// <summary>确定性语料形态，与 bench 的语料口径一致。</summary>
public enum TestCorpusProfile
{
    WhiteNoise,
    Gradient,
    UiLowEntropy,
    PhotoLike,
    TextLike,
}

/// <summary>固定种子的确定性 RGBA8 语料生成器。</summary>
public static class TestCorpus
{
    public static byte[] Build(TestCorpusProfile profile, int width, int height, ulong seed)
    {
        var rng = new DeterministicRng(seed);
        var bytes = new byte[checked(width * height * 4)];

        switch (profile)
        {
            case TestCorpusProfile.WhiteNoise:
                for (var i = 0; i < bytes.Length; i++) bytes[i] = rng.NextByte();
                break;

            case TestCorpusProfile.Gradient:
                // 连续梯度加稀疏扰动：相位取自种子，保证换种子产物变化（语料登记口径）。
                var phase = (int)(rng.Next() % 97);
                for (var i = 0; i < bytes.Length; i += 4)
                {
                    var pixel = i / 4;
                    bytes[i] = (byte)((pixel + phase) % 256);
                    bytes[i + 1] = (byte)((pixel / 3 + phase) % 256);
                    bytes[i + 2] = 128;
                    bytes[i + 3] = 255;
                }
                break;

            case TestCorpusProfile.UiLowEntropy:
                for (var i = 0; i < bytes.Length; i += 4)
                {
                    bytes[i] = 240;
                    bytes[i + 1] = 240;
                    bytes[i + 2] = 240;
                    bytes[i + 3] = 255;
                }
                for (var i = 0; i < bytes.Length; i += 4096)
                {
                    var run = Math.Min(512, bytes.Length - i);
                    for (var j = 0; j < run; j++) bytes[i + j] = rng.NextByte();
                }
                break;

            case TestCorpusProfile.PhotoLike:
                // 低频大色块加噪声：模拟照片的空间分布，比白噪声更难压。
                for (var row = 0; row < height; row++)
                {
                    var blockValue = (byte)(rng.NextByte() / 8);
                    for (var col = 0; col < width; col++)
                    {
                        var i = (row * width + col) * 4;
                        bytes[i] = blockValue;
                        bytes[i + 1] = (byte)((blockValue * 2) % 256);
                        bytes[i + 2] = (byte)((blockValue + 17) % 256);
                        bytes[i + 3] = 255;
                        if ((col & 15) == 0) bytes[i] = rng.NextByte();
                    }
                }
                break;

            case TestCorpusProfile.TextLike:
                // 白底黑字块：大面积平坦背景加高频短笔画，逼近文档扫描的分布。
                for (var i = 0; i < bytes.Length; i += 4)
                {
                    bytes[i] = 250;
                    bytes[i + 1] = 250;
                    bytes[i + 2] = 248;
                    bytes[i + 3] = 255;
                }
                for (var row = 0; row < height; row++)
                {
                    var lineTop = (row % 24) < 3;
                    var columnStart = (row / 24) * 7;
                    var glyphShift = (int)(rng.Next() % 6);
                    for (var col = 0; col < width; col++)
                    {
                        var inGlyphRow = ((row % 24) is >= 4 and <= 19);
                        var stroke = ((col + columnStart + glyphShift) % 6) < 2;
                        if (!(inGlyphRow && stroke && lineTop == false)) continue;
                        var i = (row * width + col) * 4;
                        bytes[i] = 20;
                        bytes[i + 1] = 20;
                        bytes[i + 2] = 24;
                    }
                }
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(profile), profile, "未定义的语料形态");
        }

        return bytes;
    }

    /// <summary>两次生成的哈希必须相同；不同种子必须不同。</summary>
    public static string Sha256Hex(ReadOnlySpan<byte> data) =>
        Convert.ToHexString(SHA256.HashData(data));
}

/// <summary>SplitMix64 确定性随机源。用类而非 readonly struct：readonly struct 的实例方法会做防御性拷贝，状态写不回去。</summary>
public sealed class DeterministicRng
{
    private ulong _state;

    public DeterministicRng(ulong seed) => _state = seed;

    public ulong Next()
    {
        _state += 0x9E3779B97F4A7C15UL;
        var z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public byte NextByte() => (byte)(Next() >> 56);
}
