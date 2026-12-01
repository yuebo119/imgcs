namespace ImgCs.Codecs.Icon;

/// <summary>ICONDIRENTRY 的解析结果。宽高已把 0 展开为 256。</summary>
internal readonly struct IconEntry
{
    public readonly int Width;
    public readonly int Height;
    public readonly int BytesInRes;
    public readonly int ImageOffset;
    public readonly bool IsPng;
    public readonly int HotspotX;
    public readonly int HotspotY;

    public IconEntry(int width, int height, int bytesInRes, int imageOffset, bool isPng, int hotspotX, int hotspotY)
    {
        Width = width;
        Height = height;
        BytesInRes = bytesInRes;
        ImageOffset = imageOffset;
        IsPng = isPng;
        HotspotX = hotspotX;
        HotspotY = hotspotY;
    }
}

/// <summary>容器解析结果：格式、选中条目与条目总数。</summary>
internal readonly struct IconContainer
{
    public readonly ImageFormat Format;
    public readonly IconEntry Entry;
    public readonly int EntryCount;

    public IconContainer(ImageFormat format, IconEntry entry, int entryCount)
    {
        Format = format;
        Entry = entry;
        EntryCount = entryCount;
    }
}
