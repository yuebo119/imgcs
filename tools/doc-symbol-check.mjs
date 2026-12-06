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
    'docs/usage.md',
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
    // MSBuild / 发布属性（不是 C# 符号）
    'IsAotCompatible',
    // 语言、编译器与特性
    'InternalsVisibleTo', 'AggressiveInlining', 'AggressiveOptimization', 'MethodImpl', 'MethodImplOptions',
    'Nullable', 'RuntimeHelpers', 'GetTimestamp', 'NativeAOT', 'DOTNET_TieredPGO', 'DOTNET_TieredCompilation',
    // 外部工具与包
    'BenchmarkDotNet', 'Stryker', 'Coverlet', 'ReportGenerator', 'Roslyn', 'JitDisasm', 'Crc32',
    // 格式与规范术语
    'EXIF', 'JPEG', 'PNG', 'GIF', 'BMP', 'TIFF', 'WebP', 'QOI', 'TGA', 'PBM', 'ICO', 'CUR', 'ANI', 'EXR',
    'Deflate', 'Inflate', 'LZW', 'RLE', 'Huffman', 'ICC', 'JFIF', 'Exif', 'XMP', 'IPTC',
    // 项目文件与流程名
    'README', 'CHANGELOG', 'LICENSE',
]);

// 文件扩展名：反引号里的 `Type.cs`、`PublicAPI.Unshipped.txt` 形态是文件名，不是成员引用。
const FILE_EXTENSIONS = new Set([
    'txt', 'cs', 'md', 'json', 'mjs', 'js', 'sh', 'ps1', 'yaml', 'yml', 'xml', 'props', 'targets',
    'csproj', 'slnx', 'sln', 'config', 'csv', 'html', 'svg', 'png', 'log',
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
    const typeNames = new Set();
    const typePattern = /\b(?:class|struct|enum|interface|record|delegate)\s+([A-Z]\w+)/g;
    // 成员声明：Name 后跟 ( { ; => =。枚举成员独占一行时以逗号结尾，单独一条。
    const memberPattern = /\b([A-Z]\w{4,})\s*(?:\(|=>|\{|;)/g;
    const enumMemberPattern = /^\s*([A-Z]\w{4,})\s*,\s*$/gm;
    const enumOrConstPattern = /\b([A-Z]\w{4,})\s*=\s*(?:0x|-?\d|true|false|")/g;
    for (const file of files) {
        const text = readFileSync(file, 'utf8');
        let m;
        while ((m = typePattern.exec(text)) !== null) {
            defined.add(m[1]);
            typeNames.add(m[1]);
        }
        while ((m = memberPattern.exec(text)) !== null) defined.add(m[1]);
        while ((m = enumMemberPattern.exec(text)) !== null) defined.add(m[1]);
        while ((m = enumOrConstPattern.exec(text)) !== null) defined.add(m[1]);
    }
    return { defined, typeNames };
}

// 「类型 → 成员名集合」。只解析文档里实际出现的限定名，避免全库语法分析。
// 覆盖 partial 类型（同一类型名在多个文件各有一段体）与嵌套类型（成员含在体文本内）。
// 判据宽松：成员名出现在类型体文本中即视为已定义；注释与字符串也会命中，与既有宽松判据一致。
function collectQualifiedMembers(files, pairs) {
    const bodies = new Map();
    for (const file of files) {
        const text = readFileSync(file, 'utf8');
        for (const typeName of pairs.keys()) {
            const re = new RegExp(`\\b(?:class|struct|enum|interface|record)\\s+${typeName}\\b`, 'g');
            let m;
            while ((m = re.exec(text)) !== null) {
                const braceStart = text.indexOf('{', m.index);
                if (braceStart < 0) continue;
                let depth = 0;
                let i = braceStart;
                for (; i < text.length; i++) {
                    if (text[i] === '{') depth++;
                    else if (text[i] === '}') {
                        depth--;
                        if (depth === 0) { i++; break; }
                    }
                }
                const body = text.slice(braceStart, i);
                if (!bodies.has(typeName)) bodies.set(typeName, []);
                bodies.get(typeName).push(body);
            }
        }
    }

    const qualified = new Set();
    for (const [typeName, members] of pairs) {
        const text = (bodies.get(typeName) ?? []).join('\n');
        for (const member of members) {
            if (new RegExp(`\\b${member}\\b`).test(text)) qualified.add(`${typeName}.${member}`);
        }
    }
    return qualified;
}

// 反引号里的名称可能是限定形态（Type.Member、Ns.Type.Member）。取最后两段作为
// 「类型 + 成员」，左侧类型名在源码有定义时按类型体严格校验；不是本库类型则视为外部名称放行。
function splitQualified(name) {
    const parts = name.split('.');
    if (parts.length < 2) return null;
    const typeName = parts[parts.length - 2];
    const member = parts[parts.length - 1];
    if (!/^[A-Z]/.test(typeName) || !/^[A-Z]/.test(member)) return null;
    return { typeName, member };
}

// 反引号名称之前紧邻「删除/移除/已删除」且中间最多隔一个空格，视为历史陈述。
// 只看名称前面 12 个字符，避免「删除 A、新增 B」把 B 也放行。
function isRemovalMention(text, nameIndex) {
    const prefix = text.slice(Math.max(0, nameIndex - 12), nameIndex);
    return /(?:已删除|删除|移除)\s*$/u.test(prefix);
}

function main() {
    const files = [...listSourceFiles('src'), ...listSourceFiles('tests'), ...listSourceFiles('bench')];
    const { defined, typeNames } = collectDefinedNames(files);

    // 第一遍：收集文档里出现的「类型.成员」对，只保留左侧是本库类型的。
    const pairs = new Map();
    const docPattern = /`([A-Z][A-Za-z0-9_.]{4,})`/g;
    const docTexts = new Map();
    for (const doc of SCANNED_DOCS) {
        if (!existsSync(doc)) continue;
        const text = readFileSync(doc, 'utf8');
        docTexts.set(doc, text);
        let m;
        while ((m = docPattern.exec(text)) !== null) {
            const split = splitQualified(m[1]);
            if (split === null || !typeNames.has(split.typeName)) continue;
            if (!pairs.has(split.typeName)) pairs.set(split.typeName, new Set());
            pairs.get(split.typeName).add(split.member);
        }

        // 代码块里的静态调用形态（Type.Member(）同样纳入校验：反引号只覆盖正文提及，
        // 示例代码里的入口名此前无人检查（2026-12-05：README 的 TryEncodeFloat 长期指向不存在的门面方法）。
        const callPattern = /\b([A-Z]\w+)\.([A-Z]\w+)\s*\(/g;
        while ((m = callPattern.exec(text)) !== null) {
            if (!typeNames.has(m[1])) continue;
            if (!pairs.has(m[1])) pairs.set(m[1], new Set());
            pairs.get(m[1]).add(m[2]);
        }
    }

    // 第二遍：按类型体校验限定名。
    const qualified = collectQualifiedMembers(files, pairs);
    const missing = new Map();

    for (const [doc, text] of docTexts) {
        const seen = new Set();
        const pattern = /`([A-Z][A-Za-z0-9_.]{4,})`/g;
        let m;
        while ((m = pattern.exec(text)) !== null) {
            const name = m[1];
            if (seen.has(name)) continue;
            // 文档占位符：任一段以 Xxx 开头（如 ImgCs.Codecs.Xxx）。
            if (name.split('.').some((part) => part.startsWith('Xxx'))) continue;

            const split = splitQualified(name);
            if (split !== null && typeNames.has(split.typeName)) {
                const key = `${split.typeName}.${split.member}`;
                if (qualified.has(key) || isRemovalMention(text, m.index)) continue;
                seen.add(name);
                if (!missing.has(doc)) missing.set(doc, []);
                missing.get(doc).push(key);
                continue;
            }

            // 含点但左侧不是本库类型：命名空间、外部类型，或文件名（最后一段小写开头）。
            // 文件名形态：扩展名白名单直接放行，其余退回第一段做裸名检查（如 Quantizer.cs）。
            if (name.includes('.')) {
                const parts = name.split('.');
                const last = parts[parts.length - 1];
                if (!/^[A-Z]/.test(last)) {
                    if (FILE_EXTENSIONS.has(last.toLowerCase())) continue;
                    const head = parts[0];
                    if (!defined.has(head) && !ALLOWED.has(head)) {
                        seen.add(name);
                        if (!missing.has(doc)) missing.set(doc, []);
                        missing.get(doc).push(name);
                    }
                }
                continue;
            }

            if (defined.has(name) || ALLOWED.has(name)) continue;
            // 「删除 X」「移除 X」是历史陈述：名称本就不该存在。只豁免紧邻的这一个名称，不豁免整行。
            if (isRemovalMention(text, m.index)) continue;
            seen.add(name);
            if (!missing.has(doc)) missing.set(doc, []);
            missing.get(doc).push(name);
        }

        // 代码块静态调用：Type.Member( 必须能在该类型体中找到成员。
        const callPattern = /\b([A-Z]\w+)\.([A-Z]\w+)\s*\(/g;
        while ((m = callPattern.exec(text)) !== null) {
            if (!typeNames.has(m[1])) continue;
            const key = `${m[1]}.${m[2]}`;
            if (seen.has(key) || qualified.has(key)) continue;
            seen.add(key);
            if (!missing.has(doc)) missing.set(doc, []);
            missing.get(doc).push(key);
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
