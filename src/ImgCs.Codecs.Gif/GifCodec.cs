// GIF 编解码（GIF89a）：LZW、调色板、透明索引；只解首帧（帧处置忽略）。编码用中位切分量化（ADR-GIF-QUANT）。
// 按职责分片：本文件承载诊断状态、入口与 Header 结构；编码、解析、解码分别在
// GifCodec.Encode.cs / .Parse.cs / .Decode.cs。LZW 与量化是独立类型，见 LzwDecoder/LzwEncoder/Quantizer。
using ImgCs.Core;

namespace ImgCs.Codecs.Gif;

internal static partial class GifCodec
{
    /// <summary>分段归因开关：只在诊断入口打开，生产路径保持 false（零计时开销）。</summary>
    internal static bool PhaseTrace;

    /// <summary>诊断：量化走的是直方图路径还是精确路径，以及精确路径的唯一色数。</summary>
    internal static (bool UseHistogram, int UniqueColors) QuantizeDiag;

    /// <summary>诊断：量化内部三段（颜色统计 / MedianCut / 像素映射）的耗时。</summary>
    internal static (double HistogramMs, double MedianCutMs, double MapMs) QuantizeBreakdown;

    /// <summary>编码分段归因（诊断用）：透明扫描 / 量化（统计+MedianCut+映射）/ LZW。</summary>
    internal static (double AlphaScanMs, double QuantizeMs, double LzwMs, double TotalMs) EncodePhaseMs;

    /// <summary>内存归因（诊断用）：非 null 时按段记录线程分配字节增量。</summary>
    internal static List<(string Label, long Bytes)>? AllocTrace;

    internal static long AllocNow() => AllocTrace is null ? 0 : GC.GetAllocatedBytesForCurrentThread();

    internal static void AllocMark(string label, ref long start)
    {
        if (AllocTrace is null) return;
        var now = GC.GetAllocatedBytesForCurrentThread();
        AllocTrace.Add((label, now - start));
        start = now;
    }

    private static long _alphaTicks;
    private static long _quantizeTicks;
    private static long _lzwTicks;

    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        if (!TryParseHeader(request.Input, out var header, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Gif, header.Width, header.Height, 8, header.HasTransparency, header.IsInterlaced,
            orientation: 1, hasIccProfile: false, isGrayscale: false, isLossless: true, frameCount: 1);
        if (!request.TryPrepare(info, out var destination, out var allocatedRgba, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, allocatedRgba);
            return true;
        }

        var decoded = Decode(request.Input, header, destination.Pixels, destination.Stride, request.Options, out error);
        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }

    // TP10/P0-G07：公式 long 化防回绕（与四格式同批）。
    public static int GetMaxEncodedSize(int width, int height)
    {
        var pixels = (long)width * height;
        var total = 13L + 768 + pixels * 2 + pixels / 255 + 64;
        return total > int.MaxValue ? int.MaxValue : (int)total;
    }

    public static bool TryEncode(in EncodeRequest<GifEncodeOptions> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var encoded = EncodeCore(in request, out var bytesWritten, out error);
        result = new EncodeResult(bytesWritten, error);
        return encoded;
    }

    private readonly struct Header
    {
        public readonly int Width;
        public readonly int Height;
        public readonly int PaletteOffset;
        public readonly int PaletteLength;
        public readonly bool HasTransparency;
        public readonly bool IsInterlaced;

        public Header(int width, int height, int paletteOffset, int paletteLength, bool hasTransparency, bool isInterlaced)
        {
            Width = width;
            Height = height;
            PaletteOffset = paletteOffset;
            PaletteLength = paletteLength;
            HasTransparency = hasTransparency;
            IsInterlaced = isInterlaced;
        }
    }
}
