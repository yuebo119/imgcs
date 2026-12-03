// TIFF 浮点解码分片（ADR-014 / ADR-016）：条带与平铺解压后按 float 写出。
// 与整数解码分片共享 Decompress（同 partial 类的 private 成员）。
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Tiff;

internal static partial class TiffDecoder
{
    /// <summary>浮点 TIFF 解码（SampleFormat=3、32 位），输出 RGBA float；alpha 缺省 1.0（ADR-016）。</summary>
    public static bool TryDecodeFloat(TiffPlan file, ReadOnlySpan<byte> data, Span<float> destination, int strideFloats, out DecodeError error)
    {
        error = DecodeError.None;
        if (!file.IsFloat)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        const int bytesPerSample = 4;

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
                var tileX = index % tileColumnsInt;
                var tileY = index / tileColumnsInt;
                if (tileY >= tileRowsInt) break;

                if (!Decompress(file, data, file.TileOffsets[index], file.TileByteCounts[index], tileBuffer, rowBytesPerTile, file.TileLength, out error)) return false;
                WriteBlockFloat(file, tileBuffer, file.TileWidth, file.TileLength, tileX * file.TileWidth, tileY * file.TileLength, destination, strideFloats);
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
        {
            for (var strip = 0; strip < strips; strip++)
            {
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
                    if (offset < 0 || (long)offset + expected > data.Length) { error = DecodeError.Truncated; return false; }
                    WriteBlockFloat(file, data.Slice(offset, expected), file.Width, rows, 0, startRow, destination, strideFloats);
                    continue;
                }

                if (!Decompress(file, data, file.StripOffsets[strip], file.StripByteCounts[strip], stripBuffer, stripRowBytes, rows, out error)) return false;
                WriteBlockFloat(file, stripBuffer[..expected], file.Width, rows, 0, startRow, destination, strideFloats);
            }
        }

        return true;
    }

    private static void WriteBlockFloat(TiffPlan file, ReadOnlySpan<byte> buffer, int blockWidth, int blockHeight, int blockX, int blockY, Span<float> destination, int strideFloats)
    {
        var samples = file.SamplesPerPixel;
        var pixelStride = samples * 4;
        var maxX = Math.Min(blockWidth, file.Width - blockX);
        if (maxX <= 0) return;

        for (var y = 0; y < blockHeight; y++)
        {
            var targetY = blockY + y;
            if (targetY >= file.Height) break;
            var rowOffset = y * blockWidth * pixelStride;
            var targetRow = targetY * strideFloats;
            for (var x = 0; x < maxX; x++)
            {
                var o = rowOffset + x * pixelStride;
                float r, g, b, a;
                if (file.Photometric == 2)
                {
                    r = ReadFloat(buffer, o, file.LittleEndian);
                    g = ReadFloat(buffer, o + 4, file.LittleEndian);
                    b = ReadFloat(buffer, o + 8, file.LittleEndian);
                    a = samples >= 4 ? ReadFloat(buffer, o + 12, file.LittleEndian) : 1f;
                }
                else
                {
                    r = ReadFloat(buffer, o, file.LittleEndian);
                    g = r;
                    b = r;
                    a = samples >= 2 ? ReadFloat(buffer, o + 4, file.LittleEndian) : 1f;
                }

                var p = targetRow + (blockX + x) * 4;
                destination[p] = r;
                destination[p + 1] = g;
                destination[p + 2] = b;
                destination[p + 3] = a;
            }
        }
    }

    private static float ReadFloat(ReadOnlySpan<byte> buffer, int offset, bool littleEndian)
    {
        var bits = littleEndian
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(offset, 4))
            : System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(buffer.Slice(offset, 4));
        return BitConverter.Int32BitsToSingle(bits);
    }
}
