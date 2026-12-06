namespace ImgCs.Codecs.Exr;

internal static class ExrConstants
{
    public const int Magic = 0x01312F76;
    public const int VersionNumber = 2;

    public const int TiledFlag = 0x200;
    public const int LongNamesFlag = 0x400;
    public const int DeepFlag = 0x800;
    public const int MultipartFlag = 0x1000;

    public const int CompressionNone = 0;
    public const int CompressionRle = 1;
    public const int CompressionZips = 2;
    public const int CompressionZip = 3;

    public const int PixelTypeUint = 0;
    public const int PixelTypeHalf = 1;
    public const int PixelTypeFloat = 2;
}

internal readonly struct ExrChannel
{
    public readonly string Name;
    public readonly int PixelType;
    public readonly int BytesPerSample;

    public ExrChannel(string name, int pixelType, int bytesPerSample)
    {
        Name = name;
        PixelType = pixelType;
        BytesPerSample = bytesPerSample;
    }
}

internal sealed class ExrHeader
{
    public readonly int Width;
    public readonly int Height;
    public readonly int XMin;
    public readonly int YMin;
    public readonly int XMax;
    public readonly int YMax;
    public readonly int Compression;
    public readonly int LineOrder;
    public readonly ExrChannel[] Channels;
    public readonly int RIndex;
    public readonly int GIndex;
    public readonly int BIndex;
    public readonly int AIndex;
    public readonly bool HasAlpha;
    public readonly int BitsPerChannel;
    public readonly int BlockHeight;
    public readonly int BlockCount;
    public readonly long[] Offsets;
    public readonly int HeaderEnd;
    public readonly bool IsTiled;
    public readonly int TileWidth;
    public readonly int TileHeight;
    public readonly int TileColumns;
    public readonly int TileRows;

    public ExrHeader(
        int width,
        int height,
        int xMin,
        int yMin,
        int xMax,
        int yMax,
        int compression,
        int lineOrder,
        ExrChannel[] channels,
        int rIndex,
        int gIndex,
        int bIndex,
        int aIndex,
        int bitsPerChannel,
        int blockHeight,
        long[] offsets,
        int headerEnd,
        bool isTiled,
        int tileWidth,
        int tileHeight,
        int tileColumns,
        int tileRows)
    {
        Width = width;
        Height = height;
        XMin = xMin;
        YMin = yMin;
        XMax = xMax;
        YMax = yMax;
        Compression = compression;
        LineOrder = lineOrder;
        Channels = channels;
        RIndex = rIndex;
        GIndex = gIndex;
        BIndex = bIndex;
        AIndex = aIndex;
        HasAlpha = aIndex >= 0;
        BitsPerChannel = bitsPerChannel;
        BlockHeight = blockHeight;
        BlockCount = isTiled
            ? tileColumns * tileRows
            : (height + blockHeight - 1) / blockHeight;
        Offsets = offsets;
        HeaderEnd = headerEnd;
        IsTiled = isTiled;
        TileWidth = tileWidth;
        TileHeight = tileHeight;
        TileColumns = tileColumns;
        TileRows = tileRows;
    }
}
