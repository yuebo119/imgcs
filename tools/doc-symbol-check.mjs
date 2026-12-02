#!/usr/bin/env node
// 文档符号存在性门禁（任务 O-11）：文档里用反引号写出的本库类型与成员名，必须在源码中有定义。
// 拦的是「文档声称存在、代码里没有」这类漂移（先例：PooledBuffer、ImageLimits 曾在文档里有、代码里无）。
// 用法：
//   node tools/doc-symbol-check.mjs            打印所有未命中的标识符（按文件分组），exit 0
//   node tools/doc-symbol-check.mjs --check    有未命中即 exit 1
// 判据：
//   · 扫描范围见 SCANNED_DOCS。ADR 与 docs/design/ 记录的是历史决策与草案，名称可以已被删除，不纳入。
//   · 标识符形态：反引号包裹、PascalCase、长度 > 4。全小写路径、短名称不扫。
//   · 「已定义」= src/、tests/ 或 bench/ 任一 .cs 中出现以下任一形态：
//       类型声明（class/struct/enum/interface/record/delegate Name）
//       枚举成员或常量（Name = 数字 / Name, 且位于类型体内）
//       任意成员声明（修饰符 ... Name 后跟 ( { ; => =）
//     用 tests/ 与 bench/ 也算，是因为架构文档会引用测试类名与探针名作为门禁或测量载体。
//   · 以 Xxx 开头的名称是文档占位符，跳过。
//   · 「删除 X」「移除 X」里的 X 是历史陈述（名称本就不该存在），跳过。只豁免紧邻的那一个名称。
//   · ALLOWED 是确定属于外部的类型与术语。新增命中先判断是否脚本的识别缺陷，再考虑进清单。
import { readFileSync, existsSync } from 'node:fs';
import { execFileSync } from 'node:child_process';

const checkOnly = process.argv.includes('--check');

const SCANNED_DOCS = [
    'docs/architecture.md',
    'docs/requirements.md',
    'docs/format-scope.md',
    'docs/performance-plan.md',
    'README.md',
    '.ai/state.md',
];

// 文档会引用但不是本库定义的类型与名称。
const ALLOWED = new Set([
    // BCL / 框架
    'Span', 'ReadOnlySpan', 'Memory', 'ReadOnlyMemory', 'Array', 'String', 'Stream', 'MemoryStream',
    'Vector64', 'Vector128', 'Vector256', 'Vector512', 'Vector', 'Int32', 'Int64', 'Byte', 'Boolean', 'Single', 'Double',
    'Task', 'ValueTask', 'Thread', 'Interlocked', 'HashCode', 'BitConverter', 'Stopwatch', 'Dictionary',
    'ArrayPool', 'ConditionalWeakTable', 'ConcurrentBag', 'ICollection', 'IEnumerable', 'IReadOnlyList',
    'IOException', 'NotSupportedException', 'ArgumentOutOfRangeException', 'ArgumentNullException', 'InvalidOperationException',
    'OverflowException', 'FormatException', 'ObjectDisposedException', 'Activator',
    // 语言、编译器与特性
    'InternalsVisibleTo', 'AggressiveInlining', 'AggressiveOptimization', 'MethodImpl', 'MethodImplOptions',
    'Nullable', 'RuntimeHelpers', 'GetTimestamp', 'NativeAOT', 'DOTNET_TieredPGO', 'DOTNET_TieredCompilation',
    // 外部工具与包
    'BenchmarkDotNet', 'Stryker', 'Coverlet', 'ReportGenerator', 'Roslyn', 'JitDisasm', 'Crc32',
    // 格式与规范术语
    'EXIF', 'JPEG', 'PNG', 'GIF', 'BMP', 'TIFF', 'WebP', 'QOI', 'TGA', 'PBM', 'ICO', 'CUR', 'ANI', 'EXR',
    'Deflate', 'Inflate', 'LZW', 'RLE', 'Huffman', 'ICC', 'JFIF', 'Exif', 'XMP', 'IPTC',
]);

function listSourceFiles(root) {
    // 用 git 枚举：不依赖 ls，且天然排除 bin/obj（已被 .gitignore 忽略）。
    let out = '';
    try {
        out = execFileSync('git', ['ls-files', root], { encoding: 'utf8' });
    } catch {
        out = '';
    }
    return out.split('\n').filter((f) => f.endsWith('.cs'));
}

// 把 src/、tests/、bench/ 的所有 .cs 拼成一份大文本，再用几个宽松形态找「名字是否出现过」。
// 不做完整语法解析：目的是发现「文档写了、代码完全没有」的名字，宁可多收录也不误报。
function collectDefinedNames(files) {
    const defined = new Set();
    const typePattern = /\b(?:class|struct|enum|interface|record|delegate)\s+([A-Z]\w+)/g;
    // 成员声明：Name 后跟 ( { ; => =。枚举成员独占一行时以逗号结尾，单独一条。
    const memberPattern = /\b([A-Z]\w{4,})\s*(?:\(|=>|\{|;)/g;
    const enumMemberPattern = /^\s*([A-Z]\w{4,})\s*,\s*$/gm;
    const enumOrConstPattern = /\b([A-Z]\w{4,})\s*=\s*(?:0x|-?\d|true|false|")/g;
    for (const file of files) {
        const text = readFileSync(file, 'utf8');
        let m;
        while ((m = typePattern.exec(text)) !== null) defined.add(m[1]);
        while ((m = memberPattern.exec(text)) !== null) defined.add(m[1]);
        while ((m = enumMemberPattern.exec(text)) !== null) defined.add(m[1]);
        while ((m = enumOrConstPattern.exec(text)) !== null) defined.add(m[1]);
    }
    return defined;
}

// 反引号名称之前紧邻「删除/移除/已删除」且中间最多隔一个空格，视为历史陈述。
// 只看名称前面 12 个字符，避免「删除 A、新增 B」把 B 也放行。
function isRemovalMention(text, nameIndex) {
    const prefix = text.slice(Math.max(0, nameIndex - 12), nameIndex);
    return /(?:已删除|删除|移除)\s*$/u.test(prefix);
}

function main() {
    const files = [...listSourceFiles('src'), ...listSourceFiles('tests'), ...listSourceFiles('bench')];
    const defined = collectDefinedNames(files);
    const missing = new Map();

    for (const doc of SCANNED_DOCS) {
        if (!existsSync(doc)) continue;
        const text = readFileSync(doc, 'utf8');
        const seen = new Set();
        const pattern = /`([A-Z][A-Za-z0-9_]{4,})`/g;
        let m;
        while ((m = pattern.exec(text)) !== null) {
            const name = m[1];
            if (seen.has(name) || defined.has(name) || ALLOWED.has(name) || name.startsWith('Xxx')) continue;
            // 「删除 X」「移除 X」是历史陈述：名称本就不该存在。只豁免紧邻的这一个名称，不豁免整行。
            if (isRemovalMention(text, m.index)) continue;
            seen.add(name);
            if (!missing.has(doc)) missing.set(doc, []);
            missing.get(doc).push(name);
        }
    }

    if (missing.size === 0) {
        console.log('文档符号门禁通过（扫描 ' + SCANNED_DOCS.length + ' 份文档）');
        return 0;
    }

    let total = 0;
    for (const [doc, names] of missing) {
        total += names.length;
        console.error(`${doc}：${names.length} 个标识符在源码中无定义`);
        for (const name of names) console.error(`  ${name}`);
    }
    console.error(`共 ${total} 处未命中。`);
    return checkOnly ? 1 : 0;
}

process.exit(main());
