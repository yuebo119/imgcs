// GIF 量化的中位切分：盒子切分、最大通道选择与最近色查找。
namespace ImgCs.Codecs.Gif;

internal static partial class Quantizer
{
    private static (byte R, byte G, byte B)[] MedianCut(int[] keys, int[] counts, int[] order, int count, int maxColors)
    {
        if (count == 0) return [(0, 0, 0)];

        // 中位切分在索引序列上就地完成：keys/counts 两条池租借数组存元素（8 B/元素，替代旧的
        // 16 B/元素结构数组 + 每次分裂 Take/Skip 复制），order 是待排序的索引序列。
        // 等价性：比较结果序列与旧实现相同（同一通道值比较），Array.Sort 区间共用同一 introsort，
        // 排列与切分点随之一致（产物 sha256 已逐语料核对）。
        var boxes = new List<(int Start, int Count)>(maxColors) { (0, count) };
        while (boxes.Count < maxColors)
        {
            var target = -1;
            var bestRange = 0;
            var bestChannel = 0;
            for (var i = 0; i < boxes.Count; i++)
            {
                var (range, channel) = LargestRange(keys, order, boxes[i].Start, boxes[i].Count);
                if (range > bestRange && boxes[i].Count > 1)
                {
                    bestRange = range;
                    bestChannel = channel;
                    target = i;
                }
            }

            if (target < 0) break;

            var (start, length) = boxes[target];
            Array.Sort(order, start, length, Comparer<int>.Create(
                (a, b) => ChannelOf(keys[a], bestChannel).CompareTo(ChannelOf(keys[b], bestChannel))));
            var mid = length / 2;
            if (mid == 0 || mid == length) break;
            boxes[target] = (start, mid);
            boxes.Add((start + mid, length - mid));
        }

        var palette = new (byte R, byte G, byte B)[boxes.Count];
        for (var i = 0; i < boxes.Count; i++)
        {
            var (start, length) = boxes[i];
            long r = 0, g = 0, b = 0, total = 0;
            for (var j = start; j < start + length; j++)
            {
                var index = order[j];
                var key = keys[index];
                var weight = counts[index];
                r += (long)((key >> 16) & 0xFF) * weight;
                g += (long)((key >> 8) & 0xFF) * weight;
                b += (long)(key & 0xFF) * weight;
                total += weight;
            }

            palette[i] = total == 0 ? ((byte)0, (byte)0, (byte)0) : ((byte)(r / total), (byte)(g / total), (byte)(b / total));
        }

        return palette;
    }

    private static (int Range, int Channel) LargestRange(int[] keys, int[] order, int start, int count)
    {
        byte minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
        for (var j = start; j < start + count; j++)
        {
            var key = keys[order[j]];
            var r = (byte)(key >> 16);
            var g = (byte)(key >> 8);
            var b = (byte)key;
            if (r < minR) minR = r;
            if (r > maxR) maxR = r;
            if (g < minG) minG = g;
            if (g > maxG) maxG = g;
            if (b < minB) minB = b;
            if (b > maxB) maxB = b;
        }

        var rangeR = maxR - minR;
        var rangeG = maxG - minG;
        var rangeB = maxB - minB;
        var best = Math.Max(rangeR, Math.Max(rangeG, rangeB));
        return best == rangeR ? (best, 0) : best == rangeG ? (best, 1) : (best, 2);
    }

    private static int ChannelOf(int key, int channel) =>
        channel == 0 ? (key >> 16) & 0xFF : channel == 1 ? (key >> 8) & 0xFF : key & 0xFF;

    private static int Nearest((byte R, byte G, byte B)[] palette, byte r, byte g, byte b)
    {
        var best = 0;
        var bestDistance = int.MaxValue;
        for (var i = 0; i < palette.Length; i++)
        {
            var dr = palette[i].R - r;
            var dg = palette[i].G - g;
            var db = palette[i].B - b;
            var distance = dr * dr + dg * dg + db * db;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return best;
    }
}
