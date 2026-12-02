// VP8L 位流写入器：64 位累加器形态（默认）与逐字节对照形态。
namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lEncoder
{
    internal sealed class BitWriter
    {
        private ulong _accumulator;
        private int _bitCount;
        private int _bytePosition;

        public BitWriter(byte[] buffer)
        {
            Buffer = buffer;
        }

        public byte[] Buffer { get; }

        public int Length => _bytePosition + (_bitCount + 7) / 8;

        /// <summary>
        /// 诊断开关：false 时回到逐字节填位形态，仅供 <c>--kernel webp-cost-ab</c> 同进程交替对比。
        /// 生产恒为 true。依据：位写入段占判定语料 49.5%（--kernel webp-stat 三段归因），
        /// 逐字节形态每次 WriteBits 至少一次 Buffer 读-改-写；累加器形态每 32 位一次 4 字节落盘。
        /// </summary>
        internal static bool AccumulatorEnabled = true;

        public void WriteBits(int value, int count)
        {
            // count > 32 时累加器数学不成立（_bitCount < 32 + count 可能超 64），退回逐字节
            if (!AccumulatorEnabled || count > 32)
            {
                WriteBitsByteWise(value, count);
                return;
            }

            // 64 位累加器：码字/附加位一次拼入（count ≤ 32 且 _bitCount < 32，故不溢出），
            // 满 32 位一次落 4 字节（LSB 序，与逐字节形态逐位等价）。
            var mask = count >= 32 ? 0xFFFFFFFFu : (1u << count) - 1u;
            _accumulator |= (ulong)(value & mask) << _bitCount;
            _bitCount += count;
            while (_bitCount >= 32)
            {
                Buffer[_bytePosition] = (byte)_accumulator;
                Buffer[_bytePosition + 1] = (byte)(_accumulator >> 8);
                Buffer[_bytePosition + 2] = (byte)(_accumulator >> 16);
                Buffer[_bytePosition + 3] = (byte)(_accumulator >> 24);
                _accumulator >>= 32;
                _bitCount -= 32;
                _bytePosition += 4;
            }
        }

        /// <summary>原形态（对照用）：按目标字节剩余位宽逐字节填入，进入新字节先清零。</summary>
        private void WriteBitsByteWise(int value, int count)
        {
            var bitPosition = _bytePosition * 8 + _bitCount;
            while (count > 0)
            {
                var byteIndex = bitPosition >> 3;
                var bitIndex = bitPosition & 7;
                if (bitIndex == 0) Buffer[byteIndex] = 0;
                var take = Math.Min(count, 8 - bitIndex);
                Buffer[byteIndex] |= (byte)((value & ((1 << take) - 1)) << bitIndex);
                value >>>= take;
                bitPosition += take;
                count -= take;
            }

            _bytePosition = bitPosition >> 3;
            _bitCount = bitPosition & 7;
        }

        public void Flush()
        {
            // 逐字节形态已在 WriteBits 内把末尾部分字节填完（_accumulator 未使用），
            // 只有累加器形态需要把余位落成部分字节（池化缓冲不保证为 0，逐字节显式赋值）。
            if (!AccumulatorEnabled) return;
            while (_bitCount > 0)
            {
                var take = Math.Min(_bitCount, 8);
                Buffer[_bytePosition] = (byte)(_accumulator & ((1UL << take) - 1));
                _accumulator >>= take;
                _bitCount -= take;
                _bytePosition++;
            }
        }
    }
}
