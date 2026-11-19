// 对照实现的 AOT 可用性探针（T-M0-16）。只调用公开 API（compliance CR-05），调用形态取自各包公开 README。
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace RefProbe;

public static class Program
{
    public static int Main()
    {
        try
        {
            var png = EncodePng();

            using var image = Image.Load<Rgba32>(png);
            Console.WriteLine($"imagesharp: {image.Width}x{image.Height}");

            using var buffer = ImageCodecs.Decode(png, PixelFormat.Rgba32);
            Console.WriteLine($"sdcb: {buffer.Width}x{buffer.Height}");

            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"refprobe 失败：{exception.GetType().Name}: {exception.Message}");
            return 1;
        }
    }

    private static byte[] EncodePng()
    {
        using var image = new Image<Rgba32>(4, 4);
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder());
        return stream.ToArray();
    }
}
