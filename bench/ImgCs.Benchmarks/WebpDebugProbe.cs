// WebP 无损往返失败的定位探针（临时）：二分最小失败高度并打印失败点上下文。
using ImgCs.Codecs.Webp;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class WebpDebugProbe
{
    public static void Run()
    {
        {
            // 颜色数统计（决定 palette 打包参数）
            var probe = TestCorpus.Build(TestCorpusProfile.TextLike, 1920, 1080, 0xBEEF);
            var colors = new HashSet<uint>();
            for (var i = 0; i < probe.Length; i += 4)
            {
                colors.Add((uint)(probe[i] << 16 | probe[i + 1] << 8 | probe[i + 2] | probe[i + 3] << 24));
            }

            Console.WriteLine($"TextLike 颜色数：{colors.Count}");
        }

        Console.WriteLine("== 指令流重放比对（TextLike 1920x64）==");

        Console.WriteLine("== TextLike 行 54-66 原始结构（列 0/3/7/8 采样，1=深色）==");
        {
            var probe = TestCorpus.Build(TestCorpusProfile.TextLike, 1920, 1080, 0xBEEF);
            for (var y = 54; y <= 66; y++)
            {
                var sb = new System.Text.StringBuilder();
                foreach (var x in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 15, 16 })
                {
                    var o = (y * 1920 + x) * 4;
                    sb.Append(probe[o] < 128 ? '1' : '0');
                }

                Console.WriteLine($"行 {y}: {sb}");
            }
        }

        Console.WriteLine("== PhotoLike 内容二分（h=512）==");
        // 自动二分：保留 [0,hi) 时失败，逐步收缩 hi 找最小失败前缀
        var lo = 0;
        var hi = 512;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (SliceFails(0, mid)) hi = mid;
            else lo = mid;
        }

        Console.WriteLine($"最小失败前缀：[0,{hi})（[0,{lo}) 一致）");
        // 再对失败前缀做「尾部保留」二分：保留 [s,hi)
        var s = 0;
        var e = hi;
        while (e - s > 1)
        {
            var mid = (s + e) / 2;
            if (SliceFails(mid, hi)) e = mid;
            else s = mid;
        }

        Console.WriteLine($"尾部二分参考：s={s} e={e} hi={hi}");
        // 固定行 192，对前部 [0,192) 二分：保留 [0,mid) ∪ {192}
        var plo = 0;
        var phi = 192;
        while (phi - plo > 1)
        {
            var mid = (plo + phi) / 2;
            if (!Slice2Ok(mid)) phi = mid;
            else plo = mid;
        }

        Console.WriteLine($"前部最小保留：[0,{phi})（配合行 192 才失败）");
        // 对前部窗口二分起点：保留 [s,phi) ∪ {192}
        var ws = 0;
        var we = phi;
        while (we - ws > 1)
        {
            var mid = (ws + we) / 2;
            if (!Slice3Ok(mid, phi)) we = mid;
            else ws = mid;
        }

        Console.WriteLine($"最小触发窗口：[{we},{phi}) ∪ {{192}}");
        Console.WriteLine("单行验证：");
        for (var row = 190; row <= 194; row++)
        {
            Console.WriteLine($"  保留单行 {row}: {(SliceOk(row, row + 1) ? "一致" : "失败")}");
        }

        Console.WriteLine("== 合成复现 ==");
        SynthRoundTrip(width: 24, height: 6, rows: [0, 0, 1, 1, 0, 0]);
        SynthRoundTrip(width: 24, height: 6, rows: [0, 1, 0, 0, 1, 0]);
        SynthRoundTrip(width: 1920, height: 4, rows: [0, 0, 0, 1]);
        SynthRoundTrip(width: 1920, height: 4, rows: [0, 1, 0, 0]);
        SynthRoundTrip(width: 1920, height: 64, rows: [0]);
        SynthRoundTrip(width: 1920, height: 1080, rows: [0]);
        RandomRoundTrip(width: 24, height: 24, seed: 1);
        RandomRoundTrip(width: 64, height: 64, seed: 2);
        RandomRoundTrip(width: 1920, height: 128, seed: 3);

        const int width = 1920;
        foreach (var height in new[] { 16, 32, 64, 128, 256, 512, 1080 })
        {
            var rgba = TestCorpus.Build(TestCorpusProfile.TextLike, width, height, 0xBEEF);
            var bound = WebpCodec.GetMaxEncodedSize(width, height);
            var destination = new byte[bound];
            if (!Vp8lEncoder.TryEncode(rgba, width, height, width * 4, destination, 1, out var written, out var error))
            {
                Console.WriteLine($"h={height}: 编码失败 {error}");
                continue;
            }

            var riff = new byte[20 + written + (written & 1)];
            riff[0] = (byte)'R'; riff[1] = (byte)'I'; riff[2] = (byte)'F'; riff[3] = (byte)'F';
            var riffSize = riff.Length - 8;
            riff[4] = (byte)riffSize; riff[5] = (byte)(riffSize >> 8); riff[6] = (byte)(riffSize >> 16); riff[7] = (byte)(riffSize >> 24);
            riff[8] = (byte)'W'; riff[9] = (byte)'E'; riff[10] = (byte)'B'; riff[11] = (byte)'P';
            riff[12] = (byte)'V'; riff[13] = (byte)'P'; riff[14] = (byte)'8'; riff[15] = (byte)'L';
            riff[16] = (byte)written; riff[17] = (byte)(written >> 8); riff[18] = (byte)(written >> 16); riff[19] = (byte)(written >> 24);
            destination.AsSpan(0, written).CopyTo(riff.AsSpan(20));
            var decoded = new byte[width * height * 4];
            if (!ImgCs.ImageCodec.TryDecodeInto(riff, decoded, width * 4, out _, out var decodeError))
            {
                Console.WriteLine($"h={height}: 解码失败 {decodeError}（{written} B）");
                continue;
            }

            var first = -1;
            for (var i = 0; i < decoded.Length; i++)
            {
                if (decoded[i] != rgba[i]) { first = i; break; }
            }

            if (first < 0)
            {
                Console.WriteLine($"h={height}: 一致（{written} B）");
                continue;
            }

            var pixel = first / 4;
            Console.WriteLine($"h={height}: 首差字节 {first}（像素 {pixel} = 行 {pixel / width} 列 {pixel % width}，字节序 {(first % 4) switch { 0 => 'R', 1 => 'G', 2 => 'B', _ => 'A' }}）");
            Console.WriteLine($"  原图 RGBA=({rgba[first]},{rgba[first + 1]},{rgba[first + 2]},{rgba[first + 3]}) 解码=({decoded[first]},{decoded[first + 1]},{decoded[first + 2]},{decoded[first + 3]})");
            for (var dy = -2; dy <= 2; dy++)
            {
                var row = pixel / width + dy;
                if (row < 0 || row >= height) continue;
                var o = row * width * 4;
                Console.WriteLine($"  行 {row}: 原[{rgba[o]:X2}{rgba[o + 1]:X2}{rgba[o + 2]:X2}] 解[{decoded[o]:X2}{decoded[o + 1]:X2}{decoded[o + 2]:X2}] … 原[{rgba[o + 12]:X2}{rgba[o + 13]:X2}{rgba[o + 14]:X2}] 解[{decoded[o + 12]:X2}{decoded[o + 13]:X2}{decoded[o + 14]:X2}]");
            }
        }
    }

    /// <summary>合成两色条纹图（行号 → 色号）做往返，打印首差。</summary>
    private static void SynthRoundTrip(int width, int height, int[] rows)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            byte r = (byte)(rows[y % rows.Length] == 0 ? 250 : 20);
            byte g = (byte)(rows[y % rows.Length] == 0 ? 250 : 20);
            byte b = (byte)(rows[y % rows.Length] == 0 ? 248 : 24);
            for (var x = 0; x < width; x++)
            {
                var o = (y * width + x) * 4;
                rgba[o] = r;
                rgba[o + 1] = g;
                rgba[o + 2] = b;
                rgba[o + 3] = 255;
            }
        }

        var bound = WebpCodec.GetMaxEncodedSize(width, height);
        var destination = new byte[bound];
        if (!Vp8lEncoder.TryEncode(rgba, width, height, width * 4, destination, 1, out var written, out var error))
        {
            Console.WriteLine($"合成 {width}x{height} 行[{string.Join(",", rows)}]: 编码失败 {error}");
            return;
        }

        var riff = new byte[20 + written + (written & 1)];
        riff[0] = (byte)'R'; riff[1] = (byte)'I'; riff[2] = (byte)'F'; riff[3] = (byte)'F';
        var riffSize = riff.Length - 8;
        riff[4] = (byte)riffSize; riff[5] = (byte)(riffSize >> 8); riff[6] = (byte)(riffSize >> 16); riff[7] = (byte)(riffSize >> 24);
        riff[8] = (byte)'W'; riff[9] = (byte)'E'; riff[10] = (byte)'B'; riff[11] = (byte)'P';
        riff[12] = (byte)'V'; riff[13] = (byte)'P'; riff[14] = (byte)'8'; riff[15] = (byte)'L';
        riff[16] = (byte)written; riff[17] = (byte)(written >> 8); riff[18] = (byte)(written >> 16); riff[19] = (byte)(written >> 24);
        destination.AsSpan(0, written).CopyTo(riff.AsSpan(20));
        var decoded = new byte[width * height * 4];
        if (!ImgCs.ImageCodec.TryDecodeInto(riff, decoded, width * 4, out _, out var decodeError))
        {
            Console.WriteLine($"合成 {width}x{height} 行[{string.Join(",", rows)}]: 解码失败 {decodeError}");
            return;
        }

        var first = -1;
        for (var i = 0; i < decoded.Length; i++)
        {
            if (decoded[i] != rgba[i]) { first = i; break; }
        }

        Console.WriteLine(first < 0
            ? $"合成 {width}x{height} 行[{string.Join(",", rows)}]: 一致（{written} B）"
            : $"合成 {width}x{height} 行[{string.Join(",", rows)}]: 首差像素 {first / 4}（行 {first / 4 / width} 列 {first / 4 % width}）");
    }

    /// <summary>两色随机位图（触发哈希链任意距离匹配）做往返。</summary>
    private static void RandomRoundTrip(int width, int height, int seed)
    {
        var rng = new Random(seed);
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var dark = rng.Next(2) == 0;
            var o = i * 4;
            rgba[o] = (byte)(dark ? 20 : 250);
            rgba[o + 1] = (byte)(dark ? 20 : 250);
            rgba[o + 2] = (byte)(dark ? 24 : 248);
            rgba[o + 3] = 255;
        }

        var bound = WebpCodec.GetMaxEncodedSize(width, height);
        var destination = new byte[bound];
        if (!Vp8lEncoder.TryEncode(rgba, width, height, width * 4, destination, 1, out var written, out var error))
        {
            Console.WriteLine($"随机 {width}x{height} seed={seed}: 编码失败 {error}");
            return;
        }

        var riff = new byte[20 + written + (written & 1)];
        riff[0] = (byte)'R'; riff[1] = (byte)'I'; riff[2] = (byte)'F'; riff[3] = (byte)'F';
        var riffSize = riff.Length - 8;
        riff[4] = (byte)riffSize; riff[5] = (byte)(riffSize >> 8); riff[6] = (byte)(riffSize >> 16); riff[7] = (byte)(riffSize >> 24);
        riff[8] = (byte)'W'; riff[9] = (byte)'E'; riff[10] = (byte)'B'; riff[11] = (byte)'P';
        riff[12] = (byte)'V'; riff[13] = (byte)'P'; riff[14] = (byte)'8'; riff[15] = (byte)'L';
        riff[16] = (byte)written; riff[17] = (byte)(written >> 8); riff[18] = (byte)(written >> 16); riff[19] = (byte)(written >> 24);
        destination.AsSpan(0, written).CopyTo(riff.AsSpan(20));
        var decoded = new byte[width * height * 4];
        if (!ImgCs.ImageCodec.TryDecodeInto(riff, decoded, width * 4, out _, out var decodeError))
        {
            Console.WriteLine($"随机 {width}x{height} seed={seed}: 解码失败 {decodeError}");
            return;
        }

        var first = -1;
        for (var i = 0; i < decoded.Length; i++)
        {
            if (decoded[i] != rgba[i]) { first = i; break; }
        }

        Console.WriteLine(first < 0
            ? $"随机 {width}x{height} seed={seed}: 一致（{written} B）"
            : $"随机 {width}x{height} seed={seed}: 首差像素 {first / 4}（行 {first / 4 / width} 列 {first / 4 % width}）");
    }


    /// <summary>指定语料与尺寸的往返扫描（首差定位用）。</summary>
    private static void ScanProfile(TestCorpusProfile profile, int width, int height)
    {
        var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
        var bound = WebpCodec.GetMaxEncodedSize(width, height);
        var destination = new byte[bound];
        if (!Vp8lEncoder.TryEncode(rgba, width, height, width * 4, destination, 1, out var written, out var error))
        {
            Console.WriteLine($"{profile} {width}x{height}: 编码失败 {error}");
            return;
        }

        var riff = new byte[20 + written + (written & 1)];
        riff[0] = (byte)'R'; riff[1] = (byte)'I'; riff[2] = (byte)'F'; riff[3] = (byte)'F';
        var riffSize = riff.Length - 8;
        riff[4] = (byte)riffSize; riff[5] = (byte)(riffSize >> 8); riff[6] = (byte)(riffSize >> 16); riff[7] = (byte)(riffSize >> 24);
        riff[8] = (byte)'W'; riff[9] = (byte)'E'; riff[10] = (byte)'B'; riff[11] = (byte)'P';
        riff[12] = (byte)'V'; riff[13] = (byte)'P'; riff[14] = (byte)'8'; riff[15] = (byte)'L';
        riff[16] = (byte)written; riff[17] = (byte)(written >> 8); riff[18] = (byte)(written >> 16); riff[19] = (byte)(written >> 24);
        destination.AsSpan(0, written).CopyTo(riff.AsSpan(20));
        var decoded = new byte[width * height * 4];
        if (!ImgCs.ImageCodec.TryDecodeInto(riff, decoded, width * 4, out _, out var decodeError))
        {
            Console.WriteLine($"{profile} {width}x{height}: 解码失败 {decodeError}");
            return;
        }

        var first = -1;
        for (var i = 0; i < decoded.Length; i++)
        {
            if (decoded[i] != rgba[i]) { first = i; break; }
        }

        Console.WriteLine(first < 0
            ? $"{profile} {width}x{height}: 一致（{written} B）"
            : $"{profile} {width}x{height}: 首差像素 {first / 4}（行 {first / 4 / width} 列 {first / 4 % width}，R 原={rgba[first]} 解={decoded[first]}）");
    }

    /// <summary>h=512 图中仅 [lo,hi) 行保留原图，其余行填常色；往返定位触发内容。</summary>
    private static void ScanSlice(int lo, int hi)
    {
        const int width = 1920;
        const int height = 512;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        for (var y = 0; y < height; y++)
        {
            if (y >= lo && y < hi) continue;
            var o = y * width * 4;
            Array.Fill(rgba, (byte)128, o, width * 4);
        }

        var bound = WebpCodec.GetMaxEncodedSize(width, height);
        var destination = new byte[bound];
        if (!Vp8lEncoder.TryEncode(rgba, width, height, width * 4, destination, 1, out var written, out var error))
        {
            Console.WriteLine($"切片 [{lo},{hi}): 编码失败 {error}");
            return;
        }

        var riff = new byte[20 + written + (written & 1)];
        riff[0] = (byte)'R'; riff[1] = (byte)'I'; riff[2] = (byte)'F'; riff[3] = (byte)'F';
        var riffSize = riff.Length - 8;
        riff[4] = (byte)riffSize; riff[5] = (byte)(riffSize >> 8); riff[6] = (byte)(riffSize >> 16); riff[7] = (byte)(riffSize >> 24);
        riff[8] = (byte)'W'; riff[9] = (byte)'E'; riff[10] = (byte)'B'; riff[11] = (byte)'P';
        riff[12] = (byte)'V'; riff[13] = (byte)'P'; riff[14] = (byte)'8'; riff[15] = (byte)'L';
        riff[16] = (byte)written; riff[17] = (byte)(written >> 8); riff[18] = (byte)(written >> 16); riff[19] = (byte)(written >> 24);
        destination.AsSpan(0, written).CopyTo(riff.AsSpan(20));
        var decoded = new byte[width * height * 4];
        if (!ImgCs.ImageCodec.TryDecodeInto(riff, decoded, width * 4, out _, out var decodeError))
        {
            Console.WriteLine($"切片 [{lo},{hi}): 解码失败 {decodeError}，内部原因：{ImgCs.Codecs.Webp.Vp8lDecoder.FailReason}");
            return;
        }

        var first = -1;
        for (var i = 0; i < decoded.Length; i++)
        {
            if (decoded[i] != rgba[i]) { first = i; break; }
        }

        Console.WriteLine(first < 0
            ? $"切片 [{lo},{hi}): 一致（{written} B）"
            : $"切片 [{lo},{hi}): 首差像素 {first / 4}（行 {first / 4 / width}）");
    }

    private static bool SliceFails(int lo, int hi) => !SliceOk(lo, hi);

    private static bool SliceOk(int lo, int hi)
    {
        const int width = 1920;
        const int height = 512;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        for (var y = 0; y < height; y++)
        {
            if (y >= lo && y < hi) continue;
            var o = y * width * 4;
            Array.Fill(rgba, (byte)128, o, width * 4);
        }

        var bound = WebpCodec.GetMaxEncodedSize(width, height);
        var destination = new byte[bound];
        if (!Vp8lEncoder.TryEncode(rgba, width, height, width * 4, destination, 1, out var written, out _)) return true;

        var riff = new byte[20 + written + (written & 1)];
        riff[0] = (byte)'R'; riff[1] = (byte)'I'; riff[2] = (byte)'F'; riff[3] = (byte)'F';
        var riffSize = riff.Length - 8;
        riff[4] = (byte)riffSize; riff[5] = (byte)(riffSize >> 8); riff[6] = (byte)(riffSize >> 16); riff[7] = (byte)(riffSize >> 24);
        riff[8] = (byte)'W'; riff[9] = (byte)'E'; riff[10] = (byte)'B'; riff[11] = (byte)'P';
        riff[12] = (byte)'V'; riff[13] = (byte)'P'; riff[14] = (byte)'8'; riff[15] = (byte)'L';
        riff[16] = (byte)written; riff[17] = (byte)(written >> 8); riff[18] = (byte)(written >> 16); riff[19] = (byte)(written >> 24);
        destination.AsSpan(0, written).CopyTo(riff.AsSpan(20));
        var decoded = new byte[width * height * 4];
        if (!ImgCs.ImageCodec.TryDecodeInto(riff, decoded, width * 4, out _, out _)) return false;
        return decoded.AsSpan().SequenceEqual(rgba);
    }

    /// <summary>保留 [0,hi) 与单行 192，其余常色。</summary>
    private static bool Slice2Ok(int hi)
    {
        const int width = 1920;
        const int height = 512;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        for (var y = 0; y < height; y++)
        {
            if (y < hi || y == 192) continue;
            var o = y * width * 4;
            Array.Fill(rgba, (byte)128, o, width * 4);
        }

        var bound = WebpCodec.GetMaxEncodedSize(width, height);
        var destination = new byte[bound];
        if (!Vp8lEncoder.TryEncode(rgba, width, height, width * 4, destination, 1, out var written, out _)) return true;

        var riff = new byte[20 + written + (written & 1)];
        riff[0] = (byte)'R'; riff[1] = (byte)'I'; riff[2] = (byte)'F'; riff[3] = (byte)'F';
        var riffSize = riff.Length - 8;
        riff[4] = (byte)riffSize; riff[5] = (byte)(riffSize >> 8); riff[6] = (byte)(riffSize >> 16); riff[7] = (byte)(riffSize >> 24);
        riff[8] = (byte)'W'; riff[9] = (byte)'E'; riff[10] = (byte)'B'; riff[11] = (byte)'P';
        riff[12] = (byte)'V'; riff[13] = (byte)'P'; riff[14] = (byte)'8'; riff[15] = (byte)'L';
        riff[16] = (byte)written; riff[17] = (byte)(written >> 8); riff[18] = (byte)(written >> 16); riff[19] = (byte)(written >> 24);
        destination.AsSpan(0, written).CopyTo(riff.AsSpan(20));
        var decoded = new byte[width * height * 4];
        var okDecode = ImgCs.ImageCodec.TryDecodeInto(riff, decoded, width * 4, out _, out _);
        if (!okDecode)
        {
            Console.WriteLine($"  失败详情：{ImgCs.Codecs.Webp.Vp8lDecoder.FailReason}");
        }

        if (!okDecode) return false;
        if (!decoded.AsSpan().SequenceEqual(rgba))
        {
            var first = -1;
            for (var i = 0; i < decoded.Length; i++)
            {
                if (decoded[i] != rgba[i]) { first = i; break; }
            }

            Console.WriteLine($"  往返首差像素 {first / 4}（行 {first / 4 / width} 列 {first / 4 % width}）");
            return false;
        }

        return true;
    }

    /// <summary>保留 [s,hi) 与单行 192，其余常色。</summary>
    private static bool Slice3Ok(int s, int hi)
    {
        const int width = 1920;
        const int height = 512;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        for (var y = 0; y < height; y++)
        {
            if (y >= s && y < hi || y == 192) continue;
            var o = y * width * 4;
            Array.Fill(rgba, (byte)128, o, width * 4);
        }

        var bound = WebpCodec.GetMaxEncodedSize(width, height);
        var destination = new byte[bound];
        if (!Vp8lEncoder.TryEncode(rgba, width, height, width * 4, destination, 1, out var written, out _)) return true;

        var riff = new byte[20 + written + (written & 1)];
        riff[0] = (byte)'R'; riff[1] = (byte)'I'; riff[2] = (byte)'F'; riff[3] = (byte)'F';
        var riffSize = riff.Length - 8;
        riff[4] = (byte)riffSize; riff[5] = (byte)(riffSize >> 8); riff[6] = (byte)(riffSize >> 16); riff[7] = (byte)(riffSize >> 24);
        riff[8] = (byte)'W'; riff[9] = (byte)'E'; riff[10] = (byte)'B'; riff[11] = (byte)'P';
        riff[12] = (byte)'V'; riff[13] = (byte)'P'; riff[14] = (byte)'8'; riff[15] = (byte)'L';
        riff[16] = (byte)written; riff[17] = (byte)(written >> 8); riff[18] = (byte)(written >> 16); riff[19] = (byte)(written >> 24);
        destination.AsSpan(0, written).CopyTo(riff.AsSpan(20));
        var decoded = new byte[width * height * 4];
        if (!ImgCs.ImageCodec.TryDecodeInto(riff, decoded, width * 4, out _, out _)) return false;
        return decoded.AsSpan().SequenceEqual(rgba);
    }
}
