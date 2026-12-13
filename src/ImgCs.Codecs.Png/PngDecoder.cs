// PNG 解码入口（T-M2-02 至 T-M2-06）：段解析 → inflate → 逆滤波 → 位深展开/调色板 → RGBA8 直写目标缓冲。
using System.IO.Compression;
using ImgCs.Codecs.Png.Kernels;
using ImgCs.Core;
using ImgCs.Core.Pixels;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Png;

internal static partial class PngCodec
{
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        var timing = Diagnostics.Timing;
        var parseWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;
        if (!PngParser.TryParse(request.Input, out var file, out var error, stopAtIdat: request.Mode == DecodeMode.InfoOnly))
        {
            result = DecodeResult.Failure(error);
            return false;
        }
        parseWatch?.Stop();

        var info = new ImageInfo(ImageFormat.Png, file.Width, file.Height, (byte)file.BitDepth, file.ColorType is 4 or 6 || file.HasTransparency, file.Interlace == 1,
            (byte)PngMetadata.ReadOrientation(request.Input), PngMetadata.HasIccProfile(request.Input), file.ColorType is 0 or 4, true, 1); // TP13-b codec 自填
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

        var decoded = PngDecoder.TryDecodeRows(
            file, request.Input, destination.Pixels, destination.Stride,
            request.RowStart, request.RowEnd, out error, request.Options.CancellationToken);
        if (timing)
        {
            var phases = PngDecoder.LastPhaseMs;
            PngDecoder.LastPhaseMs = (parseWatch!.Elapsed.TotalMilliseconds, phases.InflateMs, phases.UnfilterMs);
        }
        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }
}
internal static partial class PngDecoder
{
    /// <summary>解码三段耗时（诊断用）：解析与 CRC / inflate / 反滤波，供段归因探针读取。按线程隔离。</summary>
    [ThreadStatic] internal static (double ParseMs, double InflateMs, double UnfilterMs) LastPhaseMs;

    [ThreadStatic] private static int[]? _filterHistogram;

    /// <summary>本批各滤波类型的行数分布（诊断用，下标为滤波类型）。按线程隔离。</summary>
    internal static int[] FilterHistogram => _filterHistogram ??= new int[5];

    /// <summary>最近一次解码里「行展开/散射写入」的累计耗时（诊断用，含在反滤波段内）。按线程隔离。</summary>
    [ThreadStatic] internal static double LastExpandMs;

    [ThreadStatic] private static double[]? _lastPassUnfilterMs;
    // T-O01：CT3 调色板 256×4 RGBA LUT 复用缓冲（PngPlan 为 ref struct，LUT 按帧构建到该数组，零分配）。
    [ThreadStatic] private static byte[]? _paletteLutScratch;

    /// <summary>最近一次解码里各 pass 的反滤波耗时（诊断用，下标为 pass 序号）。按线程隔离。</summary>
    internal static double[] LastPassUnfilterMs => _lastPassUnfilterMs ??= new double[7];

    private static readonly (int X0, int Y0, int XStep, int YStep)[] Adam7 =
    [
        (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2),
    ];

    public static bool TryDecode(PngPlan file, ReadOnlySpan<byte> data, Span<byte> destination, int stride, out DecodeError error, CancellationToken cancellationToken = default) =>
        TryDecodeRows(file, data, destination, stride, 0, int.MaxValue, out error, cancellationToken);

    /// <summary>
    /// 带行窗口的解码（ADR-018 区域解码）。只写 <paramref name="rowStart"/>..<paramref name="rowEnd"/> 的行，
    /// 目标缓冲第 0 行对应源图第 <paramref name="rowStart"/> 行。
    /// <para>
    /// 反滤波有行间依赖（Up/Average/Paeth 依赖上一行），因此 rowStart 之前的行仍须反滤波，
    /// 但可以跳过展开与写出——这才是省下的部分。inflate 无法跳行，必须整份解出。
    /// </para>
    /// </summary>
    public static bool TryDecodeRows(
        PngPlan file,
        ReadOnlySpan<byte> data,
        Span<byte> destination,
        int stride,
        int rowStart,
        int rowEnd,
        out DecodeError error,
        CancellationToken cancellationToken = default,
        PixelFormat directFormat = PixelFormat.Rgba32)
    {
        error = DecodeError.None;
        var timing = Diagnostics.Timing;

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

        using var rawBuffer = new PooledBuffer((int)rawSize);
        var raw = rawBuffer.View;

        var inflateWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;

        int produced;
        // 零拷贝：inflate 直接消费输入里各 IDAT 块的切片，不再先拼接到 contiguous 缓冲
        // （原路径每个字节多读一次、多写一次；8.3 MB 的白噪流一趟约 16 MB 内存流量）
        if (!TryInflateMultipart(data, file.IdatStart, file.IdatEnd, raw, cancellationToken, out produced, out error)) return false;

        inflateWatch?.Stop();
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

        using var zeroRowBuffer = new PooledBuffer(Math.Max(1, maxRowBytes));
        var zeroRow = zeroRowBuffer.View;

        // T-O01：CT3 8 位调色板预构建 256×4 RGBA LUT（RGB 与 tRNS alpha 预合并），展开时一次读 4 字节；
        // PngPlan 是 ref struct，LUT 按帧构建到 ThreadStatic 复用数组，无额外分配。
        byte[]? paletteLut = null;
        if (file.ColorType == 3 && file.BitDepth == 8)
        {
            paletteLut = _paletteLutScratch ??= new byte[256 * 4];
            var palette = file.Palette;
            var transparency = file.Transparency;
            for (var i = 0; i < 256; i++)
            {
                var p = i * 3;
                if (p + 2 < palette.Length)
                {
                    paletteLut[i * 4] = palette[p];
                    paletteLut[i * 4 + 1] = palette[p + 1];
                    paletteLut[i * 4 + 2] = palette[p + 2];
                }
                else
                {
                    paletteLut[i * 4] = 0;
                    paletteLut[i * 4 + 1] = 0;
                    paletteLut[i * 4 + 2] = 0;
                }

                paletteLut[i * 4 + 3] = i < transparency.Length ? transparency[i] : (byte)255;
            }
        }

        if (timing)
        {
            Array.Clear(FilterHistogram, 0, FilterHistogram.Length);
            LastExpandMs = 0;
            Array.Clear(LastPassUnfilterMs, 0, LastPassUnfilterMs.Length);
        }

        var unfilterWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;
        try
        {
            var passIndex = 0;
            foreach (var pass in passes)
            {
                var passWidth = PassSize(file.Width, pass.X0, pass.XStep);
                var passHeight = PassSize(file.Height, pass.Y0, pass.YStep);
                if (passWidth == 0 || passHeight == 0) { passIndex++; continue; }
                var passWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;

                var rowBytes = (passWidth * bitsPerPixel + 7) / 8;
                zeroRow[..rowBytes].Clear();
                var previous = zeroRow[..rowBytes];

                // 8 位 RGBA 且非水平交错：反滤波直接写入目标行，省掉整行拷贝与展开。
                // 区域模式下禁用该路径——它把反滤波与写出合并，无法跳过窗口外的行；
                // 区域模式改为「反滤波到 raw、只对窗口内的行做展开与写出」。
                var fullImage = rowStart <= 0 && rowEnd >= file.Height;
                var directToDestination = bitsPerPixel == 32 && pass.XStep == 1 && pass.X0 == 0 &&
                                          stride >= file.Width * 4 && fullImage;
                var previousDirect = Span<byte>.Empty;

                for (var row = 0; row < passHeight; row++)
                {
                    var filter = raw[offset++];
                    if (filter > 4)
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    if (timing) FilterHistogram[filter]++;

                    // 就地反滤波：解压后的原始行不再被后续读取，上一行仍在 raw 中可直接作为前一行
                    var current = raw.Slice(offset, rowBytes);
                    offset += rowBytes;

                    if (directToDestination)
                    {
                        var target = destination.Slice((pass.Y0 + row * pass.YStep) * stride, passWidth * 4);
                        var previousRow = row == 0 ? zeroRow[..rowBytes] : previousDirect;
                        // Vector256 入口对类型 2（Up）走向量化（沙盒 2.31×），其余类型内部退回标量
                        Unfilter.Vector256(filter, bytesPerPixel, current, previousRow, target);

                        previousDirect = target;
                    }
                    else
                    {
                        Unfilter.Vector256(filter, bytesPerPixel, current, previous, current);
                        var sourceY = pass.Y0 + row * pass.YStep;
                        if (sourceY >= rowStart && sourceY < rowEnd)
                        {
                            var expandWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;
                            // 区域模式下目标第 0 行对应源图第 rowStart 行。
                            var targetRow = fullImage ? sourceY : sourceY - rowStart;
                            var expanded = directFormat == PixelFormat.Gray8 ? ExpandRowGray8(file, current, passWidth, pass.X0, pass.XStep, targetRow, destination, stride)
                                : directFormat == PixelFormat.Rgba32 ? ExpandRow(file, current, passWidth, pass.X0, pass.XStep, targetRow, destination, stride, bitsPerPixel, paletteLut)
                                : ExpandRow16(file, current, passWidth, pass.X0, pass.XStep, targetRow, destination, stride, directFormat);
                            if (!expanded) { error = DecodeError.InvalidData; return false; }

                            expandWatch?.Stop();
                            if (timing) LastExpandMs += expandWatch!.Elapsed.TotalMilliseconds;
                        }

                        previous = current;
                    }
                }

                passWatch?.Stop();
                if (timing) LastPassUnfilterMs[passIndex] = passWatch!.Elapsed.TotalMilliseconds;
                passIndex++;
            }
        }
        finally
        {
            unfilterWatch?.Stop();
        }

        if (timing) LastPhaseMs = (0, inflateWatch!.Elapsed.TotalMilliseconds, unfilterWatch!.Elapsed.TotalMilliseconds);
        return true;
    }

    /// <summary>
    /// 分段 inflate：把各 IDAT 块按 <see cref="System.IO.Compression.ZLibDecoder"/> 的跨度入口依次喂入，
    /// 省掉拼接缓冲。输出满或流结束时停止；数据损坏与 Adler32 不符映射为 InvalidData，
    /// 提前结束由调用方按 produced &lt; rawSize 判 Truncated，与流式路径同一判据。
    /// </summary>
    private static bool TryInflateMultipart(
        ReadOnlySpan<byte> data,
        int idatStart,
        int idatEnd,
        Span<byte> destination,
        CancellationToken cancellationToken,
        out int produced,
        out DecodeError error)
    {
        error = DecodeError.None;
        produced = 0;

        try
        {
            using var decoder = new System.IO.Compression.ZLibDecoder();
            var output = destination;
            var total = 0;
            var cursor = idatStart - 8;
            var inflateDone = false;
            while (cursor < idatEnd)
            {
                // IR-21：IDAT 块边界检查，不产出半成品。
                if (cancellationToken.IsCancellationRequested) { error = DecodeError.Cancelled; return false; }
                if (cursor < 0 || cursor + 12 > data.Length)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

                var length = (data[cursor] << 24) | (data[cursor + 1] << 16) | (data[cursor + 2] << 8) | data[cursor + 3];
                var payloadStart = cursor + 8;
                if (length < 0 || payloadStart + length > data.Length)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

                if (data[cursor + 4] == (byte)'I' && data[cursor + 5] == (byte)'D' &&
                    data[cursor + 6] == (byte)'A' && data[cursor + 7] == (byte)'T')
                {
                    // T-O02：IDAT CRC 在解码期与 inflate 连续校验（解析期已跳过）；
                    // inflate 提前结束后仍遍历剩余 IDAT 块做 CRC，保持与解析期等价的完整性检查。
                    var storedCrc = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.Slice(cursor + 8 + length, 4));
                    var computedCrc = Crc32.Compute(data.Slice(cursor + 4, 4 + length));
                    if (storedCrc != computedCrc)
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    if (!inflateDone)
                    {
                        var input = data.Slice(payloadStart, length);
                        while (!input.IsEmpty)
                        {
                            var status = decoder.Decompress(input, output, out var consumed, out var written);
                            input = input[consumed..];
                            output = output[written..];
                            total += written;

                            if (status == System.Buffers.OperationStatus.Done)
                            {
                                inflateDone = true;
                                break;
                            }

                            if (status == System.Buffers.OperationStatus.InvalidData)
                            {
                                error = DecodeError.InvalidData;
                                return false;
                            }

                            // 输出已满：与流式路径一致，多余输出丢弃，由调用方按 rawSize 判定
                            if (status == System.Buffers.OperationStatus.DestinationTooSmall)
                            {
                                inflateDone = true;
                                break;
                            }
                        }
                    }
                }

                cursor += 12 + length;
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

    private static bool ExpandRow(PngPlan file, ReadOnlySpan<byte> row, int passWidth, int x0, int xStep, int y, Span<byte> destination, int stride, int bitsPerPixel, byte[]? paletteLut)
    {
        var destinationRow = destination.Slice(y * stride, file.Width * 4);
        var transparency = file.Transparency;

        // BL-144 极致形态：16 位整行展开走 ushort 批量内核（装载 bswap + 移位归一化 + pshufb 交错），
        // 尾像素回落到下方通用逐像素循环。无 transparency 的 CT 0/2 覆盖绝大多数 16 位流。
        if (file.BitDepth == 16 && xStep == 1 && !file.HasTransparency)
        {
            var target = destinationRow[(x0 * 4)..];
            if (file.ColorType == 2)
            {
                var handled = Kernels.Expand16.Rgb48ToRgba(row, passWidth, target);
                for (var i = handled; i < passWidth; i++)
                {
                    var s = i * 6;
                    var t = i * 4;
                    target[t] = NormalizeGray(16, (row[s] << 8) | row[s + 1]);
                    target[t + 1] = NormalizeGray(16, (row[s + 2] << 8) | row[s + 3]);
                    target[t + 2] = NormalizeGray(16, (row[s + 4] << 8) | row[s + 5]);
                    target[t + 3] = 255;
                }

                return true;
            }

            if (file.ColorType == 0)
            {
                var handled = Kernels.Expand16.Gray16ToRgba(row, passWidth, target);
                for (var i = handled; i < passWidth; i++)
                {
                    var gray = NormalizeGray(16, (row[i * 2] << 8) | row[i * 2 + 1]);
                    var t = i * 4;
                    target[t] = gray;
                    target[t + 1] = gray;
                    target[t + 2] = gray;
                    target[t + 3] = 255;
                }

                return true;
            }
        }

        // 8 位常见色彩类型且非交错步进：按行展开，避免逐像素分派与逐通道采样
        if (file.BitDepth == 8 && xStep == 1)
        {
            if (file.ColorType == 6)
            {
                row[..(passWidth * 4)].CopyTo(destinationRow.Slice(x0 * 4, passWidth * 4));
                return true;
            }

            if (file.ColorType == 2 && !file.HasTransparency)
            {
                // 8 位 RGB 整行展开：PixelOps.Rgb24ToRgba 已 SIMD（shuffle 压通道 + 合并写），
                // 替代逐像素 3 读 + 4 写（T-O01）。
                PixelOps.Rgb24ToRgba(row[..(passWidth * 3)], passWidth * 3, destinationRow[(x0 * 4)..], stride, passWidth, 1, false);
                return true;
            }

            if (file.ColorType == 0 && !file.HasTransparency)
            {
                // 8 位灰度整行展开：PixelOps.GrayToRgba 已 SIMD（广播 + shuffle + 合并写，T-O01）。
                PixelOps.GrayToRgba(row[..passWidth], passWidth, destinationRow[(x0 * 4)..], stride, passWidth, 1);
                return true;
            }

            if (file.ColorType == 3 && paletteLut is not null)
            {
                // T-O01：调色板 8 位展开走预构建 LUT，一次读 4 字节；越界索引守卫与 P0-A01 一致。
                var palette = file.Palette!;
                var target = destinationRow.Slice(x0 * 4, passWidth * 4);
                for (var i = 0; i < passWidth; i++)
                {
                    var index = row[i];
                    if ((uint)(index * 3 + 2) >= (uint)palette.Length) return false;
                    var l = index * 4;
                    var t = i * 4;
                    target[t] = paletteLut[l];
                    target[t + 1] = paletteLut[l + 1];
                    target[t + 2] = paletteLut[l + 2];
                    target[t + 3] = paletteLut[l + 3];
                }

                return true;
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

                return true;
            }
        }

        // RGBA8 的交错 pass：按 4 字节单元散射写，省掉每像素一次类型分派与 4 次字节写。
        if (file.BitDepth == 8 && file.ColorType == 6 && !file.HasTransparency)
        {
            var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(row[..(passWidth * 4)]);
            var target = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(destinationRow[(x0 * 4)..]);
            for (var i = 0; i < passWidth; i++) target[i * xStep] = source[i];
            return true;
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
                    var alpha = file.HasTransparency && transparency.Length >= 2 &&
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
                    if (file.HasTransparency && transparency.Length >= 6 &&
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
                    // PLTE 条目数可以少于 2^bitDepth，但像素索引必须落在条目范围内；
                    // 越界读会直达调用方（TryDecode 不 catch）。
                    if ((uint)(paletteIndex + 2) >= (uint)palette.Length)
                    {
                        return false;
                    }

                    destinationRow[offset] = palette[paletteIndex];
                    destinationRow[offset + 1] = palette[paletteIndex + 1];
                    destinationRow[offset + 2] = palette[paletteIndex + 2];
                    destinationRow[offset + 3] = file.HasTransparency && index < transparency.Length ? transparency[index] : (byte)255;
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

        return true;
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

    private static int BitsPerPixel(PngPlan file) => file.ColorType switch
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
