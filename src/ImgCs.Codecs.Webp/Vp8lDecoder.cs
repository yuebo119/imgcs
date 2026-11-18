// WebP 无损解码（VP8L 规范）：LSB 位流、规范前缀码、LZ77 + 颜色缓存、四种逆变换。
using System.Buffers;

namespace ImgCs.Codecs.Webp;

internal ref struct Vp8lBitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _bytePosition;
    private ulong _buffer;
    private int _bitCount;

    public Vp8lBitReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _bytePosition = 0;
        _buffer = 0;
        _bitCount = 0;
    }

    public bool TryReadBits(int count, out int value)
    {
        value = 0;
        if (count < 0 || count > 24) return false;
        while (_bitCount < count)
        {
            if (_bytePosition >= _data.Length) return false;
            _buffer |= (ulong)_data[_bytePosition++] << _bitCount;
            _bitCount += 8;
        }

        value = (int)(_buffer & ((1UL << count) - 1));
        _buffer >>= count;
        _bitCount -= count;
        return true;
    }

    public int ReadBits(int count) => TryReadBits(count, out var value) ? value : 0;

    public bool TryReadBit(out int bit)
    {
        bit = 0;
        if (_bitCount < 1 && !Refill()) return false;
        bit = (int)(_buffer & 1);
        _buffer >>= 1;
        _bitCount--;
        return true;
    }

    private bool Refill()
    {
        if (_bytePosition >= _data.Length) return false;
        _buffer |= (ulong)_data[_bytePosition++] << _bitCount;
        _bitCount += 8;
        return true;
    }

    public int ReadBit() => TryReadBit(out var bit) ? bit : 0;

    public int BitPosition => (_bytePosition * 8) - _bitCount;
}

/// <summary>规范前缀码：按码长与符号序构造；单叶子树不消费位。</summary>
internal sealed class Vp8lHuffman
{
    private readonly int[] _counts = new int[16];
    private readonly int[] _firstCode = new int[16];
    private readonly int[] _firstSymbol = new int[16];
    private readonly int[] _symbols;
    private readonly bool _single;
    private readonly int _singleSymbol;

    private Vp8lHuffman(int[] symbols, int[] counts, int singleSymbol)
    {
        _symbols = symbols;
        Array.Copy(counts, _counts, 16);
        _single = singleSymbol >= 0;
        _singleSymbol = singleSymbol;

        var code = 0;
        var index = 0;
        for (var length = 1; length <= 15; length++)
        {
            _firstCode[length] = code;
            _firstSymbol[length] = index;
            code += counts[length];
            index += counts[length];
            code <<= 1;
        }
    }

    public static Vp8lHuffman? Build(ReadOnlySpan<byte> codeLengths)
    {
        var counts = new int[16];
        var nonzero = 0;
        var singleSymbol = -1;
        for (var i = 0; i < codeLengths.Length; i++)
        {
            var length = codeLengths[i];
            if (length == 0) continue;
            if (length > 15) return null;
            counts[length]++;
            nonzero++;
            singleSymbol = i;
        }

        if (nonzero == 0) return null;
        var symbols = new int[nonzero];
        var index = 0;
        for (var length = 1; length <= 15; length++)
        {
            for (var symbol = 0; symbol < codeLengths.Length; symbol++)
            {
                if (codeLengths[symbol] == length) symbols[index++] = symbol;
            }
        }

        return new Vp8lHuffman(symbols, counts, nonzero == 1 ? singleSymbol : -1);
    }

    internal static bool LsbFirst;
    private static int decoded;

    public int Decode(ref Vp8lBitReader bits)
    {
        if (_single) return _singleSymbol;

        var code = 0;
        for (var length = 1; length <= 15; length++)
        {
            var nextBit = bits.ReadBit();
            code = LsbFirst ? code | (nextBit << (length - 1)) : (code << 1) | nextBit;
            var limit = _firstCode[length] + _counts[length];
            if (code < limit)
            {
                var index = _firstSymbol[length] + code - _firstCode[length];
                var symbol = index < _symbols.Length ? _symbols[index] : 0;
                if (Vp8lDecoder.Trace && decoded < 20) { Vp8lDecoder.Log.Add($"    decode len={length} code={code} sym={symbol}"); decoded++; }
                return symbol;
            }
        }

        return 0;
    }
}

internal static class Vp8lDecoder
{
    internal static bool Trace;
    internal static readonly List<string> Log = [];

    public static bool TryDecode(ReadOnlySpan<byte> data, out int width, out int height, out uint[] pixels)
    {
        width = 0;
        height = 0;
        pixels = [];

        var reader = new Vp8lBitReader(data);
        if (reader.ReadBits(8) != 0x2F) return false; // VP8L 签名
        width = reader.ReadBits(14) + 1;
        height = reader.ReadBits(14) + 1;
        var alphaHint = reader.ReadBits(1);
        var version = reader.ReadBits(3);
        if (Trace) Log.Add($"header {width}x{height} alpha={alphaHint} ver={version}");
        if (version != 0) return false;
        if (!ImageLimits.IsValid(width, height)) return false;

        var state = new DecodeState(width, height);
        if (!ReadTransforms(ref reader, state)) return false;

        var main = DecodeImage(ref reader, state.CurrentWidth, state.CurrentHeight, allowMeta: true, out var ok);
        if (Trace) Log.Add($"main decoded ok={ok} w={state.CurrentWidth} h={state.CurrentHeight} transforms={state.Transforms.Count}");
        if (!ok) return false;

        if (!state.ApplyInverseTransforms(main)) return false;
        pixels = state.Pixels;
        width = state.Width;
        height = state.Height;
        return true;
    }

    /// <summary>
    /// 解码 ALPH 块里的无损图像流：隐式宽高，无签名与头部（容器规范 Alpha 节）。
    /// 输出取每个像素的绿色通道作为 alpha 值。
    /// </summary>
    public static bool TryDecodeAlpha(ReadOnlySpan<byte> data, int width, int height, out byte[] alpha)
    {
        alpha = [];
        if (!ImageLimits.IsValid(width, height)) return false;

        var reader = new Vp8lBitReader(data);
        var state = new DecodeState(width, height);
        if (!ReadTransforms(ref reader, state)) return false;

        var main = DecodeImage(ref reader, state.CurrentWidth, state.CurrentHeight, allowMeta: true, out var ok);
        if (!ok) return false;

        if (!state.ApplyInverseTransforms(main)) return false;
        alpha = new byte[width * height];
        for (var i = 0; i < alpha.Length; i++) alpha[i] = (byte)(state.Pixels[i] >> 8);
        return true;
    }

    private sealed class DecodeState
    {
        public DecodeState(int width, int height)
        {
            Width = width;
            Height = height;
            CurrentWidth = width;
            CurrentHeight = height;
            Pixels = new uint[width * height];
        }

        public int Width { get; }

        public int Height { get; }

        public int CurrentWidth { get; set; }

        public int CurrentHeight { get; set; }

        public uint[] Pixels { get; }

        public List<Transform> Transforms { get; } = [];

        public bool ApplyInverseTransforms(uint[] transformed)
        {
            // 从最后读取的变换开始逆变换；变换在读取时按当时的图像尺寸记录。
            var current = transformed;
            var currentWidth = CurrentWidth;
            var currentHeight = CurrentHeight;

            for (var i = Transforms.Count - 1; i >= 0; i--)
            {
                var transform = Transforms[i];
                if (!IsConsistent(current, transform, ref currentWidth, currentHeight)) return false;
                switch (transform.Kind)
                {
                    case TransformKind.ColorIndexing:
                        (current, currentWidth) = InverseColorIndexing(current, transform.PackedWidth, currentHeight, transform);
                        break;
                    case TransformKind.SubtractGreen:
                        InverseSubtractGreen(current);
                        break;
                    case TransformKind.Color:
                        InverseColor(current, transform.WidthAtRead, currentHeight, transform);
                        break;
                    case TransformKind.Predictor:
                        InversePredictor(current, transform.WidthAtRead, currentHeight, transform);
                        break;
                }
            }

            if (currentWidth == Width)
            {
                Array.Copy(current, Pixels, Math.Min(current.Length, Pixels.Length));
            }
            else
            {
                if (currentWidth < Width || (long)currentWidth * Height > current.Length) return false;
                for (var y = 0; y < Height; y++)
                {
                    Array.Copy(current, y * currentWidth, Pixels, y * Width, Width);
                }
            }

            return true;
        }

        /// <summary>校验变换前后的尺寸与缓冲区容量一致；畸形流在此失败而非越界。</summary>
        private static bool IsConsistent(uint[] pixels, Transform transform, ref int currentWidth, int currentHeight)
        {
            var width = transform.Kind == TransformKind.ColorIndexing ? transform.PackedWidth : transform.WidthAtRead;
            if (width <= 0 || currentHeight <= 0) return false;
            if ((long)width * currentHeight > pixels.Length) return false;
            return true;
        }

        private static void InverseSubtractGreen(uint[] pixels)
        {
            for (var i = 0; i < pixels.Length; i++)
            {
                var argb = pixels[i];
                var green = (argb >> 8) & 0xFF;
                var red = ((argb >> 16) + green) & 0xFF;
                var blue = (argb + green) & 0xFF;
                pixels[i] = (argb & 0xFF00FF00) | (uint)(red << 16) | (uint)blue;
            }
        }

        private static void InverseColor(uint[] pixels, int width, int height, Transform transform)
        {
            var sizeBits = transform.Bits;
            var blockWidth = (width + (1 << sizeBits) - 1) >> sizeBits;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var block = (y >> sizeBits) * blockWidth + (x >> sizeBits);
                    if (block >= transform.Data.Length) continue;
                    var element = transform.Data[block];
                    var greenToRed = (int)(element >> 16) & 0xFF;      // red 分量存 red_to_blue
                    var greenToBlue = (int)(element >> 8) & 0xFF;
                    var redToBlue = (int)element & 0xFF;
                    _ = greenToRed;

                    var argb = pixels[y * width + x];
                    var green = (int)((argb >> 8) & 0xFF);
                    var red = (int)((argb >> 16) & 0xFF);
                    var blue = (int)(argb & 0xFF);

                    // element: alpha=255，red=red_to_blue，green=green_to_blue，blue=green_to_red
                    var g2r = (int)(element & 0xFF);
                    var g2b = (int)((element >> 8) & 0xFF);
                    var r2b = (int)((element >> 16) & 0xFF);

                    var newRed = (red + ColorDelta(g2r, green)) & 0xFF;
                    var newBlue = (blue + ColorDelta(g2b, green) + ColorDelta(r2b, newRed)) & 0xFF;
                    pixels[y * width + x] = (argb & 0xFF00FF00) | (uint)(newRed << 16) | (uint)newBlue;
                }
            }
        }

        private static int ColorDelta(int transform, int color)
        {
            var t = (sbyte)transform;
            var c = (sbyte)color;
            return (t * c) >> 5;
        }

        private static void InversePredictor(uint[] pixels, int width, int height, Transform transform)
        {
            var sizeBits = transform.Bits;
            var blockWidth = (width + (1 << sizeBits) - 1) >> sizeBits;
            var modes = transform.Data;

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var index = y * width + x;
                    var block = (y >> sizeBits) * blockWidth + (x >> sizeBits);
                    var mode = block < modes.Length ? (int)((modes[block] >> 8) & 0xFF) : 0;

                    var left = x > 0 ? pixels[index - 1] : 0xFF000000u;
                    var top = y > 0 ? pixels[index - width] : 0xFF000000u;
                    var topLeft = y > 0 && x > 0 ? pixels[index - width - 1] : 0xFF000000u;
                    uint topRight;
                    if (y == 0) topRight = 0xFF000000u;
                    else if (x + 1 < width) topRight = pixels[index - width + 1];
                    else topRight = pixels[y * width]; // 右边界：本行最左像素

                    // 边界覆盖规则
                    if (x == 0 && y == 0) mode = 0;
                    else if (y == 0) mode = 1;      // 顶行用 L
                    else if (x == 0) mode = 2;      // 左列用 T

                    var prediction = Predict(mode, left, top, topRight, topLeft);
                    pixels[index] = AddPixels(pixels[index], prediction);
                }
            }
        }

        private static uint Predict(int mode, uint left, uint top, uint topRight, uint topLeft)
        {
            switch (mode)
            {
                case 0: return 0xFF000000u;
                case 1: return left;
                case 2: return top;
                case 3: return topRight;
                case 4: return topLeft;
                case 5: return Average2(Average2(left, topRight), top);
                case 6: return Average2(left, topLeft);
                case 7: return Average2(left, top);
                case 8: return Average2(topLeft, top);
                case 9: return Average2(top, topRight);
                case 10: return Average2(Average2(left, topLeft), Average2(top, topRight));
                case 11: return Select(left, top, topLeft);
                case 12: return ClampAddSubtractFull(left, top, topLeft);
                case 13: return ClampAddSubtractHalf(Average2(left, top), topLeft);
                default: return 0xFF000000u;
            }
        }

        private static uint Average2(uint a, uint b)
        {
            var alpha = (((a >> 24) & 0xFF) + ((b >> 24) & 0xFF)) >> 1;
            var red = (((a >> 16) & 0xFF) + ((b >> 16) & 0xFF)) >> 1;
            var green = (((a >> 8) & 0xFF) + ((b >> 8) & 0xFF)) >> 1;
            var blue = ((a & 0xFF) + (b & 0xFF)) >> 1;
            return (uint)(alpha << 24 | red << 16 | green << 8 | blue);
        }

        private static uint Select(uint left, uint top, uint topLeft)
        {
            var pAlpha = (int)(((left >> 24) & 0xFF) + ((top >> 24) & 0xFF) - ((topLeft >> 24) & 0xFF));
            var pRed = (int)(((left >> 16) & 0xFF) + ((top >> 16) & 0xFF) - ((topLeft >> 16) & 0xFF));
            var pGreen = (int)(((left >> 8) & 0xFF) + ((top >> 8) & 0xFF) - ((topLeft >> 8) & 0xFF));
            var pBlue = (int)((left & 0xFF) + (top & 0xFF) - (topLeft & 0xFF));

            var pL = Math.Abs(pAlpha - (int)((left >> 24) & 0xFF)) + Math.Abs(pRed - (int)((left >> 16) & 0xFF)) +
                     Math.Abs(pGreen - (int)((left >> 8) & 0xFF)) + Math.Abs(pBlue - (int)(left & 0xFF));
            var pT = Math.Abs(pAlpha - (int)((top >> 24) & 0xFF)) + Math.Abs(pRed - (int)((top >> 16) & 0xFF)) +
                     Math.Abs(pGreen - (int)((top >> 8) & 0xFF)) + Math.Abs(pBlue - (int)(top & 0xFF));
            return pL < pT ? left : top;
        }

        private static uint ClampAddSubtractFull(uint a, uint b, uint c) =>
            Combine(Clamp(Channel(a, 3) + Channel(b, 3) - Channel(c, 3)),
                    Clamp(Channel(a, 2) + Channel(b, 2) - Channel(c, 2)),
                    Clamp(Channel(a, 1) + Channel(b, 1) - Channel(c, 1)),
                    Clamp(Channel(a, 0) + Channel(b, 0) - Channel(c, 0)));

        private static uint ClampAddSubtractHalf(uint a, uint b) =>
            Combine(Clamp(Channel(a, 3) + (Channel(a, 3) - Channel(b, 3)) / 2),
                    Clamp(Channel(a, 2) + (Channel(a, 2) - Channel(b, 2)) / 2),
                    Clamp(Channel(a, 1) + (Channel(a, 1) - Channel(b, 1)) / 2),
                    Clamp(Channel(a, 0) + (Channel(a, 0) - Channel(b, 0)) / 2));

        private static int Channel(uint pixel, int shift) => (int)((pixel >> (shift * 8)) & 0xFF);

        private static int Clamp(int value) => value < 0 ? 0 : value > 255 ? 255 : value;

        private static uint Combine(int alpha, int red, int green, int blue) =>
            (uint)(alpha << 24 | red << 16 | green << 8 | blue);

        private static uint AddPixels(uint a, uint b) =>
            Combine((Channel(a, 3) + Channel(b, 3)) & 0xFF,
                    (Channel(a, 2) + Channel(b, 2)) & 0xFF,
                    (Channel(a, 1) + Channel(b, 1)) & 0xFF,
                    (Channel(a, 0) + Channel(b, 0)) & 0xFF);

        private static (uint[] Pixels, int Width) InverseColorIndexing(uint[] pixels, int packedWidth, int height, Transform transform)
        {
            var tableSize = transform.Data.Length;
            var widthBits = transform.Bits;
            var outputWidth = transform.WidthAtRead;

            if (packedWidth <= 0) return (pixels, outputWidth);

            var table = new uint[Math.Max(1, tableSize)];
            var last = 0u;
            for (var i = 0; i < tableSize && i < transform.Data.Length; i++)
            {
                last = AddPixels(transform.Data[i], last) & 0xFFFFFFFF;
                table[i] = last;
            }

            var output = new uint[outputWidth * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < packedWidth; x++)
                {
                    var packed = (int)((pixels[y * packedWidth + x] >> 8) & 0xFF);
                    if (widthBits == 0)
                    {
                        output[y * outputWidth + x] = Index(packed);
                        continue;
                    }

                    var bundle = 1 << widthBits;
                    var mask = (1 << (8 >> widthBits)) - 1;
                    for (var i = 0; i < bundle; i++)
                    {
                        var targetX = x * bundle + i;
                        if (targetX >= outputWidth) continue;
                        var index = (packed >> (i * (8 >> widthBits))) & mask;
                        output[y * outputWidth + targetX] = Index(index);
                    }
                }
            }

            return (output, outputWidth);

            uint Index(int index) => index < table.Length ? table[index] : 0u;
        }
    }

    private enum TransformKind
    {
        Predictor,
        Color,
        SubtractGreen,
        ColorIndexing,
    }

    private sealed class Transform
    {
        public TransformKind Kind;
        public int Bits;
        public uint[] Data = [];

        public int WidthAtRead;

        public int PackedWidth;
    }

    private static bool ReadTransforms(ref Vp8lBitReader reader, DecodeState state)
    {
        var seen = new bool[4];
        while (reader.ReadBit() != 0)
        {
            var type = reader.ReadBits(2);
            if (Trace) Log.Add($"transform type={type}");
            if (type is < 0 or > 3 || seen[type]) return false;
            seen[type] = true;

            switch (type)
            {
                case 0:
                {
                    var bits = reader.ReadBits(3) + 2;
                    var widthAtRead = state.CurrentWidth;
                    var subWidth = DivRoundUp(state.CurrentWidth, 1 << bits);
                    var subHeight = DivRoundUp(state.CurrentHeight, 1 << bits);
                    var data = DecodeImage(ref reader, subWidth, subHeight, allowMeta: false, out var ok);
                    if (!ok) return false;
                    state.Transforms.Add(new Transform { Kind = TransformKind.Predictor, Bits = bits, Data = data, WidthAtRead = widthAtRead });
                    break;
                }

                case 1:
                {
                    var bits = reader.ReadBits(3) + 2;
                    var widthAtRead = state.CurrentWidth;
                    var subWidth = DivRoundUp(state.CurrentWidth, 1 << bits);
                    var subHeight = DivRoundUp(state.CurrentHeight, 1 << bits);
                    var data = DecodeImage(ref reader, subWidth, subHeight, allowMeta: false, out var ok);
                    if (!ok) return false;
                    state.Transforms.Add(new Transform { Kind = TransformKind.Color, Bits = bits, Data = data, WidthAtRead = widthAtRead });
                    break;
                }

                case 2:
                    state.Transforms.Add(new Transform { Kind = TransformKind.SubtractGreen, WidthAtRead = state.CurrentWidth });
                    break;

                case 3:
                {
                    var tableSize = reader.ReadBits(8) + 1;
                    var data = DecodeImage(ref reader, tableSize, 1, allowMeta: false, out var ok);
                    if (!ok) return false;
                    var widthBits = tableSize <= 2 ? 3 : tableSize <= 4 ? 2 : tableSize <= 16 ? 1 : 0;
                    var widthAtRead = state.CurrentWidth;
                    state.CurrentWidth = DivRoundUp(state.CurrentWidth, 1 << widthBits);
                    state.Transforms.Add(new Transform
                    {
                        Kind = TransformKind.ColorIndexing,
                        Bits = widthBits,
                        Data = data,
                        WidthAtRead = widthAtRead,
                        PackedWidth = state.CurrentWidth,
                    });
                    break;
                }
            }
        }

        return true;
    }

    private static int DivRoundUp(int value, int divisor) => (value + divisor - 1) / divisor;

    private static uint[] DecodeImage(ref Vp8lBitReader reader, int width, int height, bool allowMeta, out bool ok)
    {
        ok = false;
        if (Trace) Log.Add($"enter {width}x{height} meta={allowMeta}");
        if (width <= 0 || height <= 0) return [];

        // 颜色缓存
        var cacheEnabled = reader.ReadBit() != 0;
        var cacheBits = 0;
        var cache = Array.Empty<uint>();
        if (cacheEnabled)
        {
            cacheBits = reader.ReadBits(4);
            if (Trace) Log.Add($"cache bits={cacheBits}");
            if (cacheBits is < 1 or > 11) return [];
            cache = new uint[1 << cacheBits];
        }

        Vp8lHuffman?[] singleGroup = [];
        Vp8lHuffman?[][]? groups = null;
        var prefixBits = 0;
        uint[]? entropyImage = null;
        var entropyWidth = 0;

        if (allowMeta)
        {
            if (reader.ReadBit() != 0)
            {
                prefixBits = reader.ReadBits(3) + 2;
                if (Trace) Log.Add($"meta prefixBits={prefixBits}");
                entropyWidth = DivRoundUp(width, 1 << prefixBits);
                var entropyHeight = DivRoundUp(height, 1 << prefixBits);
                entropyImage = DecodeImage(ref reader, entropyWidth, entropyHeight, allowMeta: false, out ok);
                if (!ok) return [];

                var maxCode = 0;
                for (var i = 0; i < entropyImage.Length; i++)
                {
                    var code = (int)((entropyImage[i] >> 8) & 0xFFFF);
                    if (code > maxCode) maxCode = code;
                }

                groups = new Vp8lHuffman?[maxCode + 1][];
                for (var i = 0; i < groups.Length; i++)
                {
                    groups[i] = ReadGroup(ref reader, cache.Length);
                    if (groups[i][0] is null) return [];
                }
            }
            else
            {
                singleGroup = ReadGroup(ref reader, cache.Length);
                if (singleGroup[0] is null) return [];
            }
        }
        else
        {
            singleGroup = ReadGroup(ref reader, cache.Length);
            if (singleGroup[0] is null) return [];
        }

        var pixels = new uint[width * height];
        var position = 0;
        var total = pixels.Length;

        while (position < total)
        {
            var group = singleGroup;
            if (groups is not null)
            {
                var x = position % width;
                var y = position / width;
                var entropyIndex = (y >> prefixBits) * entropyWidth + (x >> prefixBits);
                var meta = entropyIndex < entropyImage!.Length ? (int)((entropyImage[entropyIndex] >> 8) & 0xFFFF) : 0;
                if (meta >= groups.Length) return [];
                group = groups[meta];
            }

            var green = group[0]?.Decode(ref reader) ?? 0;
            if (Trace && position < 12) Log.Add($"pos={position} s={green}");

            if (green < 256)
            {
                var red = group[1]?.Decode(ref reader) ?? 0;
                var blue = group[2]?.Decode(ref reader) ?? 0;
                var alpha = group[3]?.Decode(ref reader) ?? 0;
                if (Trace && position < 6) Log.Add($"  rgba=({red},{green},{blue},{alpha})");
                var pixel = (uint)(alpha << 24 | red << 16 | green << 8 | blue);
                pixels[position++] = pixel;
                InsertCache(pixel);
                continue;
            }

            if (green < 280)
            {
                var lengthCode = green - 256;
                var length = ReadPrefixValue(ref reader, lengthCode);
                var distanceCode = group[4]?.Decode(ref reader) ?? 0;
                var distance = ReadPrefixValue(ref reader, distanceCode);
                distance = MapDistance(distance, width);

                var source = position - distance;
                if (source < 0) return [];
                for (var i = 0; i < length && position < total; i++)
                {
                    var pixel = pixels[position - distance];
                    pixels[position++] = pixel;
                    InsertCache(pixel);
                }

                continue;
            }

            var cacheIndex = green - 280;
            if (cacheIndex >= cache.Length) return [];
            var cached = cache[cacheIndex];
            pixels[position++] = cached;
            InsertCache(cached);
        }

        ok = true;
        if (Trace) Log.Add($"exit {width}x{height} pixels={pixels.Length} cache={cache.Length}");
        return pixels;

        void InsertCache(uint pixel)
        {
            if (cache.Length == 0) return;
            var index = (int)(unchecked(0x1e35a7bd * pixel) >> (32 - cacheBits));
            cache[index] = pixel;
        }
    }

    private static Vp8lHuffman?[] ReadGroup(ref Vp8lBitReader reader, int cacheSize)
    {
        var group = new Vp8lHuffman?[5];
        group[0] = ReadPrefixCode(ref reader, 256 + 24 + cacheSize);
        group[1] = ReadPrefixCode(ref reader, 256);
        group[2] = ReadPrefixCode(ref reader, 256);
        group[3] = ReadPrefixCode(ref reader, 256);
        group[4] = ReadPrefixCode(ref reader, 40);
        return group;
    }

    private static Vp8lHuffman? ReadPrefixCode(ref Vp8lBitReader reader, int alphabetSize)
    {
        if (Trace) Log.Add($"code@{reader.BitPosition} alphabet={alphabetSize}");
        var simple = reader.ReadBit() != 0;
        if (Trace) Log.Add($"code alphabet={alphabetSize} simple={simple}");
        var lengths = new byte[alphabetSize];

        if (simple)
        {
            var numSymbols = reader.ReadBits(1) + 1;
            var firstIs8Bits = reader.ReadBits(1);
            var symbol0 = reader.ReadBits(1 + 7 * firstIs8Bits);
            if (Trace) Log.Add($"  simple syms={numSymbols} s0={symbol0}");
            if (symbol0 >= alphabetSize) return null;
            lengths[symbol0] = 1;
            if (numSymbols == 2)
            {
                var symbol1 = reader.ReadBits(8);
                if (symbol1 >= alphabetSize) return null;
                lengths[symbol1] = 1;
            }

            if (Trace)
        {
            var nz = new List<string>();
            for (var i = 0; i < lengths.Length && nz.Count < 12; i++) if (lengths[i] != 0) nz.Add($"{i}:{lengths[i]}");
            Log.Add($"  lengths {string.Join(",", nz)}");
        }

        return Vp8lHuffman.Build(lengths);
        }

        var numCodeLengths = 4 + reader.ReadBits(4);
        if (Trace) Log.Add($"  after numCodeLengths@{reader.BitPosition}");
        if (Trace) Log.Add($"  normal numCodeLengths={numCodeLengths}");
        if (numCodeLengths > 19) return null;
        ReadOnlySpan<int> order = [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
        var codeLengthLengths = new byte[19];
        for (var i = 0; i < numCodeLengths; i++) codeLengthLengths[order[i]] = (byte)reader.ReadBits(3);

        if (Trace)
        {
            var clc = new List<string>();
            for (var i = 0; i < 19; i++) if (codeLengthLengths[i] != 0) clc.Add($"{i}:{codeLengthLengths[i]}");
            Log.Add($"  clc {string.Join(",", clc)}");
        }

        var codeLengthCode = Vp8lHuffman.Build(codeLengthLengths);
        if (codeLengthCode is null) return null;

        var maxSymbol = alphabetSize;
        if (reader.ReadBit() != 0)
        {
            var lengthNbits = 2 + 2 * reader.ReadBits(3);
            if (Trace) Log.Add($"  after lengthNbits@{reader.BitPosition}");
            maxSymbol = 2 + reader.ReadBits(lengthNbits);
            if (Trace) Log.Add($"  normal maxSymbol={maxSymbol}");
            if (maxSymbol > alphabetSize) return null;
        }

        // max_symbol 限制的是「还能读多少个码」：重复码只算一个码，被它展开的槽位可以越过 max_symbol
        var symbol = 0;
        var previousNonZero = 8;
        var codesLeft = maxSymbol;
        while (symbol < alphabetSize && codesLeft > 0)
        {
            codesLeft--;
            var code = codeLengthCode.Decode(ref reader);
            if (Trace && symbol < 12) Log.Add($"  len[{symbol}]={code}");
            if (code < 16)
            {
                lengths[symbol++] = (byte)code;
                if (code != 0) previousNonZero = code;
            }
            else
            {
                var repeat = code switch
                {
                    16 => 3 + reader.ReadBits(2),
                    17 => 3 + reader.ReadBits(3),
                    _ => 11 + reader.ReadBits(7),
                };
                if (symbol + repeat > alphabetSize) return null;
                var value = code == 16 ? previousNonZero : 0;
                for (var i = 0; i < repeat; i++) lengths[symbol++] = (byte)value;
            }
        }

        if (Trace)
        {
            var nz = new List<string>();
            for (var i = 0; i < lengths.Length && nz.Count < 12; i++) if (lengths[i] != 0) nz.Add($"{i}:{lengths[i]}");
            Log.Add($"  lengths {string.Join(",", nz)}");
        }

        return Vp8lHuffman.Build(lengths);
    }

    private static int ReadPrefixValue(ref Vp8lBitReader reader, int prefixCode)
    {
        if (prefixCode < 4) return prefixCode + 1;
        var extraBits = (prefixCode - 2) >> 1;
        var offset = (2 + (prefixCode & 1)) << extraBits;
        return offset + reader.ReadBits(extraBits) + 1;
    }

    private static readonly (int X, int Y)[] DistanceMap =
    [
        (0, 1), (1, 0), (1, 1), (-1, 1), (0, 2), (2, 0), (1, 2), (-1, 2), (2, 1), (-2, 1), (2, 2), (-2, 2),
        (0, 3), (3, 0), (1, 3), (-1, 3), (3, 1), (-3, 1), (2, 3), (-2, 3), (3, 2), (-3, 2), (0, 4), (4, 0),
        (1, 4), (-1, 4), (4, 1), (-4, 1), (3, 3), (-3, 3), (2, 4), (-2, 4), (4, 2), (-4, 2), (0, 5), (3, 4),
        (-3, 4), (4, 3), (-4, 3), (5, 0), (1, 5), (-1, 5), (5, 1), (-5, 1), (2, 5), (-2, 5), (5, 2), (-5, 2),
        (4, 4), (-4, 4), (3, 5), (-3, 5), (5, 3), (-5, 3), (0, 6), (6, 0), (1, 6), (-1, 6), (6, 1), (-6, 1),
        (2, 6), (-2, 6), (6, 2), (-6, 2), (4, 5), (-4, 5), (5, 4), (-5, 4), (3, 6), (-3, 6), (6, 3), (-6, 3),
        (0, 7), (7, 0), (1, 7), (-1, 7), (5, 5), (-5, 5), (7, 1), (-7, 1), (4, 6), (-4, 6), (6, 4), (-6, 4),
        (2, 7), (-2, 7), (7, 2), (-7, 2), (3, 7), (-3, 7), (7, 3), (-7, 3), (5, 6), (-5, 6), (6, 5), (-6, 5),
        (8, 0), (4, 7), (-4, 7), (7, 4), (-7, 4), (8, 1), (8, 2), (6, 6), (-6, 6), (8, 3), (5, 7), (-5, 7),
        (7, 5), (-7, 5), (8, 4), (6, 7), (-6, 7), (7, 6), (-7, 6), (8, 5), (7, 7), (-7, 7), (8, 6), (8, 7),
    ];

    private static int MapDistance(int distanceCode, int width)
    {
        int distance;
        if (distanceCode > 120)
        {
            distance = distanceCode - 120;
        }
        else
        {
            var (x, y) = DistanceMap[distanceCode - 1];
            distance = x + y * width;
        }

        return distance < 1 ? 1 : distance;
    }
}
