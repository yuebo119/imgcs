namespace ImgCs;

/// <summary>解码输出区域（像素坐标，原点左上）。</summary>
public readonly struct PixelRegion
{
    /// <summary>构造区域；坐标与尺寸由调用方保证落在源图内。</summary>
    public PixelRegion(int x, int y, int width, int height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    /// <summary>区域左上角 X 坐标。</summary>
    public int X { get; }

    /// <summary>区域左上角 Y 坐标。</summary>
    public int Y { get; }

    /// <summary>区域宽度，必须大于 0。</summary>
    public int Width { get; }

    /// <summary>区域高度，必须大于 0。</summary>
    public int Height { get; }
}