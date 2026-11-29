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
    MixedPanels,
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

            case TestCorpusProfile.MixedPanels:
                // 四分屏混合语料（2026-11-29 入库，复核触发「新语料入库」）：白噪 / 照片状低频 /
                // 文字状 / 梯度四面板各占 1/4 面积，段权重均衡暴露——一个语料同时压测 JPEG 的
                // FDCT、采样、熵三段与 VP8L 的熵、逆变换、复制三子段；白噪面板覆盖 VP8L
                // 普通像素密集区（BL-119 甜区特征：普通像素占比接近 100%、快表命中率高）。
                // 生成参数：SplitMix64（种子由调用方给）、RGBA8、面板边界取半宽半高。
                {
                    var halfWidth = width / 2;
                    var halfHeight = height / 2;
                    for (var row = 0; row < height; row++)
                    {
                        // 照片面板行级低频块值（每行一次）与文字面板的行参数按行预取，
                        // 保证同一 rng 序列下两次生成逐字节一致。
                        var blockValue = (byte)(rng.NextByte() / 8);
                        var glyphShift = (int)(rng.Next() % 6);
                        for (var col = 0; col < width; col++)
                        {
                            var i = (row * width + col) * 4;
                            var right = col >= halfWidth;
                            var bottom = row >= halfHeight;
                            var panel = (right ? 1 : 0) + (bottom ? 2 : 0);
                            switch (panel)
                            {
                                case 0:
                                    // 白噪面板
                                    bytes[i] = rng.NextByte();
                                    bytes[i + 1] = rng.NextByte();
                                    bytes[i + 2] = rng.NextByte();
                                    bytes[i + 3] = 255;
                                    break;
                                case 1:
                                    // 照片状面板：行级低频色块 + 每 16 列一次扰动
                                    bytes[i] = blockValue;
                                    bytes[i + 1] = (byte)((blockValue * 2) % 256);
                                    bytes[i + 2] = (byte)((blockValue + 17) % 256);
                                    bytes[i + 3] = 255;
                                    if ((col & 15) == 0) bytes[i] = rng.NextByte();
                                    break;
                                case 2:
                                    // 文字状面板：白底 + 周期笔画（相对面板坐标）
                                    bytes[i] = 250;
                                    bytes[i + 1] = 250;
                                    bytes[i + 2] = 248;
                                    bytes[i + 3] = 255;
                                    var localRow = row - halfHeight;
                                    var localCol = col;
                                    var inGlyphRow = (localRow % 24) is >= 4 and <= 19;
                                    var stroke = ((localCol + glyphShift) % 6) < 2;
                                    if (inGlyphRow && stroke)
                                    {
                                        bytes[i] = 20;
                                        bytes[i + 1] = 20;
                                        bytes[i + 2] = 24;
                                    }
                                    break;
                                default:
                                    // 梯度面板：连续渐变 + 固定中蓝
                                    var pixel = row * width + col;
                                    bytes[i] = (byte)((pixel + 13) % 256);
                                    bytes[i + 1] = (byte)((pixel / 3 + 29) % 256);
                                    bytes[i + 2] = 128;
                                    bytes[i + 3] = 255;
                                    break;
                            }
                        }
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
