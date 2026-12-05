using ImgCs.Imaging;

namespace ImgCs.Benchmarks;

/// <summary>
/// 图像处理层滤镜探针（ADR-017）：17 项滤镜在 1920×1080 上的单次耗时，观察用，不进判定。
/// 卷积两项（GaussianBlur/UnsharpMask）的开销远高于逐像素滤镜，单独成键便于区分。
/// </summary>
internal sealed class ImagingFilterKernel : IKernelCase
{
    private readonly byte[] _source;
    private readonly byte[] _destination;
    private readonly byte[] _overlay;
    private readonly int _width;
    private readonly int _height;
    private readonly FilterKind _kind;

    public enum FilterKind
    {
        Grayscale,
        Invert,
        Sepia,
        Brightness,
        Contrast,
        Saturation,
        Gamma,
        Hue,
        ColorBalance,
        Colorize,
        Opacity,
        Sigmoid,
        GaussianBlur,
        UnsharpMask,
        Pixelate,
        Overlay,
        Mask,
    }

    public ImagingFilterKernel(int width, int height, FilterKind kind)
    {
        _width = width;
        _height = height;
        _kind = kind;
        _source = new byte[width * height * 4];
        _overlay = new byte[width * height * 4];

        // 确定式内容：源用渐变，叠加层用反相渐变，避免常量图让卷积走空转。
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                _source[offset] = (byte)x;
                _source[offset + 1] = (byte)y;
                _source[offset + 2] = (byte)((x + y) >> 1);
                _source[offset + 3] = 255;
                _overlay[offset] = (byte)(255 - x);
                _overlay[offset + 1] = (byte)(255 - y);
                _overlay[offset + 2] = (byte)((x ^ y) & 0xFF);
                _overlay[offset + 3] = 128;
            }
        }

        _destination = new byte[width * height * 4];
    }

    public string KernelName => $"imaging.filter.{_kind.ToString().ToLowerInvariant()}";

    public void Run()
    {
        var w = _width;
        var h = _height;
        var stride = w * 4;
        switch (_kind)
        {
            case FilterKind.Grayscale:
                ImageOps.Grayscale(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, out _);
                break;
            case FilterKind.Invert:
                ImageOps.Invert(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, out _);
                break;
            case FilterKind.Sepia:
                ImageOps.Sepia(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, out _);
                break;
            case FilterKind.Brightness:
                ImageOps.Brightness(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new BrightnessOptions { Percent = 10 }, out _);
                break;
            case FilterKind.Contrast:
                ImageOps.Contrast(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new ContrastOptions { Percent = 10 }, out _);
                break;
            case FilterKind.Saturation:
                ImageOps.Saturation(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new SaturationOptions { Percent = 10 }, out _);
                break;
            case FilterKind.Gamma:
                ImageOps.Gamma(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new GammaOptions { Gamma = 1.8 }, out _);
                break;
            case FilterKind.Hue:
                ImageOps.Hue(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new HueOptions { Degrees = 45 }, out _);
                break;
            case FilterKind.ColorBalance:
                ImageOps.ColorBalance(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new ColorBalanceOptions { Red = 10, Green = -5 }, out _);
                break;
            case FilterKind.Colorize:
                ImageOps.Colorize(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new ColorizeOptions { Hue = 200, Saturation = 0.6 }, out _);
                break;
            case FilterKind.Opacity:
                ImageOps.Opacity(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new OpacityOptions { Percent = 60 }, out _);
                break;
            case FilterKind.Sigmoid:
                ImageOps.Sigmoid(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new SigmoidOptions { Contrast = 8 }, out _);
                break;
            case FilterKind.GaussianBlur:
                ImageOps.GaussianBlur(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new GaussianBlurOptions { Sigma = 2.0 }, out _);
                break;
            case FilterKind.UnsharpMask:
                ImageOps.UnsharpMask(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new UnsharpMaskOptions { Sigma = 1.5, Amount = 100 }, out _);
                break;
            case FilterKind.Pixelate:
                ImageOps.Pixelate(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), _destination, stride, new PixelateOptions { BlockSize = 8 }, out _);
                break;
            case FilterKind.Overlay:
                ImageOps.Overlay(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), new ImageView(_overlay, w, h, stride, PixelFormat.Rgba32), _destination, stride, new OverlayOptions { Mode = BlendMode.Overlay, Opacity = 80 }, out _);
                break;
            case FilterKind.Mask:
                ImageOps.Mask(new ImageView(_source, w, h, stride, PixelFormat.Rgba32), new ImageView(_overlay, w, h, stride, PixelFormat.Rgba32), _destination, stride, new MaskOptions { Source = MaskSource.Luminance, Opacity = 80 }, out _);
                break;
        }
    }
}
