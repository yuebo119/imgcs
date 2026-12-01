using ImgCs.Imaging;

namespace ImgCs.Benchmarks;

/// <summary>图像处理层缩放探针：1920×1080 → 960×540，观察用，不进判定。</summary>
internal sealed class ImagingResizeKernel : IKernelCase
{
    private readonly byte[] _source;
    private readonly byte[] _destination;
    private readonly int _sourceWidth;
    private readonly int _sourceHeight;
    private readonly int _destinationWidth;
    private readonly int _destinationHeight;
    private readonly ResamplerKind _kind;

    public ImagingResizeKernel(int sourceWidth, int sourceHeight, int destinationWidth, int destinationHeight, ResamplerKind kind)
    {
        _sourceWidth = sourceWidth;
        _sourceHeight = sourceHeight;
        _destinationWidth = destinationWidth;
        _destinationHeight = destinationHeight;
        _kind = kind;
        _source = new byte[sourceWidth * sourceHeight * 4];
        for (var y = 0; y < sourceHeight; y++)
        {
            for (var x = 0; x < sourceWidth; x++)
            {
                var offset = (y * sourceWidth + x) * 4;
                _source[offset] = (byte)x;
                _source[offset + 1] = (byte)y;
                _source[offset + 2] = (byte)((x + y) >> 1);
                _source[offset + 3] = 255;
            }
        }

        _destination = new byte[destinationWidth * destinationHeight * 4];
    }

    public string KernelName => "imaging.resize";

    public void Run()
    {
        ImageOps.Resize(
            _source, _sourceWidth, _sourceHeight, _sourceWidth * 4,
            _destination, _destinationWidth, _destinationHeight, _destinationWidth * 4,
            new ResizeOptions { Resampler = _kind },
            out _);
    }
}
