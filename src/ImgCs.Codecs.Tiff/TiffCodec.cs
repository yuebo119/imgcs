// TIFF 编解码（Adobe TIFF 6.0）：条带与平铺、无压缩/LZW/Deflate/PackBits、Predictor 1/2、灰度/RGB/调色板/Alpha。
// BigTIFF 与多页由 ADR-019/020 接入；Orientation 2 至 8 仍显式拒绝（format-scope 2.1）。
using System.Buffers;
using System.Buffers.Binary;
using ImgCs.Core;
using ImgCs.Primitives.Memory;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Tiff;

internal static class TiffCodec
{
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result) =>
        TryDecodePage(in request, pageIndex: 0, requireSinglePage: true, out result);

    /// <summary>
    /// 按页解码（ADR-019）。<paramref name="requireSinglePage"/> 为 true 时多页直接拒绝，
    /// 保持既有入口行为不变；多页入口传 false。
    /// </summary>
    public static bool TryDecodePage(in DecodeRequest request, int pageIndex, bool requireSinglePage, out DecodeResult result)
    {
        if (!TiffParser.TryParsePage(request.Input, pageIndex, requireSinglePage, out var file, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Tiff, file.Width, file.Height, (byte)file.BitsPerSample, file.HasAlpha, isInterlaced: false);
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

        // 浮点像素走专用 float 入口（ADR-016）；RGBA8 通用路径不做 tone mapping。
        if (file.IsFloat)
        {
            result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
            return false;
        }

        var decoded = TiffDecoder.TryDecode(file, request.Input, destination.Pixels, destination.Stride, out error);
        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }

    // w×h×3 × 2：Deflate 档的不可压缩膨胀上界（literal 最深 15 bit ≈ 1.875×；白噪声实测产物 7.78 MB 曾超旧上界 6.22 MB，靠池桶对齐掩盖）。
    // 平铺最坏情形：TileWidth 上限 256，两轴各补 255 像素，tile 偏移/长度表 16 B/tile。
    public static int GetMaxEncodedSize(int width, int height)
    {
        var padWidth = (long)width + 255;
        var padHeight = (long)height + 255;
        var tiles = (long)((width + 15) / 16) * ((height + 15) / 16);
        var bound = 8 + 64 * 20 + 4 + padWidth * padHeight * 6 + tiles * 16 + 1024;
        return bound > int.MaxValue ? int.MaxValue : (int)bound;
    }

    /// <summary>浮点 TIFF 编码上界：RGB float（12 B/像素）× 2 + 标签区。</summary>
    public static int GetMaxEncodedSizeFloat(int width, int height)
    {
        var bound = 8 + 64 * 16 + 4 + 12L * width * height * 2 + 1024;
        return bound > int.MaxValue ? int.MaxValue : (int)bound;
    }

    /// <summary>浮点 TIFF 解码（SampleFormat=3、32 位）；输出 RGBA float，alpha 缺省 1.0（ADR-016）。</summary>
    public static bool TryDecodeFloat(ReadOnlySpan<byte> data, out float[] rgba, out ImageInfo info, out DecodeError error, in DecodeOptions options)
    {
        rgba = [];
        info = default;
        if (!TryParseFloatPlan(data, options, out var file, out error)) return false;

        var count = (long)file.Width * file.Height * 4;
        if (count > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var pixels = new float[(int)count];
        if (!TiffDecoder.TryDecodeFloat(file, data, pixels, file.Width * 4, out error))
        {
            rgba = [];
            return false;
        }

        rgba = pixels;
        info = FloatInfo(in file);
        return true;
    }

    /// <summary>浮点 TIFF 解码到调用方缓冲；<paramref name="strideFloats"/> 以 float 计。</summary>
    public static bool TryDecodeFloatInto(
        ReadOnlySpan<byte> data,
        Span<float> destination,
        int strideFloats,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options)
    {
        info = default;
        if (!TryParseFloatPlan(data, options, out var file, out error)) return false;

        if (strideFloats < file.Width * 4 ||
            destination.Length < (long)strideFloats * (file.Height - 1) + (long)file.Width * 4)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        if (!TiffDecoder.TryDecodeFloat(file, data, destination, strideFloats, out error)) return false;

        info = FloatInfo(in file);
        return true;
    }

    private static bool TryParseFloatPlan(
        ReadOnlySpan<byte> data,
        in DecodeOptions options,
        out TiffPlan file,
        out DecodeError error)
    {
        file = default;
        if (!TiffParser.TryParse(data, out file, out error)) return false;

        if (!file.IsFloat)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!options.IsInputLengthValid(data.Length) || !options.IsValid(file.Width, file.Height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        return true;
    }

    private static ImageInfo FloatInfo(in TiffPlan file) =>
        new(ImageFormat.Tiff, file.Width, file.Height, 32, file.HasAlpha, isInterlaced: false);

    /// <summary>浮点 TIFF 编码：RGB float 条带，可选 Deflate。</summary>
    public static bool TryEncodeFloat(
        ReadOnlySpan<float> rgba,
        int width,
        int height,
        int sourceStride,
        in TiffFloatEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        if (width <= 0 || height <= 0 || sourceStride < width * 4)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!DecodeOptions.Default.IsValid(width, height))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        if (options.Compression is not (TiffCompression.None or TiffCompression.Deflate))
        {
            error = EncodeError.UnsupportedFeature;
            return false;
        }

        var rowBytes = width * 12;
        var rawBytes = rowBytes * height;
        const int entryCount = 11;
        const int ifdOffset = 8;
        var ifdBytes = 2 + entryCount * 12 + 4;
        var bitsOffset = ifdOffset + ifdBytes;
        var formatOffset = bitsOffset + 6;
        var pixelOffset = formatOffset + 6;

        byte[]? raw = null;
        byte[]? compressed = null;
        try
        {
            var rawSpan = (raw = ArrayPool<byte>.Shared.Rent(rawBytes)).AsSpan(0, rawBytes);
            for (var y = 0; y < height; y++)
            {
                var sourceRow = rgba.Slice(y * sourceStride, width * 4);
                var targetRow = rawSpan.Slice(y * rowBytes, rowBytes);
                for (var x = 0; x < width; x++)
                {
                    var s = x * 4;
                    var d = x * 12;
                    BinaryPrimitives.WriteInt32LittleEndian(targetRow[d..], BitConverter.SingleToInt32Bits(sourceRow[s]));
                    BinaryPrimitives.WriteInt32LittleEndian(targetRow[(d + 4)..], BitConverter.SingleToInt32Bits(sourceRow[s + 1]));
                    BinaryPrimitives.WriteInt32LittleEndian(targetRow[(d + 8)..], BitConverter.SingleToInt32Bits(sourceRow[s + 2]));
                }
            }

            ReadOnlySpan<byte> pixelData = rawSpan;
            var compression = 1;
            var compressedLength = 0;
            if (options.Compression == TiffCompression.Deflate)
            {
                compression = 8;
                compressed = Deflate(rawSpan, out compressedLength);
                pixelData = compressed.AsSpan(0, compressedLength);
            }

            var total = pixelOffset + pixelData.Length;
            if (destination.Length < total)
            {
                bytesWritten = total;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            destination[0] = (byte)'I';
            destination[1] = (byte)'I';
            BinaryPrimitives.WriteUInt16LittleEndian(destination[2..], 42);
            BinaryPrimitives.WriteInt32LittleEndian(destination[4..], ifdOffset);

            BinaryPrimitives.WriteUInt16LittleEndian(destination[ifdOffset..], entryCount);
            var cursor = ifdOffset + 2;
            cursor = WriteEntry(destination, cursor, 256, 3, 1, width);
            cursor = WriteEntry(destination, cursor, 257, 3, 1, height);
            cursor = WriteEntry(destination, cursor, 258, 3, 3, bitsOffset);
            cursor = WriteEntry(destination, cursor, 259, 3, 1, compression);
            cursor = WriteEntry(destination, cursor, 262, 3, 1, 2);
            cursor = WriteEntry(destination, cursor, 273, 4, 1, pixelOffset);
            cursor = WriteEntry(destination, cursor, 277, 3, 1, 3);
            cursor = WriteEntry(destination, cursor, 278, 3, 1, height);
            cursor = WriteEntry(destination, cursor, 279, 4, 1, pixelData.Length);
            cursor = WriteEntry(destination, cursor, 284, 3, 1, 1);
            WriteEntry(destination, cursor, 339, 3, 3, formatOffset);
            BinaryPrimitives.WriteInt32LittleEndian(destination[(ifdOffset + 2 + entryCount * 12)..], 0);

            for (var i = 0; i < 3; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(destination[(bitsOffset + i * 2)..], 32);
                BinaryPrimitives.WriteUInt16LittleEndian(destination[(formatOffset + i * 2)..], 3);
            }

            pixelData.CopyTo(destination[pixelOffset..]);
            bytesWritten = total;
            return true;
        }
        finally
        {
            if (raw is not null) ArrayPool<byte>.Shared.Return(raw);
            if (compressed is not null) BufferPool.Return(compressed);
        }
    }

    public static bool TryEncode(in EncodeRequest<TiffEncodeOptions> request, out EncodeResult result)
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

    private static bool EncodeCore(in EncodeRequest<TiffEncodeOptions> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var sourceStride = request.Source.Stride;
        var options = request.Options;
        var destination = request.Destination;

        if (options.Tiling)
        {
            return EncodeTiled(rgba, width, height, sourceStride, options, destination, out bytesWritten, out error);
        }

        var rowBytes = width * 3;
        var rawBytes = rowBytes * height;

        // 布局：头 8 + IFD(2+10*12+4) + 位深数组 6 + 像素数据（末段长度因压缩档而异，前段与压缩无关）
        const int entryCount = 10;
        const int ifdOffset = 8;
        const int ifdBytes = 2 + entryCount * 12 + 4;
        const int bitsOffset = ifdOffset + ifdBytes;
        const int pixelOffset = bitsOffset + 6;

        // 无压缩档的像素数据长度已知（w×h×3），调用方缓冲放得下时直接写目标，
        // 省掉 raw 中转与整产物一次拷贝（1920×1080 为 6.22 MB）。Deflate/LZW 档必须先有完整 raw 才能压缩，不适用。
        if (options.Compression is not (TiffCompression.None or TiffCompression.Deflate or TiffCompression.Lzw))
        {
            bytesWritten = 0;
            error = EncodeError.UnsupportedFeature;
            return false;
        }

        var direct = options.Compression == TiffCompression.None && destination.Length >= pixelOffset + rawBytes;

        byte[]? raw = null;
        byte[]? compressed = null;
        try
        {
            Span<byte> rawSpan = direct
                ? destination.Slice(pixelOffset, rawBytes)
                : (raw = ArrayPool<byte>.Shared.Rent(rawBytes)).AsSpan(0, rawBytes);
            PixelOps.RgbaToRgb(rgba, sourceStride, rawSpan, rowBytes, width, height);

            ReadOnlySpan<byte> pixelData = rawSpan;
            var compression = 1;
            var compressedLength = 0;
            if (options.Compression == TiffCompression.Deflate)
            {
                compression = 8;
                compressed = Deflate(rawSpan, out compressedLength);
                pixelData = compressed.AsSpan(0, compressedLength);
            }
            else if (options.Compression == TiffCompression.Lzw)
            {
                compression = 5;
                compressed = TiffLzwEncoder.Encode(rawSpan, out compressedLength);
                pixelData = compressed.AsSpan(0, compressedLength);
            }

            var total = pixelOffset + pixelData.Length;

            if (destination.Length < total)
            {
                bytesWritten = total;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            destination[0] = (byte)'I';
            destination[1] = (byte)'I';
            BinaryPrimitives.WriteUInt16LittleEndian(destination[2..], 42);
            BinaryPrimitives.WriteInt32LittleEndian(destination[4..], ifdOffset);

            BinaryPrimitives.WriteUInt16LittleEndian(destination[ifdOffset..], entryCount);
            var cursor = ifdOffset + 2;
            cursor = WriteEntry(destination, cursor, 256, 3, 1, width);
            cursor = WriteEntry(destination, cursor, 257, 3, 1, height);
            cursor = WriteEntry(destination, cursor, 258, 3, 3, bitsOffset);
            cursor = WriteEntry(destination, cursor, 259, 3, 1, compression);
            cursor = WriteEntry(destination, cursor, 262, 3, 1, 2);
            cursor = WriteEntry(destination, cursor, 273, 4, 1, pixelOffset);
            cursor = WriteEntry(destination, cursor, 277, 3, 1, 3);
            cursor = WriteEntry(destination, cursor, 278, 3, 1, height);
            cursor = WriteEntry(destination, cursor, 279, 4, 1, pixelData.Length);
            cursor = WriteEntry(destination, cursor, 284, 3, 1, 1);
            BinaryPrimitives.WriteInt32LittleEndian(destination[(ifdOffset + 2 + entryCount * 12)..], 0);

            BinaryPrimitives.WriteUInt16LittleEndian(destination[bitsOffset..], 8);
            BinaryPrimitives.WriteUInt16LittleEndian(destination[(bitsOffset + 2)..], 8);
            BinaryPrimitives.WriteUInt16LittleEndian(destination[(bitsOffset + 4)..], 8);
            // 直写态像素已经落在 destination[pixelOffset..]，再拷一次会自己覆盖自己
            if (!direct) pixelData.CopyTo(destination[pixelOffset..]);

            bytesWritten = total;
            return true;
        }
        finally
        {
            if (raw is not null) ArrayPool<byte>.Shared.Return(raw);
            if (compressed is not null) BufferPool.Return(compressed);
        }
    }

    /// <summary>平铺编码（8 位 RGB）：边缘补满、行主序，逐 tile 压缩后拼接（ADR-016）。</summary>
    private static bool EncodeTiled(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        in TiffEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var tileSize = options.TileWidth;
        if (tileSize < 16 || tileSize > 256 || tileSize % 16 != 0)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (options.Compression is not (TiffCompression.None or TiffCompression.Deflate or TiffCompression.Lzw))
        {
            error = EncodeError.UnsupportedFeature;
            return false;
        }

        var tileColumns = (width + tileSize - 1) / tileSize;
        var tileRows = (height + tileSize - 1) / tileSize;
        var tileCount = tileColumns * tileRows;
        var tileRawLength = tileSize * tileSize * 3;
        if (tileCount <= 0 || (long)tileCount * 16 + 4096 > int.MaxValue)
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        const int entryCount = 11;
        const int ifdOffset = 8;
        var ifdBytes = 2 + entryCount * 12 + 4;
        var bitsOffset = ifdOffset + ifdBytes;
        // tileCount == 1 时 TIFF 要求把偏移/长度直接内联在 IFD 条目中，不写数组。
        var singleTile = tileCount == 1;
        var offsetsArrayOffset = bitsOffset + 6;
        var countsArrayOffset = offsetsArrayOffset + (singleTile ? 0 : 4 * tileCount);
        var dataOffset = offsetsArrayOffset + (singleTile ? 0 : 8 * tileCount);

        var tileRaw = ArrayPool<byte>.Shared.Rent(tileRawLength);
        var compressed = BufferPool.Rent(tileRawLength * 2 + 1024);
        try
        {
            var rawSpan = tileRaw.AsSpan(0, tileRawLength);

            // 第一遍：压缩并累计精确长度（压缩确定性保证第二遍尺寸一致）。
            long dataTotal = 0;
            var compression = options.Compression switch
            {
                TiffCompression.Deflate => 8,
                TiffCompression.Lzw => 5,
                _ => 1,
            };
            for (var tile = 0; tile < tileCount; tile++)
            {
                FillTile(rawSpan, tileSize, tile % tileColumns, tile / tileColumns, rgba, sourceStride, width, height);
                dataTotal += CompressTile(rawSpan, options.Compression, compressed);
            }

            var total = dataOffset + dataTotal;
            if (total > int.MaxValue)
            {
                error = EncodeError.DimensionTooLarge;
                return false;
            }

            if (destination.Length < total)
            {
                bytesWritten = (int)total;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            destination[0] = (byte)'I';
            destination[1] = (byte)'I';
            BinaryPrimitives.WriteUInt16LittleEndian(destination[2..], 42);
            BinaryPrimitives.WriteInt32LittleEndian(destination[4..], ifdOffset);

            BinaryPrimitives.WriteUInt16LittleEndian(destination[ifdOffset..], entryCount);
            var cursor = ifdOffset + 2;
            cursor = WriteEntry(destination, cursor, 256, 3, 1, width);
            cursor = WriteEntry(destination, cursor, 257, 3, 1, height);
            cursor = WriteEntry(destination, cursor, 258, 3, 3, bitsOffset);
            cursor = WriteEntry(destination, cursor, 259, 3, 1, compression);
            cursor = WriteEntry(destination, cursor, 262, 3, 1, 2);
            cursor = WriteEntry(destination, cursor, 277, 3, 1, 3);
            cursor = WriteEntry(destination, cursor, 284, 3, 1, 1);
            cursor = WriteEntry(destination, cursor, 322, 3, 1, tileSize);
            cursor = WriteEntry(destination, cursor, 323, 3, 1, tileSize);
            cursor = WriteEntry(destination, cursor, 324, 4, singleTile ? 1 : tileCount, singleTile ? dataOffset : offsetsArrayOffset);
            cursor = WriteEntry(destination, cursor, 325, 4, singleTile ? 1 : tileCount, singleTile ? (int)dataTotal : countsArrayOffset);
            BinaryPrimitives.WriteInt32LittleEndian(destination[(ifdOffset + 2 + entryCount * 12)..], 0);

            for (var i = 0; i < 3; i++) BinaryPrimitives.WriteUInt16LittleEndian(destination[(bitsOffset + i * 2)..], 8);

            // 第二遍：压缩并按偏移表写出。
            var dataCursor = dataOffset;
            for (var tile = 0; tile < tileCount; tile++)
            {
                FillTile(rawSpan, tileSize, tile % tileColumns, tile / tileColumns, rgba, sourceStride, width, height);
                var length = CompressTile(rawSpan, options.Compression, compressed);
                compressed.AsSpan(0, length).CopyTo(destination[dataCursor..]);
                if (!singleTile)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(destination[(offsetsArrayOffset + tile * 4)..], dataCursor);
                    BinaryPrimitives.WriteInt32LittleEndian(destination[(countsArrayOffset + tile * 4)..], length);
                }

                dataCursor += length;
            }

            bytesWritten = (int)total;
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(tileRaw);
            BufferPool.Return(compressed);
        }
    }

    /// <summary>把单个 tile 从 RGBA 源填入 RGB 缓冲，越界按边缘复制。</summary>
    private static void FillTile(
        Span<byte> tile,
        int tileSize,
        int tileX,
        int tileY,
        ReadOnlySpan<byte> rgba,
        int sourceStride,
        int width,
        int height)
    {
        for (var y = 0; y < tileSize; y++)
        {
            var sourceY = Math.Min(tileY * tileSize + y, height - 1);
            var row = rgba.Slice(sourceY * sourceStride, width * 4);
            var targetRow = tile.Slice(y * tileSize * 3, tileSize * 3);
            for (var x = 0; x < tileSize; x++)
            {
                var sourceX = Math.Min(tileX * tileSize + x, width - 1);
                var s = sourceX * 4;
                var d = x * 3;
                targetRow[d] = row[s];
                targetRow[d + 1] = row[s + 1];
                targetRow[d + 2] = row[s + 2];
            }
        }
    }

    /// <summary>压缩单个 tile 到共享缓冲；返回长度。</summary>
    private static int CompressTile(ReadOnlySpan<byte> raw, TiffCompression compression, byte[] buffer)
    {
        switch (compression)
        {
            case TiffCompression.None:
                raw.CopyTo(buffer);
                return raw.Length;
            case TiffCompression.Deflate:
            {
                var result = Deflate(raw, out var length);
                result.AsSpan(0, length).CopyTo(buffer);
                BufferPool.Return(result);
                return length;
            }
            default:
            {
                var result = TiffLzwEncoder.Encode(raw, out var length);
                result.AsSpan(0, length).CopyTo(buffer);
                BufferPool.Return(result);
                return length;
            }
        }
    }

    private static byte[] Deflate(ReadOnlySpan<byte> raw, out int length) => ZlibCompressor.Compress(raw, out length);

    private static int WriteEntry(Span<byte> data, int offset, ushort tag, ushort type, int count, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], tag);
        BinaryPrimitives.WriteUInt16LittleEndian(data[(offset + 2)..], type);
        BinaryPrimitives.WriteInt32LittleEndian(data[(offset + 4)..], count);
        if (type == 3 && count == 1)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data[(offset + 8)..], (ushort)value);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(data[(offset + 8)..], value);
        }

        return offset + 12;
    }
}
