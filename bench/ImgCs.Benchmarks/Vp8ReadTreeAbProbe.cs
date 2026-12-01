// VP8 布尔解码「整树寄存器驻留」A/B（2026-11-30 /goal 第二轮）。
//
// 背景（JitDisasm DecodeBlock Tier1 实证）：ReadBit 被 JIT 内联进 DecodeBlock 后，
// 每 bit 在 IG18 开头 reload `_range/_value/_bitCount`（3 次 L1 堆读），
// IG23 末尾再写回（3 次堆写）——每 bit 6 次内存往返。
//
// A：生产 Vp8BoolDecoder.ReadTree（每 bit 回写字段）。
// B：探针自带的纯函数解码器：range/value/bitCount 以 ref 跨整棵树（RFC 6386 第 7 章）。
// 同进程交替 24 轮取末 6 轮中位；两侧 token 序列逐个一致是前置条件。
// 结论（2026-11-30）：B/A = 1.0475 证伪，OoO 已隐藏字段往返；探针保留供复核。
//
// 用法：--kernel vp8-readtree-ab <WebP-lossy 流路径>
using System;
using System.Diagnostics;
using System.Numerics;
using ImgCs.Codecs.Webp.Vp8;

namespace ImgCs.Benchmarks;

internal static class Vp8ReadTreeAbProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel vp8-readtree-ab <WebP-lossy 流路径>");
            return 2;
        }

        var fileBytes = File.ReadAllBytes(streamPath);
        Vp8Decoder.PhaseTrace = true;
        Vp8Decoder.ProbeCapturePartitions = true;
        {
            var buf = new byte[1920 * 1080 * 4];
            if (!ImgCs.ImageCodec.TryDecodeInto(fileBytes, buf, 1920 * 4, out _, out var err, DecodeOptions.Default))
            {
                Console.WriteLine($"全帧解码失败：{err}");
                return 1;
            }
        }

        Vp8Decoder.PhaseTrace = false;
        Vp8Decoder.ProbeCapturePartitions = false;
        if (Vp8Decoder.ProbePartitions.Length == 0)
        {
            Console.WriteLine("未捕获到 token 分区");
            return 1;
        }

        var data = Vp8Decoder.ProbePartitions[0];
        var tree = Vp8Tables.CoeffTree;
        var probs = Vp8Tables.DefaultCoeffProbs;

        var decoderA = new Vp8BoolDecoder(data, 0, data.Length);
        var tokensA = new List<int>(1 << 16);
        for (var i = 0; i < 200_000 && !decoderA.Failed; i++)
        {
            tokensA.Add(decoderA.ReadTree(tree, ProbsFor(probs, i)));
        }

        var tokensB = new List<int>(1 << 16);
        {
            var state = new ResidentState(data, 0, data.Length);
            for (var i = 0; i < 200_000 && !state.Failed; i++)
            {
                tokensB.Add(state.ReadTree(tree, ProbsFor(probs, i)));
            }
        }

        var mismatch = 0;
        var n = Math.Min(tokensA.Count, tokensB.Count);
        for (var i = 0; i < n; i++)
        {
            if (tokensA[i] != tokensB[i]) mismatch++;
        }

        Console.WriteLine($"产物对拍：{mismatch} / {n} token 不一致（须为 0）；A 消费 {tokensA.Count}，B 消费 {tokensB.Count}");
        if (mismatch != 0 || tokensA.Count != tokensB.Count) return 1;

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                aTimes[r] = Time(() => LoopA(data, tree, probs));
                bTimes[r] = Time(() => LoopB(data, tree, probs));
            }
            else
            {
                bTimes[r] = Time(() => LoopB(data, tree, probs));
                aTimes[r] = Time(() => LoopA(data, tree, probs));
            }
        }

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（生产 ReadTree，每 bit 回写字段）：{aMed:F3} ms");
        Console.WriteLine($"B（整树寄存器驻留）：{bMed:F3} ms");
        Console.WriteLine($"B/A = {bMed / aMed:F4}");
        return 0;
    }

    private static ReadOnlySpan<byte> ProbsFor(byte[] probs, int i)
    {
        var ctx = i % 3;
        var band = (i / 3) % 8;
        return probs.AsSpan((band * 3 + ctx) * 11, 11);
    }

    private static long LoopA(byte[] data, sbyte[] tree, byte[] probs)
    {
        var dec = new Vp8BoolDecoder(data, 0, data.Length);
        long sum = 0;
        for (var i = 0; i < 200_000 && !dec.Failed; i++)
        {
            sum += dec.ReadTree(tree, ProbsFor(probs, i));
        }

        return sum;
    }

    private static long LoopB(byte[] data, sbyte[] tree, byte[] probs)
    {
        var state = new ResidentState(data, 0, data.Length);
        long sum = 0;
        for (var i = 0; i < 200_000 && !state.Failed; i++)
        {
            sum += state.ReadTree(tree, ProbsFor(probs, i));
        }

        return sum;
    }

    /// <summary>B 版：range/value/bitCount 在整棵树内只以局部变量流转，ReadTree 出口一次写回。</summary>
    private sealed class ResidentState
    {
        private readonly byte[] _data;
        private readonly int _end;
        private readonly int _start;
        private int _position;
        private uint _range;
        private uint _value;
        private int _bitCount;

        public ResidentState(byte[] data, int offset, int length)
        {
            _data = data;
            _end = Math.Min(data.Length, offset + Math.Max(0, length));
            _start = offset;
            _position = offset;
            _range = 255;
            _value = (uint)(ReadByte() << 8);
            _value |= ReadByte();
        }

        public bool Failed { get; private set; }

        public int ReadTree(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities)
        {
            var index = 0;
            var range = _range;
            var value = _value;
            var bitCount = _bitCount;
            while (true)
            {
                var probability = probabilities[index >> 1];
                var split = 1 + (((range - 1) * (uint)probability) >> 8);
                var bigSplit = split << 8;
                var take = value >= bigSplit ? 1u : 0u;
                var mask = 0u - take;
                range = ((range - split) & mask) | (split & ~mask);
                value -= bigSplit & mask;
                var shift = BitOperations.LeadingZeroCount(range) - 24;
                range <<= shift;
                var total = bitCount + shift;
                if (total < 8)
                {
                    value <<= shift;
                    bitCount = total;
                }
                else
                {
                    var before = 8 - bitCount;
                    value = (value << before) | ReadByte();
                    value <<= total - 8;
                    bitCount = total - 8;
                }

                index = tree[index + (int)take];
                if (index <= 0)
                {
                    _range = range;
                    _value = value;
                    _bitCount = bitCount;
                    return -index;
                }
            }
        }

        private uint ReadByte()
        {
            if (_position >= _end)
            {
                Failed = true;
                return 0;
            }

            return _data[_position++];
        }
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double[] Tail(double[] all)
    {
        var sorted = new double[6];
        Array.Copy(all, all.Length - 6, sorted, 0, 6);
        Array.Sort(sorted);
        return sorted;
    }

    private static double Median(double[] sorted) => (sorted[2] + sorted[3]) / 2;
}
