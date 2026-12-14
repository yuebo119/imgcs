// GIF 解码主流程：扩展块遍历、首帧 LZW 解码、调色板展开（含交错与偏移）。
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Gif;

internal static partial class GifCodec
{
    private static bool Decode(ReadOnlySpan<byte> data, Header header, Span<byte> destination, int stride, in DecodeOptions options, out DecodeError error)
    {
        error = DecodeError.None;
        var position = 13 + header.PaletteLength;
        var hasTransparency = header.HasTransparency;

        // 背景按规范忽略；画布默认透明（alpha=0）以免首帧未覆盖区域出现黑边。
        // 2026-11-27 实测：全画布无透明时跳过这 8.3 MB 的 Clear 只快 1.2%（PhotoLike 1.012×、
        // WhiteNoise 0.997×），未达 1.3× 准入线，不设条件分支（--kernel gif-clear-ab）。
        for (var y = 0; y < header.Height; y++)
        {
            destination.Slice(y * stride, header.Width * 4).Clear();
        }

        var transparentIndex = -1;
        var palette = data.Slice(header.PaletteOffset, header.PaletteLength);

        while (position < data.Length)
        {
            var block = data[position++];
            if (block == 0x3B)
            {
                // 结束符之前没有图像块：合法容器但不构成可解码图像。
                error = DecodeError.Incomplete;
                return false;
            }

            if (block == 0x21) // 扩展
            {
                if (position >= data.Length) { error = DecodeError.Truncated; return false; }
                var label = data[position++];
                if (label == 0xF9)
                {
                    if (position + 6 > data.Length) { error = DecodeError.Truncated; return false; }
                    var size = data[position];
                    if (size != 4) { error = DecodeError.InvalidData; return false; }
                    var flags = data[position + 1];
                    transparentIndex = (flags & 0x01) != 0 ? data[position + 4] : -1;
                    hasTransparency = transparentIndex >= 0;
                    position += 5;
                    position++; // 终止符
                    continue;
                }

                if (!SkipSubBlocks(data, ref position, out error)) return false;
                continue;
            }

            if (block != 0x2C) { error = DecodeError.InvalidData; return false; }

            if (position + 9 > data.Length) { error = DecodeError.Truncated; return false; }
            var left = data[position] | data[position + 1] << 8;
            var top = data[position + 2] | data[position + 3] << 8;
            var width = data[position + 4] | data[position + 5] << 8;
            var height = data[position + 6] | data[position + 7] << 8;
            var imageFlags = data[position + 8];
            position += 9;

            var localPalette = palette;
            if ((imageFlags & 0x80) != 0)
            {
                var entries = 1 << ((imageFlags & 0x07) + 1);
                var bytes = entries * 3;
                if (position + bytes > data.Length) { error = DecodeError.Truncated; return false; }
                localPalette = data.Slice(position, bytes).ToArray();
                position += bytes;
            }

            // 审计修复（2026-12-14）：局部与全局调色板都缺失时曾静默解为全零色。
            if (localPalette.Length == 0)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var paletteTable = BuildPaletteTable(localPalette);

            // TP04/§4.2：帧矩形与画布共用 options 生效上限（默认 1 亿），不再用解析层的
            // IsValidAboveDefault（5 亿）放行大帧后按 int 乘法分配（P0-G04）。
            if (!options.IsValid(width, height))
            {
                error = width <= 0 || height <= 0 ? DecodeError.InvalidData : DecodeError.DimensionTooLarge;
                return false;
            }

            var pixelCount = (long)width * height;
            if (pixelCount > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            if (position >= data.Length) { error = DecodeError.Truncated; return false; }

            var minCodeSize = data[position++];
            if (minCodeSize is < 2 or > 8) { error = DecodeError.InvalidData; return false; }

            var lzwData = CollectSubBlocks(data, ref position, out var lzwLength, out error);
            if (lzwData is null) return false;

            // 索引平面池化：GIF 的 LZW 需要整帧索引才能按交错行序散射，
            // 但缓冲本身可复用（ADR-003 检查方式第 1 条：分配不得随尺寸增长）。
            // 池化块的容量大于 width×height，而 LZW 以「写满输出」作为完整性判据，
            // 因此必须显式传实际像素数，不能依赖视图长度。
            using var indicesOwner = new PooledBuffer((int)pixelCount);
            var indices = indicesOwner.View;
            try
            {
                if (!LzwDecoder.TryDecode(lzwData.AsSpan(0, lzwLength), minCodeSize, indices, (int)pixelCount, out error)) return false;

                var interlaced = (imageFlags & 0x40) != 0;
                var rowOrder = interlaced ? InterlacedRows(height) : null;
                var sourceIndex = 0;
                long expandStart = LzwDecoder.ProfileLzw ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                for (var row = 0; row < height; row++)
                {
                    var y = top + (rowOrder is null ? row : rowOrder[row]);
                    if (y < 0 || y >= header.Height) { sourceIndex += width; continue; }
                    var destinationRow = destination.Slice(y * stride, header.Width * 4);
                    var x = 0;

                    // 常见形态（无透明、无偏移、尺寸与画布一致）走调色板查表展开；其余走逐像素
                    if (left == 0 && width == header.Width && transparentIndex < 0)
                    {
                        ref byte dstRef = ref MemoryMarshal.GetReference(destinationRow);
                        var tablePixels = MemoryMarshal.Cast<byte, uint>(paletteTable.AsSpan());
                        for (; x < width; x++)
                        {
                            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, x * 4), tablePixels[indices[sourceIndex++]]);
                        }

                        continue;
                    }

                    for (; x < width; x++)
                    {
                        var targetX = left + x;
                        var index = indices[sourceIndex++];
                        if (targetX < 0 || targetX >= header.Width) continue;
                        if (index == transparentIndex) continue; // 透明像素保留画布底色

                        var colorOffset = index * 3;
                        if (colorOffset + 2 >= localPalette.Length) continue;
                        var offset = targetX * 4;
                        destinationRow[offset] = localPalette[colorOffset];
                        destinationRow[offset + 1] = localPalette[colorOffset + 1];
                        destinationRow[offset + 2] = localPalette[colorOffset + 2];
                        destinationRow[offset + 3] = 255;
                    }
                }
                if (LzwDecoder.ProfileLzw) LzwDecoder.LastExpandMs = (System.Diagnostics.Stopwatch.GetTimestamp() - expandStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            }
            finally
            {
                BufferPool.Return(lzwData);
            }

            return true; // 只解首帧
        }

        // 数据耗尽且未遇结束符/图像块：头之后的块流不完整。
        error = DecodeError.Incomplete;
        return false;
    }
}
