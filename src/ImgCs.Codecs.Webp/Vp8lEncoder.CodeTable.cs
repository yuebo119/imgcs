// 规范 Huffman 码表构建与符号写出。
namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lEncoder
{
    internal sealed class CodeTable
    {
        private readonly int[] _codes;
        private readonly byte[] _lengths;
        private readonly int _alphabetSize;
        private readonly bool _single;

        private CodeTable(int[] codes, byte[] lengths, int alphabetSize, int singleSymbol = -1)
        {
            _codes = codes;
            _lengths = lengths;
            _alphabetSize = alphabetSize;
            _single = singleSymbol >= 0;
        }

        public byte[] Lengths => _lengths;

        public static CodeTable BuildEmpty(int alphabetSize) => new(new int[alphabetSize], new byte[alphabetSize], alphabetSize);

        public static CodeTable Build(int[] frequencies, int maxCodeLength = 15, HuffmanScratch? scratch = null)
        {
            var alphabetSize = frequencies.Length;
            // lengths 进入返回实例并在写出阶段使用，不能复用；临时容器走 scratch
            var lengths = new byte[alphabetSize];
            var symbols = scratch is null ? new List<int>() : scratch.Symbols ??= new List<int>();
            symbols.Clear();
            for (var i = 0; i < alphabetSize; i++)
            {
                if (frequencies[i] > 0) symbols.Add(i);
            }

            if (symbols.Count == 0)
            {
                lengths[0] = 1;
                return new CodeTable([0], lengths, alphabetSize, singleSymbol: 0);
            }

            if (symbols.Count == 1)
            {
                lengths[symbols[0]] = 1;
                return new CodeTable([0], lengths, alphabetSize, singleSymbol: symbols[0]);
            }

            // 简单 Huffman：反复合并最小频次；超上限层数时对频次做平滑后重试
            while (true)
            {
                var built = BuildLengths(frequencies, symbols, maxCodeLength, lengths, scratch);
                if (built) break;
                for (var i = 0; i < alphabetSize; i++) if (frequencies[i] > 0) frequencies[i] = (frequencies[i] + 1) / 2;
            }

            // 规范码分配（RFC 1951 式）：按长度递增，同长度按符号升序。
            // 存位反序值：码字 MSB 先写入，反序后即为 LSB 位流一次写入的位序（Write 直接消费）
            var codes = new int[alphabetSize];
            // 手写排序替代 OrderBy/ThenBy/ToArray 的三次分配：键为 (码长, 符号)，符号唯一故无相等键
            int[] ordered;
            if (scratch is not null)
            {
                ordered = scratch.Ordered is { } cachedOrdered && cachedOrdered.Length >= symbols.Count
                    ? cachedOrdered
                    : scratch.Ordered = new int[symbols.Count];
            }
            else
            {
                ordered = new int[symbols.Count];
            }

            for (var i = 0; i < symbols.Count; i++) ordered[i] = symbols[i];
            Array.Sort(ordered, 0, symbols.Count, Comparer<int>.Create((a, b) =>
            {
                var byLength = lengths[a].CompareTo(lengths[b]);
                return byLength != 0 ? byLength : a.CompareTo(b);
            }));
            var code = 0;
            var index = 0;
            var previousLength = 0;
            // ordered 可能复用更大的缓冲：上界必须用有效符号数，不能用数组长度
            for (var length = 1; length <= 15 && index < symbols.Count; length++)
            {
                code <<= length - previousLength;
                previousLength = length;
                while (index < symbols.Count && lengths[ordered[index]] == length)
                {
                    var reversed = 0;
                    for (var i = 0; i < length; i++) reversed |= ((code >> (length - 1 - i)) & 1) << i;
                    codes[ordered[index]] = reversed;
                    code++;
                    index++;
                }
            }

            return new CodeTable(codes, lengths, alphabetSize);
        }

        private static bool BuildLengths(int[] frequencies, List<int> symbols, int maxCodeLength, byte[] lengths, HuffmanScratch? scratch)
        {
            Array.Clear(lengths, 0, lengths.Length);
            var nodes = scratch is null ? new List<(long Weight, int Left, int Right, int Symbol)>() : scratch.Nodes ??= new List<(long Weight, int Left, int Right, int Symbol)>();
            nodes.Clear();
            var queue = scratch is null ? new PriorityQueue<int, long>() : scratch.Queue ??= new PriorityQueue<int, long>();
            queue.Clear();

            foreach (var symbol in symbols)
            {
                nodes.Add((frequencies[symbol], -1, -1, symbol));
                queue.Enqueue(nodes.Count - 1, frequencies[symbol]);
            }

            while (queue.Count > 1)
            {
                var left = queue.Dequeue();
                var right = queue.Dequeue();
                var weight = nodes[left].Weight + nodes[right].Weight;
                nodes.Add((weight, left, right, -1));
                queue.Enqueue(nodes.Count - 1, weight);
            }

            var root = queue.Dequeue();
            var depths = scratch?.Depths is { } cachedDepths && cachedDepths.Length >= nodes.Count
                ? cachedDepths
                : (scratch is not null ? scratch.Depths = new int[nodes.Count] : new int[nodes.Count]);
            var stack = scratch is null ? new Stack<(int Node, int Depth)>() : scratch.Walk ??= new Stack<(int Node, int Depth)>();
            stack.Clear();
            stack.Push((root, 0));
            var maxDepth = 0;
            while (stack.Count > 0)
            {
                var (node, depth) = stack.Pop();
                depths[node] = depth;
                if (nodes[node].Symbol >= 0)
                {
                    if (depth == 0) depth = 1;
                    if (depth > maxDepth) maxDepth = depth;
                    lengths[nodes[node].Symbol] = (byte)depth;
                    continue;
                }

                stack.Push((nodes[node].Left, depth + 1));
                stack.Push((nodes[node].Right, depth + 1));
            }

            return maxDepth <= maxCodeLength;
        }

        public void Write(BitWriter writer, int symbol)
        {
            if (_single)
            {
                return; // 单叶子树不消费位
            }

            if (symbol < 0 || symbol >= _alphabetSize) return;
            var length = _lengths[symbol];
            if (length == 0) return;
            if (Log is not null && Log.Count < 12) Log.Add($"write sym={symbol} len={length} code={_codes[symbol]}");
            // 码字在 Build 时已存位反序值（MSB 先写的码字反序后恰为 LSB 位流的写入序），一次写入
            writer.WriteBits(_codes[symbol], length);
        }
    }
}
