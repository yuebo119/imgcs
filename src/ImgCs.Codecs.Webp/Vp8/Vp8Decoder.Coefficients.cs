// VP8 宏块系数解码：skip 上下文处理、Y2/Y/U/V 四类块与逐个 token 的布尔解码。
namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    private bool DecodeMacroblockCoefficients(Vp8BoolDecoder tokens, int mbIndex)
    {
        if (_mbSkip[mbIndex])
        {
            // skip 宏块没有系数；快路径下重建也不再读 _blocks（2026-11-30 skip 快路径），
            // 可跳过 400 int 清零；原路径要保留清零，因为重建仍会走加零逆变换。
            if (!SkipMacroblockFastPath)
            {
                Array.Clear(_blocks);
            }

            // above 上下文按宏块列索引且跨行保留，必须只清本列；清整张数组会抹掉其他列的上下文，
            // 使后续行的系数解码用错概率上下文（表现为首行正确、第二行某列起整幅错）。
            var skipColumn = mbIndex % _mbColumns;
            Array.Clear(_leftYNonZero);
            Array.Clear(_leftUNonZero);
            Array.Clear(_leftVNonZero);
            Array.Clear(_aboveYNonZero, skipColumn * 4, 4);
            Array.Clear(_aboveUNonZero, skipColumn * 2, 2);
            Array.Clear(_aboveVNonZero, skipColumn * 2, 2);

            // RFC 6386 20.4 reset_mb_context：Y2 上下文（第 8 项）只在「本宏块本应有 Y2」时清零。
            // B_PRED 宏块没有 Y2 块，其 skip 不清第 8 项 —— 无条件清零会让后续非 B_PRED 宏块
            // 读到错误的 Y2 上下文，表现为「首行正确、B_PRED skip 之后整幅错」。
            if (_mbYMode[mbIndex] != BModePred)
            {
                Array.Clear(_aboveY2NonZero, skipColumn, 1);
                _leftY2NonZero = 0;
            }

            return false;
        }

        Array.Clear(_blocks);
        var mbColumn = mbIndex % _mbColumns;
        _diagMbIndex = mbIndex;
        var hasY2 = _mbYMode[mbIndex] != BModePred;
        var any = false;

        if (hasY2)
        {
            var context = _leftY2NonZero + _aboveY2NonZero[mbColumn];
            var nonzero = DecodeBlock(tokens, plane: 1, firstCoefficient: 0, context, _blocks.AsSpan(0, 16), out var y2Bits);
            if (PhaseTrace) BlockBitLog.Add((mbIndex, 0, y2Bits));
            _leftY2NonZero = nonzero ? (byte)1 : (byte)0;
            _aboveY2NonZero[mbColumn] = nonzero ? (byte)1 : (byte)0;
            any |= nonzero;
        }

        for (var by = 0; by < 4; by++)
        {
            for (var bx = 0; bx < 4; bx++)
            {
                var blockIndex = by * 4 + bx;
                // VP8 的 4 个 block type：0=Y(有 Y2)、1=Y2、2=色度(U 与 V 共用)、3=Y(无 Y2，B_PRED)。
                // 实测：把 B_PRED 的 Y 改指 type 0 会使全部语料崩到 6–10 dB（UiLow 49.31→7.09），
                // 故 type 3 是正确的映射。
                var plane = hasY2 ? 0 : 3;
                var first = hasY2 ? 1 : 0;
                var context = _leftYNonZero[by] + _aboveYNonZero[mbColumn * 4 + bx];
                var nonzero = DecodeBlock(tokens, plane, first, context, _blocks.AsSpan((1 + blockIndex) * 16, 16), out var yBits);
                if (PhaseTrace) BlockBitLog.Add((mbIndex, 1 + blockIndex, yBits));
                _leftYNonZero[by] = nonzero ? (byte)1 : (byte)0;
                _aboveYNonZero[mbColumn * 4 + bx] = nonzero ? (byte)1 : (byte)0;
                any |= nonzero;
            }
        }

        for (var chroma = 0; chroma < 2; chroma++)
        {
            var left = chroma == 0 ? _leftUNonZero : _leftVNonZero;
            var above = chroma == 0 ? _aboveUNonZero : _aboveVNonZero;
            for (var j = 0; j < 4; j++)
            {
                var bx = j & 1;
                var by = j >> 1;
                var context = left[by] + above[mbColumn * 2 + bx];
                var nonzero = DecodeBlock(tokens, 2, 0, context, _blocks.AsSpan((17 + chroma * 4 + j) * 16, 16), out var cBits);
                if (PhaseTrace) BlockBitLog.Add((mbIndex, 17 + chroma * 4 + j, cBits));
                left[by] = nonzero ? (byte)1 : (byte)0;
                above[mbColumn * 2 + bx] = nonzero ? (byte)1 : (byte)0;
                any |= nonzero;
            }
        }

        return any;
    }

    private bool DecodeBlock(Vp8BoolDecoder tokens, int plane, int firstCoefficient, int context, Span<int> destination, out int bitsUsed)
    {
        var startBits = PhaseTrace ? tokens.ReadCount : 0;
        var prof = ProfileBoolSplit;
        var stamp = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        var hasCoefficients = false;
        var previousWasZero = false;
        var dequantBase = _dequantOffsets[plane];
        var baseIndex = dequantBase + context * 11;
        var traceTokens = PhaseTrace;
        var traceTokenCount = 0;
        if (traceTokens)
        {
            BlocksTotal++;
            ContextHistogram[context]++;
        }

        for (var position = firstCoefficient; position < 16; position++)
        {
            // Scan（zigzag 目标）与 CoeffBands×33（概率表行偏移）合并为一次 ushort 查找，
            // 替代每系数两次 byte 表查找加一次乘法（BL-87 形态，用户授权累积口径接入）。
            var scanAndBand = ScanBand[position];
            var probabilities = _coefficientProbs.AsSpan(baseIndex + (scanAndBand >> 8), 11);
            var token = previousWasZero
                ? ReadTokenWithoutEob(tokens, probabilities)
                : tokens.ReadTree(Vp8Tables.CoeffTree, probabilities);
            if (PhaseTrace)
            {
                TokenHistogram[token]++;
                traceTokenCount++;
                if (token is >= 8 and <= 10 && BigTokenLog.Count < 40) BigTokenLog.Add((_diagMbIndex, token, tokens.BitsConsumed));
            }

            if (prof) { LastBoolSplit.TokenMs += BoolTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

            if (token == 11) break;

            var value = 0;
            if (token != 0)
            {
                hasCoefficients = true;
                if (token <= 4)
                {
                    value = token;
                }
                else
                {
                    // 幅度位与基数分开：插桩需要把 ReadExtra 的耗时单独累计（行为与 switch 表达式版等价）。
                    var baseValue = token switch
                    {
                        5 => 5,
                        6 => 7,
                        7 => 11,
                        8 => 19,
                        9 => 35,
                        _ => 67,
                    };
                    var extra = token switch
                    {
                        5 => ReadExtra(tokens, Vp8Tables.Pcat1),
                        6 => ReadExtra(tokens, Vp8Tables.Pcat2),
                        7 => ReadExtra(tokens, Vp8Tables.Pcat3),
                        8 => ReadExtra(tokens, Vp8Tables.Pcat4),
                        9 => ReadExtra(tokens, Vp8Tables.Pcat5),
                        _ => ReadExtra(tokens, Vp8Tables.Pcat6),
                    };
                    value = baseValue + extra;
                }

                if (prof) { LastBoolSplit.ExtraMs += BoolTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
                if (tokens.ReadBit128() != 0) value = -value;
                if (prof) { LastBoolSplit.SignMs += BoolTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
            }

            destination[scanAndBand & 0xFF] = value;
            context = Math.Min(Math.Abs(value), 2);
            baseIndex = dequantBase + context * 11;
            previousWasZero = value == 0;
            if (prof) { LastBoolSplit.RestMs += BoolTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
        }

        if (traceTokens)
        {
            // token 数含 EOB：1 = 全零块（首 token 即 EOB）
            BlockTokenCountHistogram[Math.Min(traceTokenCount, 15)]++;
        }

        bitsUsed = PhaseTrace ? tokens.ReadCount - startBits : 0;
        return hasCoefficients;
    }
}
