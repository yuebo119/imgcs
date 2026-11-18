// 确定性语料生成器。固定种子保证两次跑的是同一份输入。
namespace ImgCs.Benchmarks;

public enum CorpusProfile
{
    /// <summary>白噪声：最难压缩，暴露熵编码与缓存行为上限。</summary>
    WhiteNoise,

    /// <summary>连续梯度：高空间冗余，利于向量化路径。</summary>
    Gradient,

    /// <summary>UI 低熵：大面积同色与小色块边界。</summary>
    UiLowEntropy,
}

public static class CorpusKit
{
    public static byte[] Build(CorpusProfile profile, int width, int height, ulong seed)
    {
        var sizeBytes = checked(width * height * 4);
        var rng = new SplitMix64(seed);
        var data = new byte[sizeBytes];

        switch (profile)
        {
            case CorpusProfile.WhiteNoise:
                for (var i = 0; i < data.Length; i++) data[i] = rng.NextByte();
                break;

            case CorpusProfile.Gradient:
                for (var i = 0; i < data.Length; i += 4)
                {
                    var pixel = i / 4;
                    data[i] = (byte)(pixel % 256);
                    data[i + 1] = (byte)((pixel / 3) % 256);
                    data[i + 2] = 128;
                    data[i + 3] = 255;
                }
                break;

            case CorpusProfile.UiLowEntropy:
                for (var i = 0; i < data.Length; i += 4)
                {
                    data[i] = 240;
                    data[i + 1] = 240;
                    data[i + 2] = 240;
                    data[i + 3] = 255;
                }
                for (var i = 0; i < data.Length; i += 4096)
                {
                    var run = Math.Min(512, data.Length - i);
                    for (var j = 0; j < run; j++) data[i + j] = rng.NextByte();
                }
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(profile), profile, "未定义的语料形态");
        }

        return data;
    }
}

/// <summary>
/// SplitMix64。用 class 而非 readonly struct：readonly struct 上的实例方法会做防御性拷贝，
/// 随机状态写不回去，会导致两种语料产出同一份数据。
/// </summary>
public sealed class SplitMix64
{
    private ulong _state;

    public SplitMix64(ulong seed) => _state = seed;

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
