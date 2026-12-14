namespace ImgCs;

/// <summary>
/// 图像元数据块快照（ADR-018）。只承载原始字节与少数标量，不做色彩空间转换、不做字段级解析。
/// <para>
/// 生命周期：所有 <see cref="ReadOnlyMemory{T}"/> 成员引用调用方传入的输入缓冲，
/// 不持有独立副本。需要长期持有时由调用方自行 <c>ToArray()</c>。
/// </para>
/// </summary>
public readonly struct ImageMetadata : IEquatable<ImageMetadata>
{
    private readonly ReadOnlyMemory<byte> _iccProfile;
    private readonly ReadOnlyMemory<byte> _exif;
    private readonly ReadOnlyMemory<byte> _xmp;
    private readonly int _orientation;

    /// <summary>构造元数据快照；<paramref name="orientation"/> 越界时按 1 处理。</summary>
    public ImageMetadata(
        ReadOnlyMemory<byte> iccProfile,
        ReadOnlyMemory<byte> exif,
        ReadOnlyMemory<byte> xmp,
        int orientation)
    {
        _iccProfile = iccProfile;
        _exif = exif;
        _xmp = xmp;
        _orientation = orientation is >= 1 and <= 8 ? orientation : 1;
    }

    /// <summary>无任何元数据的空快照。</summary>
    public static ImageMetadata Empty => default;

    /// <summary>是否携带 ICC 色彩配置文件。</summary>
    public bool HasIccProfile => !_iccProfile.IsEmpty;

    /// <summary>是否携带 EXIF 块（TIFF 结构原始字节，不含 JPEG 的 <c>Exif\0\0</c> 标识）。</summary>
    public bool HasExif => !_exif.IsEmpty;

    /// <summary>是否携带 XMP 块（原始 XML 字节）。</summary>
    public bool HasXmp => !_xmp.IsEmpty;

    /// <summary>ICC 配置文件的原始字节（PNG 已解压，JPEG 多段已拼接）。</summary>
    public ReadOnlyMemory<byte> IccProfile => _iccProfile;

    /// <summary>EXIF 块的原始字节（TIFF 结构）。</summary>
    public ReadOnlyMemory<byte> Exif => _exif;

    /// <summary>XMP 块的原始 XML 字节。</summary>
    public ReadOnlyMemory<byte> Xmp => _xmp;

    /// <summary>
    /// EXIF Orientation 值，范围 1..8；无 EXIF 或未定义时为 1（正常方向）。
    /// 语义按 EXIF 2.32 定义：1 正常、2 水平镜像、3 旋转 180°、4 垂直镜像、
    /// 5 转置、6 顺时针 90°、7 反转置、8 逆时针 90°。
    /// </summary>
    public int Orientation => _orientation == 0 ? 1 : _orientation;

    /// <summary>三个块是否都为空。</summary>
    public bool IsEmpty => _iccProfile.IsEmpty && _exif.IsEmpty && _xmp.IsEmpty;

    /// <inheritdoc/>
    // 审计修复（2026-12-14）：按公开 getter 的归一值比较（0 等价于 1），与语义相等一致；
    // 旧实现比原始字段，default 与显式 Orientation=1 判不等。
    public bool Equals(ImageMetadata other) =>
        Orientation == other.Orientation &&
        _iccProfile.Span.SequenceEqual(other._iccProfile.Span) &&
        _exif.Span.SequenceEqual(other._exif.Span) &&
        _xmp.Span.SequenceEqual(other._xmp.Span);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ImageMetadata other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Orientation);
        hash.Add(_iccProfile.Length);
        hash.Add(_exif.Length);
        hash.Add(_xmp.Length);
        return hash.ToHashCode();
    }

    /// <summary>逐块相等（含 Orientation）。</summary>
    public static bool operator ==(ImageMetadata left, ImageMetadata right) => left.Equals(right);

    /// <summary>逐块不等（含 Orientation）。</summary>
    public static bool operator !=(ImageMetadata left, ImageMetadata right) => !left.Equals(right);

    /// <inheritdoc/>
    public override string ToString() =>
        $"icc={_iccProfile.Length}B exif={_exif.Length}B xmp={_xmp.Length}B orientation={Orientation}";
}
