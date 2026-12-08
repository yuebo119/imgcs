// 能力验收语料生成（ADR-035 批次 0.3）：方向、ICC、16 位、透明调色板、动画与截断。
// 产物按需生成到指定目录（不入库）；每个文件的 SHA-256 打印到标准输出，供 corpus-registry 登记。
using System.Security.Cryptography;
using ImgCs.TestKit;

namespace ImgCs.CorpusGen;

internal static class CapabilityCorpus
{
    private const int Width = 64;
    private const int Height = 48;

    public static int Generate(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            Console.Error.WriteLine("--capability 需要输出目录");
            return 2;
        }

        Directory.CreateDirectory(directory);

        // 方向：JPEG APP1 / PNG eXIf / WebP EXIF。
        foreach (var orientation in new[] { 3, 6 })
        {
            var jpeg = EncodeJpeg();
            var tiff = MetadataSamples.BuildExifTiff(orientation);
            Write(directory, $"orient{orientation}.jpg", MetadataSamples.InsertJpegApp1(jpeg, "Exif\0\0"u8, tiff));

            var png = MetadataSamples.InsertPngChunk(EncodePng(), "eXIf", tiff);
            Write(directory, $"orient{orientation}.png", png);

            Write(directory, $"orient{orientation}.webp", MetadataSamples.InsertWebpExif(EncodeWebpLossless(), orientation));
        }

        // ICC：sRGB 小 profile 写入 PNG 与 JPEG。
        var icc = IccSample.Build("RGB ", "sRGB IEC61966-2.1");
        var metadata = new ImageMetadata(icc, default, default, 1);
        Write(directory, "icc.png", EncodePng(new PngEncodeOptions { Metadata = metadata }));
        Write(directory, "icc.jpg", EncodeJpeg(new JpegEncodeOptions { Metadata = metadata }));

        // 16 位灰度 PNG（本库 16 位编码）。
        var gray16Source = new byte[Width * Height * 2];
        for (var i = 0; i < Width * Height; i++)
        {
            var value = (ushort)(i * 997 + 31);
            gray16Source[i * 2] = (byte)value;
            gray16Source[i * 2 + 1] = (byte)(value >> 8);
        }

        Write(directory, "gray16.png", EncodePng16(gray16Source));

        // 透明调色板 PNG：带 alpha 的源走量化 + tRNS。
        var transparent = BuildTransparentSource();
        Write(directory, "palette_trns.png", EncodePng(transparent, new PngEncodeOptions { PaletteColors = 64 }));

        // 动画：3 帧 GIF、2 帧 APNG、2 帧动画 WebP（无损）。
        var frames = BuildAnimationFrames(3);
        Write(directory, "anim.gif", EncodeGifFrames(frames));
        Write(directory, "anim.png", EncodeApng(frames[..2]));
        Write(directory, "anim.webp", EncodeWebpFrames(frames[..2]));

        // 截断与空文件。
        var baseline = EncodeJpeg();
        Write(directory, "truncated.jpg", baseline.AsSpan(0, baseline.Length / 2).ToArray());
        Write(directory, "empty.png", []);

        Verify(directory);
        return 0;
    }

    // 生成即自检：方向与 ICC 读回、16 位与透明判定、动画帧数、两类负向语料必须失败。
    private static void Verify(string directory)
    {
        foreach (var orientation in new[] { 3, 6 })
        {
            foreach (var extension in new[] { "jpg", "png", "webp" })
            {
                var bytes = File.ReadAllBytes(Path.Combine(directory, $"orient{orientation}.{extension}"));
                Assert(ImageCodec.TryReadMetadata(bytes, out var metadata, out var error), error);
                if (metadata.Orientation != orientation)
                {
                    throw new InvalidOperationException($"orient{orientation}.{extension} 方向读回 {metadata.Orientation}");
                }
            }
        }

        foreach (var name in new[] { "icc.png", "icc.jpg" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory, name));
            Assert(ImageCodec.TryReadMetadata(bytes, out var metadata, out var error), error);
            if (!metadata.HasIccProfile) throw new InvalidOperationException($"{name} 读回缺少 ICC");
        }

        var gray16 = File.ReadAllBytes(Path.Combine(directory, "gray16.png"));
        if (!ImageCodec.TryReadInfo(gray16, out var grayInfo, out _) || grayInfo.BitsPerChannel != 16)
        {
            throw new InvalidOperationException("gray16.png 读回不是 16 位");
        }

        var palette = File.ReadAllBytes(Path.Combine(directory, "palette_trns.png"));
        if (!ImageCodec.TryReadInfo(palette, out var paletteInfo, out _) || !paletteInfo.HasAlpha)
        {
            throw new InvalidOperationException("palette_trns.png 读回不带 alpha");
        }

        foreach (var (name, expected) in new[] { ("anim.gif", 3), ("anim.png", 2), ("anim.webp", 2) })
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory, name));
            var frames = new List<AnimationFrame>();
            Assert(ImageCodec.TryEnumerateFrames(bytes, frames, out _, out var error), error);
            if (frames.Count != expected) throw new InvalidOperationException($"{name} 帧数 {frames.Count}，预期 {expected}");
        }

        // 负向语料：读取必须失败，否则语料没有覆盖错误路径。
        foreach (var name in new[] { "truncated.jpg", "empty.png" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory, name));
            if (ImageCodec.TryReadInfo(bytes, out _, out _))
            {
                throw new InvalidOperationException($"{name} 预期读取失败");
            }
        }
    }

    private static void Write(string directory, string name, byte[] content)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, content);
        Console.WriteLine($"{name}\t{content.Length}\t{Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant()}");
    }

    private static byte[] BuildSource(TestCorpusProfile profile = TestCorpusProfile.Gradient)
        => TestCorpus.Build(profile, Width, Height, 0xC0FFEE);

    private static byte[] BuildTransparentSource()
    {
        var rgba = BuildSource();
        for (var i = 0; i < Width * Height; i++)
        {
            rgba[i * 4 + 3] = (byte)(i % 5 == 0 ? 0 : i % 7 == 0 ? 128 : 255);
        }

        return rgba;
    }

    private static AnimationFrame[] BuildAnimationFrames(int count)
    {
        var frames = new AnimationFrame[count];
        for (var i = 0; i < count; i++)
        {
            var pixels = BuildSource();
            for (var y = 4; y < 20; y++)
            {
                for (var x = 4 + i * 8; x < 20 + i * 8 && x < Width; x++)
                {
                    var offset = (y * Width + x) * 4;
                    pixels[offset] = 230;
                    pixels[offset + 1] = 40;
                    pixels[offset + 2] = 40;
                }
            }

            frames[i] = new AnimationFrame(pixels, 100, 0, 0, Width, Height);
        }

        return frames;
    }

    private static byte[] EncodeJpeg(JpegEncodeOptions options = default)
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg)];
        Assert(ImageCodec.TryEncodeJpeg(BuildSource(), Width, Height, Width * 4, options, destination, out var written, out var error), error);
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodePng(PngEncodeOptions options = default)
        => EncodePng(BuildSource(), options);

    private static byte[] EncodePng(byte[] source, PngEncodeOptions options)
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png) * 2];
        Assert(ImageCodec.TryEncodePng(source, Width, Height, Width * 4, options, destination, out var written, out var error), error);
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodePng16(byte[] gray16Source)
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png) * 2];
        Assert(ImageCodec.TryEncodePng(gray16Source, Width, Height, Width * 2, PngEncodeOptions.Default, destination, out var written, out var error, PixelFormat.Gray16), error);
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeWebpLossless()
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp)];
        Assert(ImageCodec.TryEncodeWebp(BuildSource(), Width, Height, Width * 4, destination, out var written, out var error), error);
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeGifFrames(AnimationFrame[] frames)
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSizeGifFrames(Width, Height, frames.Length)];
        Assert(ImageCodec.TryEncodeGifFrames(frames, Width, Height, GifAnimationEncodeOptions.Default, destination, out var written, out var error), error);
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeApng(AnimationFrame[] frames)
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSizePngFrames(Width, Height, frames.Length)];
        Assert(ImageCodec.TryEncodePngFrames(frames, Width, Height, ApngEncodeOptions.Default, destination, out var written, out var error), error);
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeWebpFrames(AnimationFrame[] frames)
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSizeWebpFrames(Width, Height, frames.Length)];
        Assert(ImageCodec.TryEncodeWebpFrames(frames, Width, Height, new WebpAnimationEncodeOptions { Lossless = true }, destination, out var written, out var error), error);
        return destination.AsSpan(0, written).ToArray();
    }

    private static void Assert(bool condition, EncodeError error)
    {
        if (!condition) throw new InvalidOperationException($"编码失败：{error}");
    }

    private static void Assert(bool condition, DecodeError error)
    {
        if (!condition) throw new InvalidOperationException($"读取失败：{error}");
    }
}
