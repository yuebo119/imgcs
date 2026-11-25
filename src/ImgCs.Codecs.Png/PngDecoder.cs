// PNG 解码入口（T-M2-02 至 T-M2-06）：段解析 → inflate → 逆滤波 → 位深展开/调色板 → RGBA8 直写目标缓冲。
using System.IO.Compression;
using ImgCs.Codecs.Png.Kernels;
using ImgCs.Core.Memory;

namespace ImgCs.Codecs.Png;

internal static partial class PngCodec
{
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!PngParser.TryParse(data, out var file, out error)) return false;

        info = new ImageInfo(
            ImageFormat.Png,
            file.Width,
            file.Height,
            (byte)file.BitDepth,
            hasAlpha: file.ColorType is 4 or 6 || file.Transparency is not null,
            isInterlaced: file.Interlace == 1);
        return true;
    }

    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int stride, out ImageInfo info, out DecodeError error)
    {
        info = default;
        var parseWatch = System.Diagnostics.Stopwatch.StartNew();
        if (!PngParser.TryParse(data, out var file, out error)) return false;
        parseWatch.Stop();

        info = new ImageInfo(
            ImageFormat.Png,
            file.Width,
            file.Height,
            (byte)file.BitDepth,
            hasAlpha: file.ColorType is 4 or 6 || file.Transparency is not null,
            isInterlaced: file.Interlace == 1);

        var required = (long)stride * (file.Height - 1) + file.Width * 4L;
        if (stride < file.Width * 4 || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        var decoded = PngDecoder.TryDecode(file, data, destination, stride, out error);
        var phases = PngDecoder.LastPhaseMs;
        PngDecoder.LastPhaseMs = (parseWatch.Elapsed.TotalMilliseconds, phases.InflateMs, phases.UnfilterMs);
        return decoded;
    }
}
internal static class PngDecoder
{
    /// <summary>解码三段耗时（诊断用）：解析与 CRC / inflate / 反滤波，供段归因探针读取。</summary>
    internal static (double ParseMs, double InflateMs, double UnfilterMs) LastPhaseMs;

    /// <summary>本批各滤波类型的行数分布（诊断用，下标为滤波类型）。</summary>
    internal static readonly int[] FilterHistogram = new int[5];

    /// <summary>最近一次解码里「行展开/散射写入」的累计耗时（诊断用，含在反滤波段内）。</summary>
    internal static double LastExpandMs;

    /// <summary>最近一次解码里各 pass 的反滤波耗时（诊断用，下标为 pass 序号）。</summary>
    internal static readonly double[] LastPassUnfilterMs = new double[7];

    /// <summary>RGBA8 交错 pass 的 4 字节散射展开开关（可变，供同进程交替 A/B）。</summary>
    internal static bool RowCastEnabled = Environment.GetEnvironmentVariable("IMGCS_PNG_ROWCAST") != "0";

    private static readonly (int X0, int Y0, int XStep, int YStep)[] Adam7 =
    [
        (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2),
    ];

    public static bool TryDecode(PngFile file, ReadOnlySpan<byte> data, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;

        var bitsPerPixel = BitsPerPixel(file);
        if (bitsPerPixel <= 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        var bytesPerPixel = Math.Max(1, bitsPerPixel / 8);
        (int X0, int Y0, int XStep, int YStep)[] passes = file.Interlace == 1 ? Adam7 : [(0, 0, 1, 1)];

        long rawSize = 0;
        foreach (var pass in passes)
        {
            var passWidth = PassSize(file.Width, pass.X0, pass.XStep);
            var passHeight = PassSize(file.Height, pass.Y0, pass.YStep);
            if (passWidth == 0 || passHeight == 0) continue;
            rawSize += ((long)passWidth * bitsPerPixel + 7) / 8 * passHeight + passHeight; // 每行含滤波字节
        }

        if (rawSize > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        byte[]? compressed = null;
        byte[]? raw = null;
        try
        {
            raw = BufferPool.Rent((int)rawSize);
            var inflateWatch = System.Diagnostics.Stopwatch.StartNew();

            int produced;
            if (ZeroCopyIdat)
            {
                // 零拷贝：inflate 直接消费输入里各 IDAT 块的切片，不再先拼接到 contiguous 缓冲
                // （原路径每个字节多读一次、多写一次；8.3 MB 的白噪流一趟约 16 MB 内存流量）
                if (!TryInflateMultipart(data, file.IdatSpans, raw, (int)rawSize, out produced, out error)) return false;
            }
            else
            {
                var compressedSize = 0;
                foreach (var span in file.IdatSpans) compressedSize += span.Length;
                compressed = BufferPool.Rent(compressedSize);
                var writeOffset = 0;
                foreach (var span in file.IdatSpans)
                {
                    data.Slice(span.Offset, span.Length).CopyTo(compressed.AsSpan(writeOffset));
                    writeOffset += span.Length;
                }

                if (!TryInflate(compressed, compressedSize, raw, (int)rawSize, out produced, out error)) return false;
            }

            inflateWatch.Stop();
            if (produced < rawSize)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var offset = 0;
            var maxRowBytes = 0;
            foreach (var pass in passes)
            {
                var passWidth = PassSize(file.Width, pass.X0, pass.XStep);
                if (passWidth == 0) continue;
                maxRowBytes = Math.Max(maxRowBytes, (passWidth * bitsPerPixel + 7) / 8);
            }

            var zeroRow = BufferPool.Rent(Math.Max(1, maxRowBytes));
            Array.Clear(FilterHistogram, 0, FilterHistogram.Length);
            LastExpandMs = 0;
            Array.Clear(LastPassUnfilterMs, 0, LastPassUnfilterMs.Length);
            var unfilterWatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var passIndex = 0;
                foreach (var pass in passes)
                {
                    var passWidth = PassSize(file.Width, pass.X0, pass.XStep);
                    var passHeight = PassSize(file.Height, pass.Y0, pass.YStep);
                    if (passWidth == 0 || passHeight == 0) { passIndex++; continue; }
                    var passWatch = System.Diagnostics.Stopwatch.StartNew();

                    var rowBytes = (passWidth * bitsPerPixel + 7) / 8;
                    Array.Clear(zeroRow, 0, rowBytes);
                    var previous = zeroRow.AsSpan(0, rowBytes);

                    // 8 位 RGBA 且非水平交错：反滤波直接写入目标行，省掉整行拷贝与展开
                    var directToDestination = bitsPerPixel == 32 && pass.XStep == 1 && pass.X0 == 0 && stride >= file.Width * 4;
                    // 形态对照开关：IMGCS_PNG_NO_DIRECT=1 时连非交错也走「就地反滤波 + 展开」，用于分离形态差异。
                    if (Environment.GetEnvironmentVariable("IMGCS_PNG_NO_DIRECT") == "1") directToDestination = false;
                    var previousDirect = Span<byte>.Empty;

                    for (var row = 0; row < passHeight; row++)
                    {
                        var filter = raw[offset++];
                        if (filter > 4)
                        {
                            error = DecodeError.InvalidData;
                            return false;
                        }

                        FilterHistogram[filter]++;

                        // 就地反滤波：解压后的原始行不再被后续读取，上一行仍在 raw 中可直接作为前一行
                        var current = raw.AsSpan(offset, rowBytes);
                        offset += rowBytes;

                        if (directToDestination)
                        {
                            var target = destination.Slice((pass.Y0 + row * pass.YStep) * stride, passWidth * 4);
                            if (SkipUnfilterForProbe)
                            {
                                current.CopyTo(target);
                            }
                            else
                            {
                                var previousRow = row == 0 ? zeroRow.AsSpan(0, rowBytes) : previousDirect;
                                // Vector256 入口对类型 2（Up）走向量化（沙盒 2.31×），其余类型内部退回标量
                                Unfilter.Vector256(filter, bytesPerPixel, current, previousRow, target);
                            }

                            previousDirect = target;
                        }
                        else
                        {
                            Unfilter.Vector256(filter, bytesPerPixel, current, previous, current);
                            var expandWatch = System.Diagnostics.Stopwatch.StartNew();
                            ExpandRow(file, current, passWidth, pass.X0, pass.XStep, pass.Y0 + row * pass.YStep, destination, stride, bitsPerPixel);
                            expandWatch.Stop();
                            LastExpandMs += expandWatch.Elapsed.TotalMilliseconds;
                            previous = current;
                        }
                    }

                    passWatch.Stop();
                    LastPassUnfilterMs[passIndex] = passWatch.Elapsed.TotalMilliseconds;
                    passIndex++;
                }
            }
            finally
            {
                unfilterWatch.Stop();
                BufferPool.Return(zeroRow);
            }

            LastPhaseMs = (0, inflateWatch.Elapsed.TotalMilliseconds, unfilterWatch.Elapsed.TotalMilliseconds);
            return true;
        }
        finally
        {
            if (compressed is not null) BufferPool.Return(compressed);
            if (raw is not null) BufferPool.Return(raw);
        }
    }

    /// <summary>诊断：反滤波改为整行拷贝（不还原预测），只用于分解链路边际成本，默认关闭。</summary>
    /// <summary>
    /// 诊断开关：生产恒为 true（IDAT 零拷贝，inflate 直接消费各块切片）。false 时回到先拼接再解压的原路径，
    /// 仅供 <c>--kernel png-idat-ab</c> 同进程交替对比。
    /// </summary>
    internal static bool ZeroCopyIdat = true;

    internal static bool SkipUnfilterForProbe;

    private static bool TryInflate(byte[] compressed, int compressedLength, byte[] destination, int destinationLength, out int produced, out DecodeError error)
    {
        error = DecodeError.None;
        produced = 0;

        try
        {
            // 直接包住池化数组，避免每次解码复制整段压缩数据
            using var input = new MemoryStream(compressed, 0, compressedLength, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            var total = 0;
            while (total < destinationLength)
            {
                var read = zlib.Read(destination.AsSpan(total, destinationLength - total));
                if (read == 0) break;
                total += read;
            }

            produced = total;
            return true;
        }
        catch (InvalidDataException)
        {
            error = DecodeError.InvalidData;
            return false;
        }
    }

    /// <summary>
    /// 分段 inflate：把各 IDAT 块按 <see cref="System.IO.Compression.ZLibDecoder"/> 的跨度入口依次喂入，
    /// 省掉拼接缓冲。输出满或流结束时停止；数据损坏与 Adler32 不符映射为 InvalidData，
    /// 提前结束由调用方按 produced &lt; rawSize 判 Truncated，与流式路径同一判据。
    /// </summary>
    private static bool TryInflateMultipart(
        ReadOnlySpan<byte> data,
        List<(int Offset, int Length)> parts,
        byte[] destination,
        int destinationLength,
        out int produced,
        out DecodeError error)
    {
        error = DecodeError.None;
        produced = 0;

        try
        {
            using var decoder = new System.IO.Compression.ZLibDecoder();
            var output = destination.AsSpan(0, destinationLength);
            var total = 0;
            foreach (var (offset, length) in parts)
            {
                var input = data.Slice(offset, length);
                while (!input.IsEmpty)
                {
                    var status = decoder.Decompress(input, output, out var consumed, out var written);
                    input = input[consumed..];
                    output = output[written..];
                    total += written;

                    if (status == System.Buffers.OperationStatus.Done) goto finished;
                    if (status == System.Buffers.OperationStatus.InvalidData)
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    // 输出已满：与流式路径一致，多余输出丢弃，由调用方按 rawSize 判定
                    if (status == System.Buffers.OperationStatus.DestinationTooSmall) goto finished;
                }
            }

        finished:
            produced = total;
            return true;
        }
        catch (InvalidDataException)
        {
            error = DecodeError.InvalidData;
            return false;
        }
    }

    private static void ExpandRow(PngFile file, ReadOnlySpan<byte> row, int passWidth, int x0, int xStep, int y, Span<byte> destination, int stride, int bitsPerPixel)
    {
        var destinationRow = destination.Slice(y * stride, file.Width * 4);
        var transparency = file.Transparency;

        // 8 位常见色彩类型且非交错步进：按行展开，避免逐像素分派与逐通道采样
        if (file.BitDepth == 8 && xStep == 1)
        {
            if (file.ColorType == 6)
            {
                row[..(passWidth * 4)].CopyTo(destinationRow.Slice(x0 * 4, passWidth * 4));
                return;
            }

            if (file.ColorType == 2 && transparency is null)
            {
                var target = destinationRow.Slice(x0 * 4, passWidth * 4);
                var sourceOffset = 0;
                var targetOffset = 0;
                for (var i = 0; i < passWidth; i++)
                {
                    target[targetOffset] = row[sourceOffset];
                    target[targetOffset + 1] = row[sourceOffset + 1];
                    target[targetOffset + 2] = row[sourceOffset + 2];
                    target[targetOffset + 3] = 255;
                    sourceOffset += 3;
                    targetOffset += 4;
                }

                return;
            }

            if (file.ColorType == 0 && transparency is null)
            {
                var target = destinationRow.Slice(x0 * 4, passWidth * 4);
                var targetOffset = 0;
                for (var i = 0; i < passWidth; i++)
                {
                    var gray = row[i];
                    target[targetOffset] = gray;
                    target[targetOffset + 1] = gray;
                    target[targetOffset + 2] = gray;
                    target[targetOffset + 3] = 255;
                    targetOffset += 4;
                }

                return;
            }

            if (file.ColorType == 4)
            {
                var target = destinationRow.Slice(x0 * 4, passWidth * 4);
                var sourceOffset = 0;
                var targetOffset = 0;
                for (var i = 0; i < passWidth; i++)
                {
                    var gray = row[sourceOffset];
                    target[targetOffset] = gray;
                    target[targetOffset + 1] = gray;
                    target[targetOffset + 2] = gray;
                    target[targetOffset + 3] = row[sourceOffset + 1];
                    sourceOffset += 2;
                    targetOffset += 4;
                }

                return;
            }
        }

        // RGBA8 的交错 pass：按 4 字节单元散射写，省掉每像素一次类型分派与 4 次字节写。
        // A/B 开关 IMGCS_PNG_ROWCAST=0 时退回通用逐通道路径。
        if (file.BitDepth == 8 && file.ColorType == 6 && transparency is null && RowCastEnabled)
        {
            var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(row[..(passWidth * 4)]);
            var target = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(destinationRow[(x0 * 4)..]);
            for (var i = 0; i < passWidth; i++) target[i * xStep] = source[i];
            return;
        }

        for (var i = 0; i < passWidth; i++)
        {
            var x = x0 + i * xStep;
            var offset = x * 4;

            switch (file.ColorType)
            {
                case 0: // 灰度
                {
                    var value = ReadSample(row, i, file.BitDepth);
                    var gray = NormalizeGray(file.BitDepth, value);
                    var alpha = transparency is not null && transparency.Length >= 2 &&
                                ((transparency[0] << 8) | transparency[1]) == value ? (byte)0 : (byte)255;
                    destinationRow[offset] = gray;
                    destinationRow[offset + 1] = gray;
                    destinationRow[offset + 2] = gray;
                    destinationRow[offset + 3] = alpha;
                    break;
                }

                case 2: // RGB
                {
                    var r = ReadSample(row, i * 3, file.BitDepth);
                    var g = ReadSample(row, i * 3 + 1, file.BitDepth);
                    var b = ReadSample(row, i * 3 + 2, file.BitDepth);
                    if (transparency is not null && transparency.Length >= 6 &&
                        ((transparency[0] << 8) | transparency[1]) == r &&
                        ((transparency[2] << 8) | transparency[3]) == g &&
                        ((transparency[4] << 8) | transparency[5]) == b)
                    {
                        destinationRow[offset + 3] = 0;
                    }
                    else
                    {
                        destinationRow[offset + 3] = 255;
                    }

                    destinationRow[offset] = NormalizeGray(file.BitDepth, r);
                    destinationRow[offset + 1] = NormalizeGray(file.BitDepth, g);
                    destinationRow[offset + 2] = NormalizeGray(file.BitDepth, b);
                    break;
                }

                case 3: // 调色板
                {
                    var index = ReadSample(row, i, file.BitDepth);
                    var palette = file.Palette!;
                    var paletteIndex = index * 3;
                    destinationRow[offset] = palette[paletteIndex];
                    destinationRow[offset + 1] = palette[paletteIndex + 1];
                    destinationRow[offset + 2] = palette[paletteIndex + 2];
                    destinationRow[offset + 3] = transparency is not null && index < transparency.Length ? transparency[index] : (byte)255;
                    break;
                }

                case 4: // 灰度 + Alpha
                {
                    var gray = NormalizeGray(file.BitDepth, ReadSample(row, i * 2, file.BitDepth));
                    destinationRow[offset] = gray;
                    destinationRow[offset + 1] = gray;
                    destinationRow[offset + 2] = gray;
                    destinationRow[offset + 3] = NormalizeGray(file.BitDepth, ReadSample(row, i * 2 + 1, file.BitDepth));
                    break;
                }

                case 6: // RGBA
                {
                    destinationRow[offset] = NormalizeGray(file.BitDepth, ReadSample(row, i * 4, file.BitDepth));
                    destinationRow[offset + 1] = NormalizeGray(file.BitDepth, ReadSample(row, i * 4 + 1, file.BitDepth));
                    destinationRow[offset + 2] = NormalizeGray(file.BitDepth, ReadSample(row, i * 4 + 2, file.BitDepth));
                    destinationRow[offset + 3] = NormalizeGray(file.BitDepth, ReadSample(row, i * 4 + 3, file.BitDepth));
                    break;
                }
            }
        }
    }

    /// <summary>按位深读取第 index 个样本（1/2/4/8/16 位）。</summary>
    private static int ReadSample(ReadOnlySpan<byte> row, int index, int bitDepth)
    {
        switch (bitDepth)
        {
            case 8:
                return row[index];
            case 16:
                return (row[index * 2] << 8) | row[index * 2 + 1];
            case 1:
                return (row[index >> 3] >> (7 - (index & 7))) & 1;
            case 2:
                return (row[index >> 2] >> (6 - ((index & 3) << 1))) & 3;
            case 4:
                return (row[index >> 1] >> (((index & 1) == 0) ? 4 : 0)) & 0x0F;
            default:
                return 0;
        }
    }

    /// <summary>位深归一化到 8 位：16 位用 (v*255+32767)/65535（FR-D-08），低位深按比例放大。</summary>
    private static byte NormalizeGray(int bitDepth, int value) => bitDepth switch
    {
        8 => (byte)value,
        16 => (byte)((value * 255 + 32767) / 65535),
        1 => (byte)(value * 255),
        2 => (byte)(value * 85),
        4 => (byte)(value * 17),
        _ => 0,
    };

    private static int BitsPerPixel(PngFile file) => file.ColorType switch
    {
        0 => file.BitDepth,
        2 => file.BitDepth * 3,
        3 => file.BitDepth,
        4 => file.BitDepth * 2,
        6 => file.BitDepth * 4,
        _ => 0,
    };

    private static int PassSize(int size, int start, int step) => size <= start ? 0 : (size - start + step - 1) / step;
}
