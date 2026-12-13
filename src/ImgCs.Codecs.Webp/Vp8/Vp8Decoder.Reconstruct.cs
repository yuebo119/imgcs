// VP8 宏块重建：量化选择、skip 快路径、Y2/Y/色度的预测加逆变换，以及反量化融合 IDCT 的写出。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    private void ReconstructMacroblock(int mbRow, int mbColumn, int mbIndex)
    {
        // 段内归因：仅在 PhaseTrace 打开时计时（默认关闭，生产路径零开销）。
        var trace = PhaseTrace;
        long clockStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        ConfigureDequant(MacroblockQuantizer(mbIndex));
        var yMode = _mbYMode[mbIndex];
        if (mbIndex == ForcedYModeMb && yMode != BModePred) yMode = (byte)ForcedYMode;
        var uvMode = _mbUvMode[mbIndex];
        var x0 = mbColumn * 16;
        var y0 = mbRow * 16;
        // skip 宏块残差全零（2026-11-30 skip 快路径）：反量化、WHT 与全部 IDCT-Add 都是加零，
        // 直接跳过，预测缓冲直写平面。真实图形类图 skip 率可达 75.5%（graph.png），
        // 判定语料 WhiteNoise 的 skip 率为 0，此前从未暴露这条浪费。
        var skip = SkipMacroblockFastPath && _mbSkip[mbIndex];

        if (yMode != BModePred)
        {
            if (!skip)
            {
                DequantizeBlock(_blocks.AsSpan(0, 16), _dequant[0], _dequant[1], _dequantized);
                InverseWht(_dequantized, _wht);
            }

            Predict16(yMode, x0, y0);
            if (trace)
            {
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                _reconstructPredictTicks += now - clockStart;
                clockStart = now;
            }

            if (ProbeReconMbs is not null && ProbeReconMbs.Contains(mbIndex))
            {
                var above = new byte[17];
                var left = new byte[17];
                for (var i = 0; i < 17; i++)
                {
                    above[i] = _y[(y0) * _yStride + x0 + i];
                    left[i] = _y[(y0 + i) * _yStride + x0];
                }

                var plane16 = new byte[256];
                for (var r = 0; r < 16; r++)
                {
                    for (var c = 0; c < 16; c++) plane16[r * 16 + c] = _prediction16[r * 16 + c];
                }

                ProbeRecon[mbIndex] = ((byte[])_prediction16.Clone(), plane16, (int[])_wht.Clone(), above, left);
            }

            if (skip)
            {
                for (var row = 0; row < 16; row++)
                {
                    _prediction16.AsSpan(row * 16, 16).CopyTo(_y.AsSpan((y0 + row + 1) * _yStride + x0 + 1, 16));
                }
            }
            else
            {
                for (var by = 0; by < 4; by++)
                {
                    for (var bx = 0; bx < 4; bx++)
                    {
                        DequantIdctAdd(_blocks.AsSpan((1 + by * 4 + bx) * 16, 16), _dequant[2], _dequant[3], _wht[by * 4 + bx],
                            _prediction16, by * 4 * 16 + bx * 4, 16, _y, _yStride, x0 + bx * 4, y0 + by * 4);
                    }
                }
            }

            if (trace) _reconstructTransformTicks += System.Diagnostics.Stopwatch.GetTimestamp() - clockStart;
        }
        else
        {
            ComputeMacroblockTopRight(mbColumn, mbRow);
            var modes = _mbSubModes[mbIndex];
            long predictTicks = 0;
            long transformTicks = 0;
            for (var i = 0; i < 16; i++)
            {
                var bx = i & 3;
                var by = i >> 2;
                var px = x0 + bx * 4;
                var py = y0 + by * 4;
                long blockStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                Predict4(modes[i], px, py);
                if (trace)
                {
                    var afterPredict = System.Diagnostics.Stopwatch.GetTimestamp();
                    predictTicks += afterPredict - blockStart;
                    blockStart = afterPredict;
                }

                if (skip && SkipMacroblockFastPathBPred)
                {
                    for (var row = 0; row < 4; row++)
                    {
                        _prediction4.AsSpan(row * 4, 4).CopyTo(_y.AsSpan((py + row + 1) * _yStride + px + 1, 4));
                    }
                }
                else
                {
                    DequantIdctAdd(_blocks.AsSpan((1 + i) * 16, 16), _dequant[2], _dequant[3], 0,
                        _prediction4, 0, 4, _y, _yStride, px, py);
                }
                if (trace) transformTicks += System.Diagnostics.Stopwatch.GetTimestamp() - blockStart;
            }

            _reconstructPredictTicks += predictTicks;
            _reconstructTransformTicks += transformTicks;
        }

        for (var chroma = 0; chroma < 2; chroma++)
        {
            var plane = chroma == 0 ? _u : _v;
            var cx = mbColumn * 8;
            var cy = mbRow * 8;
            long predictStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            Predict8(uvMode, cx, cy, chroma);
            if (trace)
            {
                var afterPredict = System.Diagnostics.Stopwatch.GetTimestamp();
                _reconstructPredictTicks += afterPredict - predictStart;
                predictStart = afterPredict;
            }

            if (skip)
            {
                for (var row = 0; row < 8; row++)
                {
                    _prediction8.AsSpan(row * 8, 8).CopyTo(plane.AsSpan((cy + row + 1) * _uvStride + cx + 1, 8));
                }
            }
            else
            {
                for (var j = 0; j < 4; j++)
                {
                    var bx = j & 1;
                    var by = j >> 1;
                    DequantIdctAdd(_blocks.AsSpan((17 + chroma * 4 + j) * 16, 16), _dequant[4], _dequant[5], 0,
                        _prediction8, by * 4 * 8 + bx * 4, 8, plane, _uvStride, cx + bx * 4, cy + by * 4);
                }
            }

            if (trace) _reconstructTransformTicks += System.Diagnostics.Stopwatch.GetTimestamp() - predictStart;
        }
    }

    private int MacroblockQuantizer(int mbIndex)
    {
        if (!_segmentationEnabled) return _baseQuantizer;
        var delta = _segmentQuantizer[_mbSegment[mbIndex]];
        var value = _absoluteSegmentMode ? delta : Math.Clamp(_baseQuantizer + delta, 0, 127);
        return value;
    }

    private void DequantIdctAdd(
        ReadOnlySpan<int> coefficients, int dcFactor, int acFactor, int whtAdd,
        byte[] prediction, int predictionOffset, int predictionStride,
        byte[] plane, int stride, int x, int y)
    {
        // 融合路径的写出用 Vector128 饱和窄化；x64 走 SSE2，ARM64 走 AdvSimd
        // （无两类 SIMD 的平台回退标量解量化 + IdctAdd）。
        if (!Sse2.IsSupported && !AdvSimd.IsSupported)
        {
            DequantizeBlock(coefficients, dcFactor, acFactor, _dequantized);
            if (whtAdd != 0) _dequantized[0] += whtAdd;
            IdctAdd(_dequantized, prediction, predictionOffset, predictionStride, plane, stride, x, y);
            return;
        }

        // Dequant（DequantizeBlock 向量体，输出留寄存器不落内存）。
        // TP07/P1-G07：与标量路径（Predict.cs DequantizeBlock）同口径钳位到 int16。
        // 畸形/极端合法流下乘积可超 short，Loeffler 蝶形 int32 溢出环绕成垃圾像素；
        // 补 Min/Max 后融合路径与标量回退逐块一致（P0-C09 同族）。
        ref var sourceRef = ref MemoryMarshal.GetReference(coefficients);
        var ac = Vector256.Create(acFactor);
        var minVector = Vector256.Create((int)short.MinValue);
        var maxVector = Vector256.Create((int)short.MaxValue);
        var low = Vector256.Min(Vector256.Max(Vector256.Multiply(Vector256.LoadUnsafe(ref sourceRef), ac), minVector), maxVector);
        var high = Vector256.Min(Vector256.Max(Vector256.Multiply(Vector256.LoadUnsafe(ref sourceRef, 8), ac), minVector), maxVector);
        var dcMask = Vector256.Create(-1, 0, 0, 0, 0, 0, 0, 0);
        var dcValue = Vector256.Create(Math.Clamp(coefficients[0] * dcFactor, short.MinValue, short.MaxValue));
        low = Vector256.BitwiseOr(Vector256.BitwiseAnd(dcMask, dcValue), Vector256.AndNot(low, dcMask));
        if (whtAdd != 0)
        {
            low = Vector256.Add(low, Vector256.Create(whtAdd, 0, 0, 0, 0, 0, 0, 0));
        }

        // 拆半喂 IDCT：low = [x0(0..3) | x1(4..7)]、high = [x2(8..11) | x3(12..15)]
        var x0 = low.GetLower();
        var x1 = low.GetUpper();
        var x2 = high.GetLower();
        var x3 = high.GetUpper();

        DctButterfly(x0, x1, x2, x3, 0, out var f0, out var f1, out var f2, out var f3);
        Transpose4x4(ref f0, ref f1, ref f2, ref f3);
        DctButterfly(f0, f1, f2, f3, 3, out var g0, out var g1, out var g2, out var g3);
        Transpose4x4(ref g0, ref g1, ref g2, ref g3);

        // 行循环加预测 + 饱和 + 整行 32 位写（g0-g3 为行 0-3）
        WriteFusedRow(g0, prediction, predictionOffset + 0 * predictionStride, plane, stride, x, y + 0);
        WriteFusedRow(g1, prediction, predictionOffset + 1 * predictionStride, plane, stride, x, y + 1);
        WriteFusedRow(g2, prediction, predictionOffset + 2 * predictionStride, plane, stride, x, y + 2);
        WriteFusedRow(g3, prediction, predictionOffset + 3 * predictionStride, plane, stride, x, y + 3);
    }

    /// <summary>融合块的单行写出：读 4 预测字节零扩展 + 系数 + 饱和 + 32 位写（与 IdctAdd 向量路径同形态）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void WriteFusedRow(
        Vector128<int> coefficientRow, byte[] prediction, int predictionOffset,
        byte[] plane, int stride, int x, int y)
    {
        var raw = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
            ref prediction[predictionOffset]);
        var predicted = Vector128.Shuffle(Vector128.Create(raw).AsByte(), ByteToInt32).AsInt32();
        var sum = Vector128.Add(predicted, coefficientRow);
        var clamped = Vector128.Min(Vector128.Max(sum, Vector128<int>.Zero), Vector128.Create(255));
        var packed16 = Vector128.Narrow(clamped, clamped);
        var bytes = Vector128.Narrow(packed16.AsUInt16(), packed16.AsUInt16());
        System.Runtime.CompilerServices.Unsafe.WriteUnaligned(
            ref plane[(y + 1) * stride + x + 1], bytes.AsUInt32().GetElement(0));
    }

    private void IdctAdd(ReadOnlySpan<int> coefficients, byte[] prediction, int predictionOffset, int predictionStride, byte[] plane, int stride, int x, int y)
    {
        InverseDct(coefficients, _idctScratch);
        if (Vector128.IsHardwareAccelerated && (Sse41.IsSupported || AdvSimd.IsSupported))
        {
            var scratchVectors = MemoryMarshal.Cast<int, Vector128<int>>(_idctScratch.AsSpan());
            for (var row = 0; row < 4; row++)
            {
                // 4 个预测字节一次读入并零扩展到 int32，加系数后饱和到字节，整行一次 32 位写
                var raw = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
                    ref prediction[predictionOffset + row * predictionStride]);
                var predicted = Vector128.Shuffle(Vector128.Create(raw).AsByte(), ByteToInt32).AsInt32();
                var sum = Vector128.Add(predicted, scratchVectors[row]);
                var clamped = Vector128.Min(Vector128.Max(sum, Vector128<int>.Zero), Vector128.Create(255));
                var packed16 = Vector128.Narrow(clamped, clamped);
                var bytes = Vector128.Narrow(packed16.AsUInt16(), packed16.AsUInt16());
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(
                    ref plane[(y + row + 1) * stride + x + 1], bytes.AsUInt32().GetElement(0));
            }

            return;
        }

        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                var value = prediction[predictionOffset + row * predictionStride + column] + _idctScratch[row * 4 + column];
                plane[(y + row + 1) * stride + x + column + 1] = Clamp(value);
            }
        }
    }
}
