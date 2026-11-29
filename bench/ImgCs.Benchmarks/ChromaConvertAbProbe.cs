// Convert8 vs Convert4×2 逐值对拍沙盒（W-N23 定位用）。
// 用法：--kernel chroma-convert-ab
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Benchmarks;

internal static class ChromaConvertAbProbe
{
    public static int Run()
    {
        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var wr = Vector128.Create(-11056);
        var wg = Vector128.Create(-21712);
        var wb = Vector128.Create(32768);
        var round = Vector128.Create(1 << 15);
        var bias = Vector128.Create(-128);

        var rng = new Random(777);
        var row = new byte[32];
        Span<int> out4 = stackalloc int[8];
        Span<int> out8 = stackalloc int[8];
        long mismatches = 0;
        for (var trial = 0; trial < 200000; trial++)
        {
            for (var i = 0; i < 32; i++) row[i] = (byte)rng.Next(256);

            ref var rowRef = ref MemoryMarshal.GetArrayDataReference(row);

            // 旧形态：两次 Convert4（各 4 像素）
            for (var half = 0; half < 2; half++)
            {
                var v = Vector128.LoadUnsafe(ref rowRef, (nuint)(half * 16));
                var r = Sse41.ConvertToVector128Int32(Vector128.Shuffle(v, redIndex));
                var g = Sse41.ConvertToVector128Int32(Vector128.Shuffle(v, greenIndex));
                var b = Sse41.ConvertToVector128Int32(Vector128.Shuffle(v, blueIndex));
                var sum = Vector128.Add(Vector128.Add(Vector128.Multiply(r, wr), Vector128.Multiply(g, wg)), Vector128.Multiply(b, wb));
                Vector128.Add(Vector128.ShiftRightArithmetic(Vector128.Add(sum, round), 16), bias).CopyTo(out4.Slice(half * 4, 4));
            }

            // 新形态：Convert8（复制生产 Widen8）
            var redIndex256 = Vector256.Create(redIndex, redIndex);
            var greenIndex256 = Vector256.Create(greenIndex, greenIndex);
            var blueIndex256 = Vector256.Create(blueIndex, blueIndex);
            var wr256 = Vector256.Create(wr, wr);
            var wg256 = Vector256.Create(wg, wg);
            var wb256 = Vector256.Create(wb, wb);
            var round256 = Vector256.Create(round, round);
            var bias256 = Vector256.Create(bias, bias);
            var v8 = Vector256.LoadUnsafe(ref rowRef);
            Vector256<int> Widen8(Vector256<byte> vv, Vector256<byte> index)
            {
                var shuffled = Avx2.Shuffle(vv, index);
                var merged = Sse2.UnpackLow(shuffled.GetLower().AsInt32(), shuffled.GetUpper().AsInt32());
                return Avx2.ConvertToVector256Int32(merged.AsByte());
            }

            var r8 = Widen8(v8, redIndex256);
            var g8 = Widen8(v8, greenIndex256);
            var b8 = Widen8(v8, blueIndex256);
            var sum8 = Vector256.Add(Vector256.Add(Vector256.Multiply(r8, wr256), Vector256.Multiply(g8, wg256)), Vector256.Multiply(b8, wb256));
            Vector256.Add(Vector256.ShiftRightArithmetic(Vector256.Add(sum8, round256), 16), bias256).CopyTo(out8);

            for (var i = 0; i < 8; i++)
            {
                if (out4[i] != out8[i])
                {
                    mismatches++;
                    if (mismatches <= 5) Console.WriteLine($" trial {trial} lane {i}: Convert4={out4[i]} Convert8={out8[i]}（输入像素 {i}）");
                }
            }
        }

        Console.WriteLine($"对拍完成：200000 试验 × 8 lane，不匹配 {mismatches}");
        return mismatches == 0 ? 0 : 1;
    }
}
