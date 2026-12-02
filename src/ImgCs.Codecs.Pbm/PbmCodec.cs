// Netpbm 编解码（P1 至 P6）：位图、灰度、RGB；ASCII 与二进制；16 位按 FR-D-08 归一化。
using ImgCs.Core;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Pbm;

internal static class PbmCodec
{
    private enum Kind
    {
        BitmapAscii,
        GrayAscii,
        RgbAscii,
        BitmapBinary,
        GrayBinary,
        RgbBinary,
    }

    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        var data = request.Input;
        if (!TryParseHeader(data, out var kind, out var width, out var height, out var maxValue, out var dataOffset, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(
            ImageFormat.Pbm,
            width,
            height,
            bitsPerChannel: (byte)(maxValue > 255 ? 16 : kind is Kind.BitmapAscii or Kind.BitmapBinary ? 1 : 8),
            hasAlpha: false,
            isInterlaced: false);
        if (!request.TryPrepare(info, out var prepared, out var allocatedRgba, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, allocatedRgba);
            return true;
        }

        var destination = prepared.Pixels;
        var stride = prepared.Stride;
        var decoded = kind switch
        {
            Kind.BitmapAscii => DecodeBitmapAscii(data, dataOffset, width, height, destination, stride, out error),
            Kind.GrayAscii => DecodeGrayAscii(data, dataOffset, width, height, maxValue, destination, stride, out error),
            Kind.RgbAscii => DecodeRgbAscii(data, dataOffset, width, height, maxValue, destination, stride, out error),
            Kind.BitmapBinary => DecodeBitmapBinary(data, dataOffset, width, height, destination, stride, out error),
            Kind.GrayBinary => DecodeGrayBinary(data, dataOffset, width, height, maxValue, destination, stride, out error),
            _ => DecodeRgbBinary(data, dataOffset, width, height, maxValue, destination, stride, out error),
        };
        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }

    public static int GetMaxEncodedSize(int width, int height) => 64 + width * height * 4 * 3 + height;

    public static bool TryEncode(in EncodeRequest<PbmEncodeOptions> request, out EncodeResult result)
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

    private static bool EncodeCore(in EncodeRequest<PbmEncodeOptions> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var sourceStride = request.Source.Stride;
        var options = request.Options;
        var destination = request.Destination;

        // ASCII 路径需要先知道灰度标志才能选 P2/P3，必须先扫描。
        // 二进制路径先探测首行：首行有彩色即可确定整图非灰（灰度检测第一个像素不一致就定论），
        // 于是走「P6 边转换边检测」的单遍路径；首行全灰时才做完整扫描，保证灰度输入不多写一遍 RGB。
        var ascii = options.Ascii;
        var gray = false;
        var opaque = true;
        var colorConfirmed = false;
        if (ascii)
        {
            (gray, opaque) = PixelOps.ScanGrayAndAlpha(rgba, sourceStride, width, height);
            if (!opaque)
            {
                error = EncodeError.UnsupportedFeature;
                return false;
            }
        }
        else if (!PixelOps.ScanGrayAndAlpha(rgba, sourceStride, width, 1).AllGray)
        {
            colorConfirmed = true;
        }
        else
        {
            (gray, opaque) = PixelOps.ScanGrayAndAlpha(rgba, sourceStride, width, height);
            if (!opaque)
            {
                error = EncodeError.UnsupportedFeature;
                return false;
            }
        }

        var bound = GetMaxEncodedSize(width, height);
        // 调用方缓冲达到上界时直写目标：ASCII 上界 12 B/px 在 1920x1080 达 24.9 MB，超过池最高档（16 MB），
        // 池租借会退化为每次直分配并多一次整产物拷贝。
        var direct = destination.Length >= bound;
        var rented = direct ? null : ImgCs.Primitives.Memory.BufferPool.Rent(bound);
        var buffer = direct ? destination : rented.AsSpan();
        var returned = false;
        try
        {
            var position = 0;
            if (options.Ascii)
            {
                var magic = gray ? "P2"u8 : "P3"u8;
                magic.CopyTo(buffer);
                position += 2;
                position += WriteAscii(buffer[position..], $"\n{width} {height}\n255\n");
                for (var y = 0; y < height; y++)
                {
                    var row = rgba.Slice(y * sourceStride, width * 4);
                    for (var x = 0; x < width; x++)
                    {
                        if (gray)
                        {
                            position += WriteAsciiByte(buffer[position..], row[x * 4]);
                            buffer[position++] = (byte)' ';
                        }
                        else
                        {
                            position += WriteAsciiByte(buffer[position..], row[x * 4]);
                            buffer[position++] = (byte)' ';
                            position += WriteAsciiByte(buffer[position..], row[x * 4 + 1]);
                            buffer[position++] = (byte)' ';
                            position += WriteAsciiByte(buffer[position..], row[x * 4 + 2]);
                            buffer[position++] = (byte)' ';
                        }
                    }

                    buffer[position++] = (byte)'\n';
                }
            }
            else if (colorConfirmed)
            {
                // 首行已确认彩色：一次转换即完成写出与「全不透明」校验，源数据只读一遍
                buffer[0] = (byte)'P';
                buffer[1] = (byte)'6';
                position = 2;
                position += WriteAscii(buffer[position..], $"\n{width} {height}\n255\n");
                var headerEnd = position;
                if (!PixelOps.RgbaToRgbAndScan(rgba, sourceStride, buffer[position..], width * 3, width, height).AllOpaque)
                {
                    error = EncodeError.UnsupportedFeature;
                    return false;
                }

                position = headerEnd + width * height * 3;
            }
            else
            {
                var magic = gray ? "P5"u8 : "P6"u8;
                magic.CopyTo(buffer);
                position += 2;
                position += WriteAscii(buffer[position..], $"\n{width} {height}\n255\n");
                if (gray)
                {
                    PixelOps.RgbaToGray(rgba, sourceStride, buffer[position..], width, width, height);
                    position += width * height;
                }
                else
                {
                    PixelOps.RgbaToRgb(rgba, sourceStride, buffer[position..], width * 3, width, height);
                    position += width * height * 3;
                }
            }

            if (!direct)
            {
                if (destination.Length < position)
                {
                    bytesWritten = position;
                    error = EncodeError.BufferTooSmall;
                    // 归还交给 finally 的兜底分支：这里若直接归还，finally 会再还一次，
                    // 同一数组进 ArrayPool 两次，随后被两个并发租借者同时持有（别名破坏）。
                    return false;
                }

                buffer[..position].CopyTo(destination);
                ImgCs.Primitives.Memory.BufferPool.Return(rented!);
                returned = true;
            }

            bytesWritten = position;
            return true;
        }
        finally
        {
            // 只在异常路径兜底归还：正常路径已置 returned，避免同一数组归还两次
            if (!returned && rented is not null) ImgCs.Primitives.Memory.BufferPool.Return(rented);
        }
    }

    private static int WriteAscii(Span<byte> destination, string text)
    {
        for (var i = 0; i < text.Length; i++) destination[i] = (byte)text[i];
        return text.Length;
    }

    /// <summary>把 0..255 写成十进制 ASCII（1..3 位），返回写入字节数。替代每像素一次字符串插值。</summary>
    private static int WriteAsciiByte(Span<byte> destination, byte value)
    {
        if (value >= 100)
        {
            destination[0] = (byte)('0' + value / 100);
            destination[1] = (byte)('0' + value / 10 % 10);
            destination[2] = (byte)('0' + value % 10);
            return 3;
        }

        if (value >= 10)
        {
            destination[0] = (byte)('0' + value / 10);
            destination[1] = (byte)('0' + value % 10);
            return 2;
        }

        destination[0] = (byte)('0' + value);
        return 1;
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> data, out Kind kind, out int width, out int height, out int maxValue, out int dataOffset, out DecodeError error)
    {
        kind = Kind.BitmapAscii;
        width = 0;
        height = 0;
        maxValue = 255;
        dataOffset = 0;
        error = DecodeError.None;

        if (data.Length < 3 || data[0] != (byte)'P' || data[1] < (byte)'1' || data[1] > (byte)'6')
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        kind = data[1] switch
        {
            (byte)'1' => Kind.BitmapAscii,
            (byte)'2' => Kind.GrayAscii,
            (byte)'3' => Kind.RgbAscii,
            (byte)'4' => Kind.BitmapBinary,
            (byte)'5' => Kind.GrayBinary,
            _ => Kind.RgbBinary,
        };

        var position = 2;
        if (!TryReadInt(data, ref position, out width, out error)) return false;
        if (!TryReadInt(data, ref position, out height, out error)) return false;
        if (kind is not (Kind.BitmapAscii or Kind.BitmapBinary))
        {
            if (!TryReadInt(data, ref position, out maxValue, out error)) return false;
            if (maxValue is <= 0 or > 65535) { error = DecodeError.InvalidData; return false; }
        }

        if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!DecodeOptions.Default.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }

        // 二进制格式要求头部后恰好一个空白字节。
        if (position >= data.Length) { error = DecodeError.Truncated; return false; }
        if (kind is Kind.BitmapBinary or Kind.GrayBinary or Kind.RgbBinary)
        {
            if (data[position] == (byte)'\r' && position + 1 < data.Length && data[position + 1] == (byte)'\n') position += 2;
            else if (data[position] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0B or 0x0C) position++;
            else { error = DecodeError.InvalidData; return false; }
        }

        dataOffset = position;
        return true;
    }

    /// <summary>
    /// 读一个十进制整数并跳过前置空白与注释。逐字节用 <see cref="System.Runtime.CompilerServices.Unsafe.Add"/> 直读：
    /// 判定语料 P3 每像素 3 个样本、共 620 万次调用，Span 索引的边界检查每字节一次，是本段的主要指令开销。
    /// </summary>
    private static bool TryReadInt(ReadOnlySpan<byte> data, ref int position, out int value, out DecodeError error)
    {
        value = 0;
        error = DecodeError.None;

        var length = data.Length;
        ref var head = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(data);

        // 跳过空白与注释
        while ((uint)position < (uint)length)
        {
            var b = System.Runtime.CompilerServices.Unsafe.Add(ref head, (nint)position);
            if (b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0B or 0x0C)
            {
                position++;
                continue;
            }

            if (b == (byte)'#')
            {
                position++;
                while ((uint)position < (uint)length &&
                       System.Runtime.CompilerServices.Unsafe.Add(ref head, (nint)position) is not (byte)'\n')
                {
                    position++;
                }

                continue;
            }

            break;
        }

        var start = position;

        // 快路径：一次读 4 字节，按「1/2/3 位数字 + 非数字收尾」直接定值，省掉数字循环的逐位迭代。
        // 判定语料 P3 的样本是 0..255，绝大多数落在这三条分支上；第 4 字节仍是数字（4 位以上）
        // 或临近结尾不够 4 字节时回落到下面的通用循环。
        if (position + 4 <= length)
        {
            var word = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
                ref System.Runtime.CompilerServices.Unsafe.Add(ref head, (nint)position));
            var digit0 = (int)(word & 0xFF) - '0';
            var digit1 = (int)((word >> 8) & 0xFF) - '0';
            var digit2 = (int)((word >> 16) & 0xFF) - '0';
            var digit3 = (int)(word >> 24) - '0';

            // 用掩码选择代替三段分支：样本值 0..255 的十进制宽度在 1/2/3 位间分布
            // （实测 4% / 35% / 61%），按宽度分支每数字一次误预测，是剩余成本的主体。
            var two = ((uint)digit1 <= 9 ? 1u : 0u);
            var three = two & ((uint)digit2 <= 9 ? 1u : 0u);
            var four = three & ((uint)digit3 <= 9 ? 1u : 0u);
            if ((uint)digit0 <= 9 && four == 0)
            {
                var oneMask = 1u - two;
                var twoMask = two & (1u - three);
                var threeMask = three;
                value = (int)(((uint)digit0 & -oneMask)
                    | ((uint)(digit0 * 10 + digit1) & -twoMask)
                    | ((uint)(digit0 * 100 + digit1 * 10 + digit2) & -threeMask));
                position += (int)(1 + two + three);
                return true;
            }
        }

        var accumulator = 0;
        while ((uint)position < (uint)length)
        {
            // 无符号比较排除非数字：byte 减 byte 提升为 int，小于 '0' 时得负值，必须按 uint 比较
            var digit = System.Runtime.CompilerServices.Unsafe.Add(ref head, (nint)position) - (byte)'0';
            if ((uint)digit > 9) break;
            if (accumulator > int.MaxValue / 10) { error = DecodeError.InvalidData; return false; }
            accumulator = accumulator * 10 + digit;
            position++;
        }

        if (position == start) { error = length <= start ? DecodeError.Truncated : DecodeError.InvalidData; return false; }
        value = accumulator;
        return true;
    }

    private static bool DecodeBitmapAscii(ReadOnlySpan<byte> data, int offset, int width, int height, Span<byte> destination, int stride, out DecodeError error)
    {
        var position = offset;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (!TryReadIntInRange(data, ref position, 0, 1, out var bit, out error)) return false;
                var value = bit == 1 ? (byte)0 : (byte)255;
                WriteRgba(row, x, value, value, value);
            }
        }

        error = DecodeError.None;
        return true;
    }

    private static bool DecodeGrayAscii(ReadOnlySpan<byte> data, int offset, int width, int height, int maxValue, Span<byte> destination, int stride, out DecodeError error)
    {
        var position = offset;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (!TryReadIntInRange(data, ref position, 0, maxValue, out var sample, out error)) return false;
                var value = ScaleToByte(sample, maxValue);
                WriteRgba(row, x, value, value, value);
            }
        }

        error = DecodeError.None;
        return true;
    }

    private static bool DecodeRgbAscii(ReadOnlySpan<byte> data, int offset, int width, int height, int maxValue, Span<byte> destination, int stride, out DecodeError error)
    {
        var position = offset;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (!TryReadIntInRange(data, ref position, 0, maxValue, out var r, out error)) return false;
                if (!TryReadIntInRange(data, ref position, 0, maxValue, out var g, out error)) return false;
                if (!TryReadIntInRange(data, ref position, 0, maxValue, out var b, out error)) return false;
                WriteRgba(row, x, ScaleToByte(r, maxValue), ScaleToByte(g, maxValue), ScaleToByte(b, maxValue));
            }
        }

        error = DecodeError.None;
        return true;
    }

    /// <summary>RGBA 四字节一次写成 32 位：ASCII 路径每像素原来有四次带边界检查的字节写。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void WriteRgba(Span<byte> row, int pixelIndex, byte red, byte green, byte blue) =>
        System.Runtime.CompilerServices.Unsafe.WriteUnaligned(
            ref row[pixelIndex * 4],
            (uint)(red | (green << 8) | (blue << 16) | 0xFF000000));

    private static bool DecodeBitmapBinary(ReadOnlySpan<byte> data, int offset, int width, int height, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var rowBytes = (width + 7) / 8;
        if (offset + (long)rowBytes * height > data.Length) { error = DecodeError.Truncated; return false; }

        PixelOps.Expand1BitToRgba(data[offset..], rowBytes, destination, stride, width, height);
        return true;
    }

    private static bool DecodeGrayBinary(ReadOnlySpan<byte> data, int offset, int width, int height, int maxValue, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var bytesPerSample = maxValue > 255 ? 2 : 1;
        if (offset + (long)width * height * bytesPerSample > data.Length) { error = DecodeError.Truncated; return false; }

        if (maxValue == 255)
        {
            PixelOps.GrayToRgba(data[offset..], width, destination, stride, width, height);
            return true;
        }

        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var index = offset + (y * width + x) * bytesPerSample;
                var sample = bytesPerSample == 1 ? data[index] : (data[index] << 8) | data[index + 1];
                var value = ScaleToByte(sample, maxValue);
                row[x * 4] = value;
                row[x * 4 + 1] = value;
                row[x * 4 + 2] = value;
                row[x * 4 + 3] = 255;
            }
        }

        return true;
    }

    private static bool DecodeRgbBinary(ReadOnlySpan<byte> data, int offset, int width, int height, int maxValue, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var bytesPerSample = maxValue > 255 ? 2 : 1;
        if (offset + (long)width * height * 3 * bytesPerSample > data.Length) { error = DecodeError.Truncated; return false; }

        if (maxValue == 255)
        {
            PixelOps.Rgb24ToRgba(data[offset..], width * 3, destination, stride, width, height, swapRedBlue: false);
            return true;
        }

        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var index = offset + (y * width + x) * 3 * bytesPerSample;
                for (var c = 0; c < 3; c++)
                {
                    var sample = bytesPerSample == 1
                        ? data[index + c]
                        : (data[index + c * 2] << 8) | data[index + c * 2 + 1];
                    row[x * 4 + c] = ScaleToByte(sample, maxValue);
                }

                row[x * 4 + 3] = 255;
            }
        }

        return true;
    }

    private static byte ScaleToByte(int sample, int maxValue) =>
        maxValue == 255 ? (byte)sample : (byte)((sample * 255 + maxValue / 2) / maxValue);

    private static bool TryReadIntInRange(ReadOnlySpan<byte> data, ref int position, int min, int max, out int value, out DecodeError error)
    {
        if (!TryReadInt(data, ref position, out value, out error)) return false;
        if (value < min || value > max) { error = DecodeError.InvalidData; return false; }
        return true;
    }
}
