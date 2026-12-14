// 目标框模式的两条私有路径（file-size 门禁拆分）：Fit 居中留边、Fill 居中裁剪。
using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

public static partial class ImageOps
{
    private static bool FitIntoBox(
        in ImageView image,
        Span<byte> destination,
        int targetWidth,
        int targetHeight,
        int destinationStride,
        in ResizeOptions options,
        out ProcessingError error)
    {
        // 目标容量先校验：后面的清零与中央区域写入都直接 Slice，容量不足会抛。
        // TP09/P0-G11：清零宽度与中央偏移必须按目标布局 bpp（布局与源相同），
        // 旧代码固定 *4 使 Rgb24/Gray8 目标被误拒或内容错位。
        var bpp = PixelFormatInfo.Describe(image.Format).BytesPerPixel;
        if (!EnsureDestination(destination, targetWidth, targetHeight, destinationStride, bpp, out error)) return false;

        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var scale = Math.Min((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);
        var fitWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        var fitHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        if (fitWidth == targetWidth && fitHeight == targetHeight)
        {
            return Resize(image, destination, targetWidth, targetHeight, destinationStride, options, out error);
        }

        // T-O08：先按 Pad 背景（Default 全 0）填满目标，再把缩放直接写入中央区域，
        // 省 fitWidth×fitHeight 整幅临时缓冲。居中偏移与 Pad 一致：(target - fit) / 2。
        for (var row = 0; row < targetHeight; row++)
        {
            destination.Slice(row * destinationStride, targetWidth * bpp).Clear();
        }

        var offsetX = (targetWidth - fitWidth) / 2;
        var offsetY = (targetHeight - fitHeight) / 2;
        var slice = destination.Slice(offsetY * destinationStride + offsetX * bpp);
        return Resize(image, slice, fitWidth, fitHeight, destinationStride, options, out error);
    }

    private static bool FillBox(
        in ImageView image,
        Span<byte> destination,
        int targetWidth,
        int targetHeight,
        int destinationStride,
        in ResizeOptions options,
        out ProcessingError error)
    {
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        // TP14：中间缓冲按源布局 bpp 分配，不能再固定按 RGBA 四字节解释。
        var fillBpp = PixelFormatInfo.Describe(image.Format).BytesPerPixel;
        var scale = Math.Max((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);
        var fillWidth = Math.Max(targetWidth, (int)Math.Round(sourceWidth * scale));
        var fillHeight = Math.Max(targetHeight, (int)Math.Round(sourceHeight * scale));
        // 审计修复（2026-12-14）：中间缓冲曾只查 int.MaxValue，极端长宽比可租近 2GB。
        // 与全库尺寸上限同口径，先于分配拒绝。
        if (!ImageSizeLimits.IsValid(fillWidth, fillHeight))
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        var length = (long)fillWidth * fillHeight * fillBpp;
        if (length > int.MaxValue)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        using var scratch = new PooledBuffer((int)length);
        var temporary = scratch.View;
        if (!Resize(image, temporary, fillWidth, fillHeight, fillWidth * fillBpp, options, out error))
        {
            return false;
        }

        var x = (fillWidth - targetWidth) / 2;
        var y = (fillHeight - targetHeight) / 2;
        return Crop(new ImageView(temporary, fillWidth, fillHeight, fillWidth * fillBpp, image.Format), x, y, targetWidth, targetHeight, destination, destinationStride, out error);
    }
}
