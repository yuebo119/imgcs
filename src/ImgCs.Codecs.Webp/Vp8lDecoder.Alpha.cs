// VP8L 的 ALPH 块解码：隐式宽高、无签名与头部，输出绿色通道作为 alpha。
using System.Runtime.InteropServices;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lDecoder
{
    /// <summary>
    /// 解码 ALPH 块里的无损图像流：隐式宽高，无签名与头部（容器规范 Alpha 节）。
    /// 输出取每个像素的绿色通道作为 alpha 值，写进调用方提供的缓冲（长度须不小于 width × height）：
    /// 原形态每次 new 一整帧字节数组返回，带 alpha 的 1080p 图就是 2 MB 的大对象堆分配。
    /// </summary>
    public static bool TryDecodeAlpha(ReadOnlySpan<byte> data, int width, int height, Span<byte> alpha)
    {
        Error = Vp8lDecodeError.None;
        if (alpha.Length < (long)width * height) return false;
        if (!ImageSizeLimits.IsValidAboveDefault(width, height)) return false;

        var reader = new Vp8lBitReader(data);
        var state = new DecodeState(width, height);
        if (!ReadTransforms(ref reader, state)) return false;

        var workWidth = state.CurrentWidth;
        var workHeight = state.CurrentHeight;
        if (workWidth <= 0 || workHeight <= 0) return false;

        var workLength = checked(workWidth * workHeight);
        using var workOwner = new PooledBuffer(workLength * 4);
        var work = workOwner.View;
        // 只有颜色索引变换才需要整帧展开缓冲；未出现该变换时保持 default（Dispose 空操作）。
        PooledBuffer expansionOwner = default;
        try
        {
            var current = MemoryMarshal.Cast<byte, uint>(work);
            if (!DecodeImage(ref reader, workWidth, workHeight, allowMeta: true, current)) return false;

            var currentWidth = workWidth;
            for (var i = state.Transforms.Count - 1; i >= 0; i--)
            {
                var transform = state.Transforms[i];
                switch (transform.Kind)
                {
                    case TransformKind.ColorIndexing:
                    {
                        if (currentWidth != transform.PackedWidth) return false;
                        var outputWidth = transform.WidthAtRead;
                        var outputLength = checked(outputWidth * workHeight);
                        if (outputLength != width * height) return false;
                        expansionOwner = new PooledBuffer(outputLength * 4);
                        var expanded = MemoryMarshal.Cast<byte, uint>(expansionOwner.View);
                        // 审计修复（2026-12-14）：索引越界不再静默产 0 色。
                        if (!InverseColorIndexing(current, currentWidth, workHeight, transform, expanded, outputWidth)) return false;
                        current = expanded;
                        currentWidth = outputWidth;
                        break;
                    }

                    case TransformKind.SubtractGreen:
                        InverseSubtractGreen(current);
                        break;
                    case TransformKind.Color:
                        InverseColor(current, currentWidth, workHeight, transform);
                        break;
                    case TransformKind.Predictor:
                        // 审计修复（2026-12-14）：模式表越界不再按模式 0 静默产像素。
                        if (!InversePredictor(current, currentWidth, workHeight, transform)) return false;
                        break;
                }
            }

            if (currentWidth != width) return false;
            var pixelCount = width * height;
            for (var i = 0; i < pixelCount; i++) alpha[i] = (byte)(current[i] >> 8);
            return true;
        }
        finally
        {
            expansionOwner.Dispose();
        }
    }
}
