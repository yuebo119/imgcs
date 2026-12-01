// 格式基准类：9 个格式各一个类，承载 EPSL「基准类数与格式数一致（≥9）」的对账，
// 同时证明 BDN 车道对每个格式可跑。判定仍走 --matrix 的自制 harness（ADR-004）；本文件结论不进入阈值。
using BenchmarkDotNet.Attributes;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

/// <summary>格式基准负载：512×512 语料，构造时编码一次产出流，Decode/Encode 各跑一遍。</summary>
public abstract class FormatBenchBase
{
    private const int Size = 512;

    private readonly ImgCs.ImageFormat _format;
    private readonly byte[] _rgba;
    private readonly byte[] _encoded;
    private readonly int _encodedLength;
    private readonly byte[] _destination;
    private readonly int _stride;

    protected FormatBenchBase(ImgCs.ImageFormat format)
    {
        _format = format;
        _stride = Size * 4;
        _rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Size, Size, 0xBEEF);
        if (format == ImgCs.ImageFormat.Pbm)
        {
            // PBM 无 alpha 通道：编码器对透明输入显式拒绝
            for (var i = 3; i < _rgba.Length; i += 4) _rgba[i] = 255;
        }

        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(Size, Size, format);
        _encoded = new byte[bound + 1024];
        if (!TryEncode(_rgba, _encoded, out _encodedLength, out var error))
        {
            throw new InvalidOperationException($"基准负载编码失败：{format} {error}");
        }

        _destination = new byte[_stride * Size];
    }

    /// <summary>解码主循环；返回写入像素数，避免被基准工具链整体消除。</summary>
    protected int DecodeCore()
    {
        if (!ImgCs.ImageCodec.TryDecodeInto(_encoded.AsSpan(0, _encodedLength), _destination, _stride, out var info, out var error, DecodeOptions.Default))
        {
            throw new InvalidOperationException($"基准负载解码失败：{_format} {error}");
        }

        return info.Width * info.Height;
    }

    /// <summary>编码主循环；返回产物字节数。</summary>
    protected int EncodeCore()
    {
        if (!TryEncode(_rgba, _encoded, out var written, out var error))
        {
            throw new InvalidOperationException($"基准负载编码失败：{_format} {error}");
        }

        return written;
    }
    private bool TryEncode(byte[] rgba, byte[] destination, out int written, out ImgCs.EncodeError error)
    {
        return _format switch
        {
            ImgCs.ImageFormat.Jpeg => ImgCs.ImageCodec.TryEncodeJpeg(rgba, Size, Size, _stride, ImgCs.JpegEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Png => ImgCs.ImageCodec.TryEncodePng(rgba, Size, Size, _stride, ImgCs.PngEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Gif => ImgCs.ImageCodec.TryEncodeGif(rgba, Size, Size, _stride, ImgCs.GifEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Bmp => ImgCs.ImageCodec.TryEncodeBmp(rgba, Size, Size, _stride, ImgCs.BmpEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Tiff => ImgCs.ImageCodec.TryEncodeTiff(rgba, Size, Size, _stride, ImgCs.TiffEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Webp => ImgCs.ImageCodec.TryEncodeWebp(rgba, Size, Size, _stride, destination, out written, out error),
            ImgCs.ImageFormat.Qoi => ImgCs.ImageCodec.TryEncodeQoi(rgba, Size, Size, _stride, destination, out written, out error),
            ImgCs.ImageFormat.Tga => ImgCs.ImageCodec.TryEncodeTga(rgba, Size, Size, _stride, ImgCs.TgaEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Pbm => ImgCs.ImageCodec.TryEncodePbm(rgba, Size, Size, _stride, ImgCs.PbmEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(_format)),
        };
    }
}

/// <summary>JPEG 基准类。</summary>
[MemoryDiagnoser]
public class JpegBenchmarks : FormatBenchBase
{
    public JpegBenchmarks() : base(ImgCs.ImageFormat.Jpeg) { }

    [Benchmark]
    public int Decode() => DecodeCore();

    [Benchmark]
    public int Encode() => EncodeCore();
}

/// <summary>PNG 基准类。</summary>
[MemoryDiagnoser]
public class PngBenchmarks : FormatBenchBase
{
    public PngBenchmarks() : base(ImgCs.ImageFormat.Png) { }

    [Benchmark]
    public int Decode() => DecodeCore();

    [Benchmark]
    public int Encode() => EncodeCore();
}

/// <summary>GIF 基准类。</summary>
[MemoryDiagnoser]
public class GifBenchmarks : FormatBenchBase
{
    public GifBenchmarks() : base(ImgCs.ImageFormat.Gif) { }

    [Benchmark]
    public int Decode() => DecodeCore();

    [Benchmark]
    public int Encode() => EncodeCore();
}

/// <summary>BMP 基准类。</summary>
[MemoryDiagnoser]
public class BmpBenchmarks : FormatBenchBase
{
    public BmpBenchmarks() : base(ImgCs.ImageFormat.Bmp) { }

    [Benchmark]
    public int Decode() => DecodeCore();

    [Benchmark]
    public int Encode() => EncodeCore();
}

/// <summary>TIFF 基准类（条带、无压缩）。</summary>
[MemoryDiagnoser]
public class TiffBenchmarks : FormatBenchBase
{
    public TiffBenchmarks() : base(ImgCs.ImageFormat.Tiff) { }

    [Benchmark]
    public int Decode() => DecodeCore();

    [Benchmark]
    public int Encode() => EncodeCore();
}

/// <summary>TGA 基准类。</summary>
[MemoryDiagnoser]
public class TgaBenchmarks : FormatBenchBase
{
    public TgaBenchmarks() : base(ImgCs.ImageFormat.Tga) { }

    [Benchmark]
    public int Decode() => DecodeCore();

    [Benchmark]
    public int Encode() => EncodeCore();
}

/// <summary>QOI 基准类。</summary>
[MemoryDiagnoser]
public class QoiBenchmarks : FormatBenchBase
{
    public QoiBenchmarks() : base(ImgCs.ImageFormat.Qoi) { }

    [Benchmark]
    public int Decode() => DecodeCore();

    [Benchmark]
    public int Encode() => EncodeCore();
}

/// <summary>PBM 基准类（二进制灰度）。</summary>
[MemoryDiagnoser]
public class PbmBenchmarks : FormatBenchBase
{
    public PbmBenchmarks() : base(ImgCs.ImageFormat.Pbm) { }

    [Benchmark]
    public int Decode() => DecodeCore();

    [Benchmark]
    public int Encode() => EncodeCore();
}

/// <summary>WebP 基准类（无损编码；有损编码按 D-07 不做）。</summary>
[MemoryDiagnoser]
public class WebpBenchmarks : FormatBenchBase
{
    public WebpBenchmarks() : base(ImgCs.ImageFormat.Webp) { }

    [Benchmark]
    public int Decode() => DecodeCore();

    [Benchmark]
    public int Encode() => EncodeCore();
}