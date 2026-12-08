// 元数据读取与 EXIF Orientation 转正（ADR-018）。
// 样本手工构造：块级字节可控，不依赖对照实现是否写元数据。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Metadata")]
public class MetadataTests
{
    /// <summary>构造最小 TIFF 结构，只含一个 Orientation 条目。</summary>
    private static byte[] BuildExifTiff(int orientation, bool littleEndian = true)
    {
        var buffer = new byte[26]; // 8 头 + 2 条目数 + 12 条目 + 4 next-IFD
        if (littleEndian)
        {
            buffer[0] = (byte)'I';
            buffer[1] = (byte)'I';
            buffer[2] = 0x2A;
            buffer[3] = 0x00;
            buffer[4] = 0x08; // IFD0 偏移
            buffer[8] = 0x01; // 条目数
            buffer[10] = 0x12; // tag 274
            buffer[11] = 0x01;
            buffer[12] = 0x03; // SHORT
            buffer[14] = 0x01; // count 1
            buffer[18] = (byte)orientation;
        }
        else
        {
            buffer[0] = (byte)'M';
            buffer[1] = (byte)'M';
            buffer[2] = 0x00;
            buffer[3] = 0x2A;
            buffer[7] = 0x08;
            buffer[9] = 0x01;
            buffer[10] = 0x01;
            buffer[11] = 0x12;
            buffer[12] = 0x00;
            buffer[13] = 0x03;
            buffer[17] = 0x01;
            buffer[18] = (byte)orientation;
        }

        return buffer;
    }

    /// <summary>把块追加进 PNG：在 IEND 之前插入。</summary>
    private static byte[] InsertPngChunk(byte[] png, string type, byte[] payload)
    {
        var iend = FindIend(png);
        var chunk = BuildChunk(type, payload);
        var result = new byte[png.Length + chunk.Length];
        png.AsSpan(0, iend).CopyTo(result);
        chunk.CopyTo(result.AsSpan(iend));
        png.AsSpan(iend).CopyTo(result.AsSpan(iend + chunk.Length));
        return result;
    }

    private static int FindIend(byte[] png)
    {
        for (var i = 8; i + 8 <= png.Length;)
        {
            var length = (png[i] << 24) | (png[i + 1] << 16) | (png[i + 2] << 8) | png[i + 3];
            if (png[i + 4] == 'I' && png[i + 5] == 'E' && png[i + 6] == 'N' && png[i + 7] == 'D') return i;
            i += 12 + length;
        }

        throw new InvalidOperationException("PNG 缺少 IEND");
    }

    private static byte[] BuildChunk(string type, byte[] payload)
    {
        var chunk = new byte[12 + payload.Length];
        var length = payload.Length;
        chunk[0] = (byte)(length >> 24);
        chunk[1] = (byte)(length >> 16);
        chunk[2] = (byte)(length >> 8);
        chunk[3] = (byte)length;
        for (var i = 0; i < 4; i++) chunk[4 + i] = (byte)type[i];
        payload.CopyTo(chunk.AsSpan(8));

        var crc = Crc32ForChunk(chunk.AsSpan(4, 4 + payload.Length));
        chunk[8 + payload.Length] = (byte)(crc >> 24);
        chunk[9 + payload.Length] = (byte)(crc >> 16);
        chunk[10 + payload.Length] = (byte)(crc >> 8);
        chunk[11 + payload.Length] = (byte)crc;
        return chunk;
    }

    private static uint Crc32ForChunk(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return crc ^ 0xFFFFFFFFu;
    }

    /// <summary>用最小 zlib 头 + stored block 压缩（测试只关心能否解出原字节）。</summary>
    private static byte[] StoredZlib(byte[] raw)
    {
        // zlib 头 0x78 0x01，随后一个或多个 stored block，末尾 adler32
        var blocks = (raw.Length + 65534) / 65535;
        if (blocks == 0) blocks = 1;
        var output = new List<byte>(raw.Length + blocks * 5 + 6) { 0x78, 0x01 };
        var offset = 0;
        for (var i = 0; i < blocks; i++)
        {
            var size = Math.Min(65535, raw.Length - offset);
            var final = i == blocks - 1;
            output.Add((byte)(final ? 1 : 0));
            output.Add((byte)(size & 0xFF));
            output.Add((byte)(size >> 8));
            output.Add((byte)(~size & 0xFF));
            output.Add((byte)((~size >> 8) & 0xFF));
            for (var k = 0; k < size; k++) output.Add(raw[offset + k]);
            offset += size;
        }

        uint a = 1, b = 0;
        foreach (var v in raw)
        {
            a = (a + v) % 65521;
            b = (b + a) % 65521;
        }

        var adler = (b << 16) | a;
        output.Add((byte)(adler >> 24));
        output.Add((byte)(adler >> 16));
        output.Add((byte)(adler >> 8));
        output.Add((byte)adler);
        return output.ToArray();
    }

    [Fact]
    public void Png_ReadsExifOrientation()
    {
        var png = PngFixtures.Encode(8, 8);
        var withExif = InsertPngChunk(png, "eXIf", BuildExifTiff(6));

        Assert.True(ImgCs.ImageCodec.TryReadMetadata(withExif, out var metadata, out var error), error.ToString());
        Assert.Equal(6, metadata.Orientation);
        Assert.True(metadata.HasExif);
        Assert.False(metadata.HasIccProfile);
    }

    [Fact]
    public void Png_ReadsIccProfile()
    {
        var png = PngFixtures.Encode(8, 8);
        var profile = new byte[] { 0x00, 0x00, 0x02, 0x0C, (byte)'A', (byte)'D', (byte)'B', (byte)'E' };
        var payload = new List<byte>();
        payload.AddRange("test-profile"u8.ToArray());
        payload.Add(0); // 名称终止符
        payload.Add(0); // zlib 压缩方法
        payload.AddRange(StoredZlib(profile));

        var withIcc = InsertPngChunk(png, "iCCP", payload.ToArray());
        Assert.True(ImgCs.ImageCodec.TryReadMetadata(withIcc, out var metadata, out var error), error.ToString());
        Assert.True(metadata.HasIccProfile);
        Assert.Equal(profile, metadata.IccProfile.ToArray());
    }

    [Fact]
    public void Png_ReadsXmpFromItxt()
    {
        var png = PngFixtures.Encode(8, 8);
        var xml = "<x:xmpmeta/>"u8.ToArray();
        var payload = new List<byte>();
        payload.AddRange("XML:com.adobe.xmp"u8.ToArray());
        payload.Add(0); // keyword 终止符
        payload.Add(0); // 未压缩
        payload.Add(0); // 压缩方法
        payload.Add(0); // 空语言标签
        payload.Add(0); // 空翻译关键字
        payload.AddRange(xml);

        var withXmp = InsertPngChunk(png, "iTXt", payload.ToArray());
        Assert.True(ImgCs.ImageCodec.TryReadMetadata(withXmp, out var metadata, out var error), error.ToString());
        Assert.True(metadata.HasXmp);
        Assert.Equal(xml, metadata.Xmp.ToArray());
    }

    [Fact]
    public void Png_WithoutMetadata_ReturnsEmptySnapshot()
    {
        var png = PngFixtures.Encode(8, 8);
        Assert.True(ImgCs.ImageCodec.TryReadMetadata(png, out var metadata, out var error));
        Assert.Equal(ImgCs.DecodeError.None, error);
        Assert.True(metadata.IsEmpty);
        Assert.Equal(1, metadata.Orientation);
    }

    [Fact]
    public void UnsupportedFormat_ReturnsEmptyNotFailure()
    {
        // BMP 不在元数据覆盖范围内：空快照且不是错误。
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 8, 1);
        var bmp = new byte[ImgCs.ImageCodec.GetMaxEncodedSize(8, 8, ImgCs.ImageFormat.Bmp)];
        Assert.True(ImgCs.ImageCodec.TryEncodeBmp(rgba, 8, 8, 32, ImgCs.BmpEncodeOptions.Default, bmp, out var written, out _));
        Assert.True(ImgCs.ImageCodec.TryReadMetadata(bmp.AsMemory(0, written), out var metadata, out var error));
        Assert.Equal(ImgCs.DecodeError.None, error);
        Assert.True(metadata.IsEmpty);
    }

    [Fact]
    public void Jpeg_ReadsExifOrientation()
    {
        var jpeg = BuildJpegWithExif(8, 8, 8);
        Assert.True(ImgCs.ImageCodec.TryReadMetadata(jpeg, out var metadata, out var error), error.ToString());
        Assert.Equal(8, metadata.Orientation);
        Assert.True(metadata.HasExif);
    }

    /// <summary>在 SOI 之后插入 APP1（Exif）段。</summary>
    private static byte[] BuildJpegWithExif(int width, int height, int orientation)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 7);
        var jpeg = new byte[ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Jpeg)];
        Assert.True(ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, ImgCs.JpegEncodeOptions.Default, jpeg, out var written, out _));

        var tiff = BuildExifTiff(orientation);
        var app1Payload = new byte[6 + tiff.Length];
        "Exif\0\0"u8.CopyTo(app1Payload);
        tiff.CopyTo(app1Payload.AsSpan(6));

        var segmentLength = app1Payload.Length + 2;
        var app1 = new byte[4 + app1Payload.Length];
        app1[0] = 0xFF;
        app1[1] = 0xE1;
        app1[2] = (byte)(segmentLength >> 8);
        app1[3] = (byte)segmentLength;
        app1Payload.CopyTo(app1.AsSpan(4));

        var result = new byte[written + app1.Length];
        result[0] = jpeg[0];
        result[1] = jpeg[1];
        app1.CopyTo(result.AsSpan(2));
        jpeg.AsSpan(2, written - 2).CopyTo(result.AsSpan(2 + app1.Length));
        return result;
    }

    [Fact]
    public void ApplyOrientation_RotatesClockwise90()
    {
        // 4×2 的源，Orientation=6（顺时针 90°）后应为 2×4，且像素位置按定义重排。
        var jpeg = BuildJpegWithExif(4, 2, 6);

        Assert.True(ImgCs.ImageCodec.TryDecode(jpeg, out var plain, out var plainInfo, out var e1), e1.ToString());
        Assert.Equal(4, plainInfo.Width);
        Assert.Equal(2, plainInfo.Height);

        var options = new ImgCs.DecodeOptions { ApplyOrientation = true };
        Assert.True(ImgCs.ImageCodec.TryDecode(jpeg, out var rotated, out var rotatedInfo, out var e2, options), e2.ToString());
        Assert.Equal(2, rotatedInfo.Width);
        Assert.Equal(4, rotatedInfo.Height);

        // Orientation 6 的逆映射：目标 (x,y) ← 源 (y, H-1-x)，源 H=2。
        var plainStride = plainInfo.Width * 4;
        var rotatedStride = rotatedInfo.Width * 4;
        for (var y = 0; y < rotatedInfo.Height; y++)
        {
            for (var x = 0; x < rotatedInfo.Width; x++)
            {
                var sourceX = y;
                var sourceY = plainInfo.Height - 1 - x;
                var expected = plain.AsSpan(sourceY * plainStride + sourceX * 4, 4);
                var actual = rotated.AsSpan(y * rotatedStride + x * 4, 4);
                Assert.True(expected.SequenceEqual(actual), $"像素 ({x},{y}) 不匹配");
            }
        }
    }

    [Fact]
    public void ReadInfo_ApplyOrientation_ReturnsOutputDimensions()
    {
        var jpeg = BuildJpegWithExif(4, 2, 6);
        var options = new ImgCs.DecodeOptions { ApplyOrientation = true };

        Assert.True(ImgCs.ImageCodec.TryReadInfo(jpeg, out var info, out var error, options), error.ToString());
        Assert.Equal(2, info.Width);
        Assert.Equal(4, info.Height);

        // 两段式：按头信息分配缓冲后解码不得被判 DestinationTooSmall。
        var destination = new byte[info.Width * info.Height * 4];
        Assert.True(
            ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, info.Width * 4, out var decoded, out var decodeError, options),
            decodeError.ToString());
        Assert.Equal(2, decoded.Width);
        Assert.Equal(4, decoded.Height);
    }

    [Fact]
    public void ApplyOrientation_RegionUsesOutputCoordinates()
    {
        // Orientation=6 把 4×2 转成 2×4；region 坐标按转正后的图解释。
        var jpeg = BuildJpegWithExif(4, 2, 6);
        var options = new ImgCs.DecodeOptions { ApplyOrientation = true };

        Assert.True(ImgCs.ImageCodec.TryDecode(jpeg, out var full, out var fullInfo, out var e1, options), e1.ToString());
        Assert.Equal(2, fullInfo.Width);
        Assert.Equal(4, fullInfo.Height);

        var whole = new byte[full.Length];
        Assert.True(
            ImgCs.ImageCodec.TryDecodeRegion(jpeg, new ImgCs.PixelRegion(0, 0, 2, 4), whole, 2 * 4, out var wholeInfo, out var e2, options),
            e2.ToString());
        Assert.Equal(fullInfo, wholeInfo);
        Assert.Equal(full, whole);

        var region = new ImgCs.PixelRegion(0, 1, 2, 2);
        var destination = new byte[region.Width * region.Height * 4];
        Assert.True(
            ImgCs.ImageCodec.TryDecodeRegion(jpeg, region, destination, region.Width * 4, out _, out var e3, options),
            e3.ToString());
        Assert.Equal(full.AsSpan(region.Y * fullInfo.Width * 4, destination.Length).ToArray(), destination);

        // 输出坐标系里的越界（height 5 > 4）必须失败。
        Assert.False(ImgCs.ImageCodec.TryDecodeRegion(jpeg, new ImgCs.PixelRegion(0, 0, 2, 5), new byte[2 * 5 * 4], 2 * 4, out _, out var e4, options));
        Assert.Equal(ImgCs.DecodeError.InvalidData, e4);
    }

    [Fact]
    public void ApplyOrientation_IdentityForOrientation1()
    {
        var jpeg = BuildJpegWithExif(4, 2, 1);
        Assert.True(ImgCs.ImageCodec.TryDecode(jpeg, out var plain, out var plainInfo, out _));
        var options = new ImgCs.DecodeOptions { ApplyOrientation = true };
        Assert.True(ImgCs.ImageCodec.TryDecode(jpeg, out var withOrientation, out var withInfo, out _));
        Assert.Equal(plainInfo.Width, withInfo.Width);
        Assert.Equal(plainInfo.Height, withInfo.Height);
        Assert.Equal(plain, withOrientation);
    }

    [Fact]
    public void ApplyOrientation_IgnoredForFormatWithoutCapability()
    {
        // B-3：能力位是总开关。PNG 未声明 Orientation，开关打开时输出与关闭时一致。
        const int width = 5;
        const int height = 3;
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = (byte)(i * 7);
            rgba[i + 1] = (byte)(i * 11);
            rgba[i + 2] = (byte)(i * 13);
            rgba[i + 3] = 255;
        }

        var png = new byte[ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png)];
        Assert.True(ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, png, out var written, out _));

        Assert.True(ImgCs.ImageCodec.TryDecode(png.AsSpan(0, written), out var plain, out var plainInfo, out _));
        var options = new ImgCs.DecodeOptions { ApplyOrientation = true };
        Assert.True(ImgCs.ImageCodec.TryDecode(png.AsSpan(0, written), out var withOrientation, out var withInfo, out _));
        Assert.Equal(plainInfo, withInfo);
        Assert.Equal(plain, withOrientation);

        var destination = new byte[width * height * 4];
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(png.AsSpan(0, written), destination, width * 4, out _, out _, options));
        Assert.Equal(plain, destination);
    }

    [Fact]
    public void ApplyOrientation_TryDecodeInto_IntermediateBufferIsPooled()
    {
        // O-20：Orientation 中转缓冲改为池租借（返回前归还），TryDecodeInto 不再为它分配整图 GC 缓冲。
        const int width = 320;
        const int height = 240;
        var jpeg = BuildJpegWithExif(width, height, 6);
        var options = new ImgCs.DecodeOptions { ApplyOrientation = true };
        var destination = new byte[width * height * 4];
        var destinationStride = height * 4; // 旋转 90° 后宽 = 源高

        Assert.True(ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, destinationStride, out _, out var warmError, options), warmError.ToString());

        // 共享池是全进程的：全量并行时其他测试可能恰好在测量窗口内借走池块，单次读数会假红。
        // 三轮取最小——只要有一轮命中池，就证明中转缓冲未新增整图分配。
        long allocated = long.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.True(ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, destinationStride, out var info, out var error, options), error.ToString());
            var delta = GC.GetAllocatedBytesForCurrentThread() - before;
            if (delta < allocated) allocated = delta;

            Assert.Equal(height, info.Width);
            Assert.Equal(width, info.Height);
        }

        // 池化前该路径分配「整图解码缓冲 + Orientation 中转缓冲」≈ 2×；池化后只剩前者。
        var threshold = width * height * 4 * 3 / 2;
        Assert.True(allocated < threshold,
            $"最小分配 {allocated} B，超过整图 1.5 倍（{threshold} B），Orientation 中转缓冲未池化？");
    }

    [Fact]
    public void ApplyOrientation_TryDecodeInto_MatchesTryDecode()
    {
        // O-20 产物判据：池化的 Into 路径与返回值路径逐字节一致。
        const int width = 32;
        const int height = 24;
        var jpeg = BuildJpegWithExif(width, height, 6);
        var options = new ImgCs.DecodeOptions { ApplyOrientation = true };

        Assert.True(ImgCs.ImageCodec.TryDecode(jpeg, out var expected, out var expectedInfo, out var e1, options), e1.ToString());

        var destination = new byte[width * height * 4];
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, height * 4, out var info, out var e2, options), e2.ToString());

        Assert.Equal(expectedInfo, info);
        Assert.Equal(expected, destination);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    public void OrientationTransform_IsSelfInverse(int orientation)
    {
        // 对合变换（apply∘apply = identity）：2 水平镜像、3 旋转 180°、4 垂直镜像、
        // 5 转置、7 反转置。6 与 8 是 90° 旋转，两次复合为 180°，不在本用例内。
        var width = 5;
        var height = 3;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 11);
        var swaps = orientation is 5 or 6 or 7 or 8;
        var midWidth = swaps ? height : width;
        var midHeight = swaps ? width : height;

        var once = new byte[midWidth * midHeight * 4];
        ImgCs.Primitives.Pixels.OrientationTransform.Apply(source, width * 4, once, midWidth * 4, width, height, 4, orientation);

        var twice = new byte[width * height * 4];
        ImgCs.Primitives.Pixels.OrientationTransform.Apply(once, midWidth * 4, twice, width * 4, midWidth, midHeight, 4, orientation);

        Assert.Equal(source, twice);
    }

    [Theory]
    [InlineData(6)] // 顺时针 90°，两次为 180°
    [InlineData(8)] // 逆时针 90°，两次为 180°
    public void OrientationTransform_Rotate90TwiceEqualsRotate180(int orientation)
    {
        var width = 5;
        var height = 3;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 13);

        var rotate90 = new byte[height * width * 4];
        ImgCs.Primitives.Pixels.OrientationTransform.Apply(source, width * 4, rotate90, height * 4, width, height, 4, orientation);

        var rotate180 = new byte[width * height * 4];
        ImgCs.Primitives.Pixels.OrientationTransform.Apply(rotate90, height * 4, rotate180, width * 4, height, width, 4, orientation);

        var direct180 = new byte[width * height * 4];
        ImgCs.Primitives.Pixels.OrientationTransform.Apply(source, width * 4, direct180, width * 4, width, height, 4, 3);

        Assert.Equal(direct180, rotate180);
    }

    [Fact]
    public void CorruptExif_DoesNotFailDecode()
    {
        var png = PngFixtures.Encode(8, 8);
        var withBadExif = InsertPngChunk(png, "eXIf", [0x01, 0x02, 0x03]);

        Assert.True(ImgCs.ImageCodec.TryReadMetadata(withBadExif, out var metadata, out var error), error.ToString());
        Assert.Equal(1, metadata.Orientation); // 损坏时退回正常方向

        // 解码本身不受影响。
        Assert.True(ImgCs.ImageCodec.TryDecode(withBadExif, out _, out var info, out _));
        Assert.Equal(8, info.Width);
    }

    [Fact]
    public void ImageInfo_ContractUnchanged()
    {
        // ADR-018 固定 6 字段；ADR-035 决策 1 扩 5 个只读字段（方向、ICC 存在性、灰度、无损、帧数）。
        // 元数据原始块仍然只走 TryReadMetadata，不进入 ImageInfo。
        var properties = typeof(ImgCs.ImageInfo).GetProperties();
        var names = properties.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(
            new[]
            {
                "BitsPerChannel", "Format", "FrameCount", "HasAlpha", "HasIccProfile", "Height",
                "IsGrayscale", "IsInterlaced", "IsLossless", "Orientation", "Rgba8ByteCount", "Width",
            },
            names);
    }

    [Fact]
    public void JpegIccPayloadOfThirteenBytes_IsIgnoredWithoutException()
    {
        // P0-A15：APP2 载荷恰 13 字节时，原条件 payload.Length > 12 通过，
        // 随后的 payload[14..] 切片越界，TryReadMetadata 抛异常。
        var payload = "ICC_PROFILE\0"u8.ToArray().Concat(new byte[] { 1 }).ToArray();
        Assert.Equal(13, payload.Length);
        var jpeg = new List<byte> { 0xFF, 0xD8 };
        jpeg.AddRange([0xFF, 0xE2, 0x00, (byte)(payload.Length + 2)]);
        jpeg.AddRange(payload);
        jpeg.AddRange([0xFF, 0xD9]);

        Assert.True(ImgCs.ImageCodec.TryReadMetadata(jpeg.ToArray(), out var metadata, out var error), error.ToString());
        Assert.Equal(0, metadata.IccProfile.Length);
    }

    [Fact]
    public void ExifIfdOffsetNearIntMax_ReturnsDefaultOrientation()
    {
        // P0-A14：ifd + 2 的 int 加法在 ifd 接近 int.MaxValue 时回绕为负，绕过守卫。
        var tiff = new byte[] { 0x49, 0x49, 0x2A, 0x00, 0xFF, 0xFF, 0xFF, 0x7F };
        Assert.Equal(1, ImgCs.Primitives.Metadata.ExifReader.ReadOrientation(tiff));
    }
}
