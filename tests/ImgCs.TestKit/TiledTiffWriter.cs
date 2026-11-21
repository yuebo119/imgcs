// 测试侧公共实现：最小平铺 TIFF 流构造器。参照编码器只写条带，平铺流由本构造器手工产出；
// 覆盖 TileWidth/TileLength/TileOffsets/TileByteCounts 四标签与 tile 行主序布局，无压缩 8 位 RGB。
// 基准矩阵的 TIFF-tiled dec 键与 TiffTests 的正确性用例复用本实现，不复制逻辑。
namespace ImgCs.TestKit;

/// <summary>
/// 手工构造无压缩 8 位 RGB 平铺 TIFF 流。tile 内按行主序排布，边缘 tile 越界部分补 0（解码侧按图像边界裁剪）；
/// tile 尺寸遵循 TIFF 规范 16 倍数约束，默认 256。
/// </summary>
public static class TiledTiffWriter
{
    public const int DefaultTileSize = 256;

    public static byte[] Write(byte[] rgba, int width, int height, int tileSize = DefaultTileSize)
    {
        const int samplesPerPixel = 3;
        var tilesAcross = (width + tileSize - 1) / tileSize;
        var tilesDown = (height + tileSize - 1) / tileSize;
        var tileCount = tilesAcross * tilesDown;
        var rowBytes = tileSize * samplesPerPixel;
        var tileBytes = rowBytes * tileSize;

        // tile 数据：tile 行主序，tile 内逐行取图像像素（越界部分保持补 0）
        var data = new byte[checked(tileCount * tileBytes)];
        for (var ty = 0; ty < tilesDown; ty++)
        {
            for (var tx = 0; tx < tilesAcross; tx++)
            {
                var tileBase = (ty * tilesAcross + tx) * tileBytes;
                for (var r = 0; r < tileSize; r++)
                {
                    var py = ty * tileSize + r;
                    for (var px = 0; px < tileSize; px++)
                    {
                        var pxx = tx * tileSize + px;
                        if (py >= height || pxx >= width) continue;
                        var dst = tileBase + r * rowBytes + px * samplesPerPixel;
                        var src = (py * width + pxx) * 4;
                        data[dst] = rgba[src];
                        data[dst + 1] = rgba[src + 1];
                        data[dst + 2] = rgba[src + 2];
                    }
                }
            }
        }

        // IFD 标签升序：256 Width、257 Height、258 BitsPerSample、259 Compression、262 Photometric、
        // 277 SamplesPerPixel、322 TileWidth、323 TileLength、324 TileOffsets、325 TileByteCounts。
        // count > 4 字节的值放外部数组区；单 tile 时偏移与字节数内嵌在 value 字段。
        var ifdOffset = 8;
        var ifdSize = 2 + 10 * 12 + 4;
        var bpsOffset = ifdOffset + ifdSize;
        var offsetsOffset = bpsOffset + 6;
        var countsOffset = offsetsOffset + 4 * tileCount;
        var dataOffset = countsOffset + (tileCount > 1 ? 4 * tileCount : 0);

        using var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        bw.Write((byte)'I');
        bw.Write((byte)'I');
        bw.Write((short)42);
        bw.Write(ifdOffset);
        bw.Write((short)10);
        void Tag(int tag, short type, int count, int value)
        {
            bw.Write((short)tag);
            bw.Write(type);
            bw.Write(count);
            bw.Write(value);
        }

        Tag(256, 4, 1, width);
        Tag(257, 4, 1, height);
        Tag(258, 3, samplesPerPixel, bpsOffset);
        Tag(259, 3, 1, 1); // Compression: 无压缩
        Tag(262, 3, 1, 2); // PhotometricInterpretation: RGB
        Tag(277, 3, 1, samplesPerPixel);
        Tag(322, 3, 1, tileSize);
        Tag(323, 3, 1, tileSize);
        Tag(324, 4, tileCount, tileCount > 1 ? offsetsOffset : dataOffset);
        Tag(325, 4, tileCount, tileCount > 1 ? countsOffset : tileBytes);
        bw.Write(0); // next IFD
        bw.Write((short)8);
        bw.Write((short)8);
        bw.Write((short)8);
        for (var i = 0; i < tileCount; i++) bw.Write(dataOffset + i * tileBytes);
        if (tileCount > 1) for (var i = 0; i < tileCount; i++) bw.Write(tileBytes);
        bw.Write(data);
        return ms.ToArray();
    }
}
