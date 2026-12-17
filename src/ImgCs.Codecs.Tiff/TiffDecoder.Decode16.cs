// TIFF 16 位直出（ADR-037）：16 位无符号源直接写 Rgba64 / Rgb48 / Gray16，不经 8 位降位中转。
using System.Buffers.Binary;
using System.Threading;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Tiff;

internal static partial class TiffDecoder
{
    public static bool TryDecode16(
        TiffPlan file,
        ReadOnlySpan<byte> data,
        Span<byte> destination,
        int stride,
        PixelFormat format,
        CancellationToken cancellationToken,
        out DecodeError error)
    {
        error = DecodeError.None;
        var bpp = format switch
        {
            PixelFormat.Rgba64 => 8,
            PixelFormat.Rgb48 => 6,
            PixelFormat.Gray16 => 2,
            _ => 0,
        };
        if (bpp == 0 || file.BitsPerSample != 16 || file.IsFloat)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        const int bytesPerSample = 2;
        if (file.TileOffsets.Length > 0)
        {
            var tileColumns = ((long)file.Width + file.TileWidth - 1) / file.TileWidth;
            var tileRows = ((long)file.Height + file.TileLength - 1) / file.TileLength;
            if (tileColumns > int.MaxValue || tileRows > int.MaxValue || tileColumns * tileRows > file.TileOffsets.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var rowBytesPerTileLong = (long)file.TileWidth * file.SamplesPerPixel * bytesPerSample;
            var tileBufferLength = rowBytesPerTileLong * file.TileLength;
            if (rowBytesPerTileLong > int.MaxValue || tileBufferLength > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            var rowBytesPerTile = (int)rowBytesPerTileLong;
            var tileColumnsInt = (int)tileColumns;
            var tileRowsInt = (int)tileRows;
            using var tileOwner = new PooledBuffer((int)tileBufferLength);
            var tileBuffer = tileOwner.View;
            for (var index = 0; index < file.TileOffsets.Length; index++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    error = DecodeError.Cancelled;
                    return false;
                }

                var tileX = index % tileColumnsInt;
                var tileY = index / tileColumnsInt;
                if (tileY >= tileRowsInt) break;

                if (!Decompress(file, data, file.TileOffsets[index], file.TileByteCounts[index], tileBuffer, rowBytesPerTile, file.TileLength, out error)) return false;
                ApplyPredictor(file, tileBuffer, file.TileWidth, file.TileLength, out error);
                if (error != DecodeError.None) return false;

                WriteBlock16(file, tileBuffer, file.TileWidth, file.TileLength, tileX * file.TileWidth, tileY * file.TileLength, destination, stride, format, bpp);
            }

            return true;
        }

        var strips = file.StripOffsets.Length;
        if (strips == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var rowsPerStrip = file.RowsPerStrip;
        if (rowsPerStrip <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var stripRowBytesLong = (long)file.Width * file.SamplesPerPixel * bytesPerSample;
        var stripBufferLength = stripRowBytesLong * Math.Min(rowsPerStrip, file.Height);
        if (stripRowBytesLong > int.MaxValue || stripBufferLength > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var stripRowBytes = (int)stripRowBytesLong;
        using var stripOwner = new PooledBuffer((int)stripBufferLength);
        var stripBuffer = stripOwner.View;
        for (var strip = 0; strip < strips; strip++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                error = DecodeError.Cancelled;
                return false;
            }

            var startRowLong = (long)strip * rowsPerStrip;
            if (startRowLong >= file.Height) break;
            var startRow = (int)startRowLong;
            var rows = Math.Min(rowsPerStrip, file.Height - startRow);
            var expectedLong = stripRowBytesLong * rows;
            if (expectedLong > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            var expected = (int)expectedLong;
            if (file.Compression == 1 && file.Predictor != 2)
            {
                var offset = file.StripOffsets[strip];
                if (offset < 0 || (long)offset + expected > data.Length)
                {
                    error = DecodeError.Truncated;
                    return false;
                }

                WriteBlock16(file, data.Slice(offset, expected), file.Width, rows, 0, startRow, destination, stride, format, bpp);
                continue;
            }

            if (!Decompress(file, data, file.StripOffsets[strip], file.StripByteCounts[strip], stripBuffer, stripRowBytes, rows, out error)) return false;
            ApplyPredictor(file, stripBuffer, file.Width, rows, out error);
            if (error != DecodeError.None) return false;
            WriteBlock16(file, stripBuffer[..expected], file.Width, rows, 0, startRow, destination, stride, format, bpp);
        }

        return true;
    }

    private static void WriteBlock16(
        TiffPlan file,
        ReadOnlySpan<byte> buffer,
        int blockWidth,
        int blockHeight,
        int blockX,
        int blockY,
        Span<byte> destination,
        int stride,
        PixelFormat format,
        int bpp)
    {
        var samples = file.SamplesPerPixel;
        var pixelStride = samples * 2;
        var rowBytes = blockWidth * pixelStride;
        var maxX = Math.Min(blockWidth, file.Width - blockX);
        if (maxX <= 0) return;

        for (var row = 0; row < blockHeight; row++)
        {
            var y = blockY + row;
            if (y >= file.Height) break;
            var sourceRow = row * rowBytes;
            var targetRow = y * stride + blockX * bpp;
            for (var x = 0; x < maxX; x++)
            {
                var offset = sourceRow + x * pixelStride;
                var target = targetRow + x * bpp;
                ushort r, g, b;
                var a = (ushort)65535;
                switch (file.Photometric)
                {
                    case 0:
                    case 1:
                    {
                        var gray = ReadRaw16(file, buffer, offset);
                        if (file.Photometric == 0) gray = (ushort)(65535 - gray);
                        r = g = b = gray;
                        if (samples >= 2) a = ReadRaw16(file, buffer, offset + 2);
                        break;
                    }

                    case 2:
                    {
                        r = ReadRaw16(file, buffer, offset);
                        g = ReadRaw16(file, buffer, offset + 2);
                        b = ReadRaw16(file, buffer, offset + 4);
                        if (samples >= 4)
                        {
                            a = ReadRaw16(file, buffer, offset + 6);
                            if (file.AlphaAssociated && a != 0 && a != 65535)
                            {
                                r = Unpremultiply16(r, a);
                                g = Unpremultiply16(g, a);
                                b = Unpremultiply16(b, a);
                            }
                        }

                        break;
                    }

                    case 3:
                    {
                        var index = ReadRaw16(file, buffer, offset);
                        var colorMap = file.ColorMap;
                        var entries = colorMap.Length / 3;
                        if (index >= entries)
                        {
                            r = g = b = 0;
                        }
                        else
                        {
                            r = (ushort)colorMap[index];
                            g = (ushort)colorMap[entries + index];
                            b = (ushort)colorMap[2 * entries + index];
                        }

                        break;
                    }

                    default:
                        r = g = b = 0;
                        break;
                }

                WritePixel16(destination, target, format, r, g, b, a);
            }
        }
    }

    private static ushort ReadRaw16(TiffPlan file, ReadOnlySpan<byte> buffer, int offset) =>
        file.LittleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(offset, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(buffer.Slice(offset, 2));

    private static ushort Unpremultiply16(ushort color, ushort alpha) =>
        (ushort)Math.Min(65535L, (long)color * 65535 / alpha);

    private static void WritePixel16(Span<byte> destination, int offset, PixelFormat format, ushort r, ushort g, ushort b, ushort a)
    {
        switch (format)
        {
            case PixelFormat.Rgba64:
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), r);
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset + 2, 2), g);
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset + 4, 2), b);
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset + 6, 2), a);
                break;

            case PixelFormat.Rgb48:
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), r);
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset + 2, 2), g);
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset + 4, 2), b);
                break;

            case PixelFormat.Gray16:
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), r);
                break;
        }
    }
}
