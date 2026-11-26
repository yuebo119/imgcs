#!/usr/bin/env node
// 内核登记表生成与校验（ADR-009 验证体系 V5）。
//
// 做两件事：
// 1. 扫描 src/**/Kernels/*.cs 的文件头 `// kernel: <id>` 与 `// falsified: <BL 列表 | none>`；
// 2. 生成 docs/kernel-registry.md 并校验：
//    - 每个内核文件都有且只有一行 kernel / falsified；
//    - kernel 标识唯一且形如 `格式.段[.子段]`；
//    - 列表里的每个 BL 编号都存在于 perf-falsified-index.json（台账与代码不脱钩）。
//
// 用法：
//   node tools/kernel-index.mjs            重新生成 docs/kernel-registry.md
//   node tools/kernel-index.mjs --check    只校验（文件头合法 + 磁盘内容与生成结果一致），不写盘
//
// 退出码：0 校验通过 / 1 校验失败 / 2 用法错误。
import { readFileSync, writeFileSync, readdirSync, existsSync, statSync } from 'node:fs';
import { join, relative, dirname, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const REGISTRY_PATH = join(ROOT, 'docs', 'kernel-registry.md');
const FALSIFIED_INDEX_PATH = join(ROOT, 'perf-falsified-index.json');

const KERNEL_LINE = /^\s*\/\/\s*kernel:\s*(\S+)\s*$/;
const FALSIFIED_LINE = /^\s*\/\/\s*falsified:\s*(.+?)\s*$/;
const KERNEL_ID = /^[a-z0-9]+(?:-[a-z0-9]+)*(?:\.[a-z0-9]+(?:-[a-z0-9]+)*)+$/;
const BL_ID = /^BL-\d+$/;

function fail(message) {
    console.error(`kernel-index: ${message}`);
    process.exit(1);
}

function listKernelFiles(dir, insideKernels = false) {
    const found = [];
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
        const full = join(dir, entry.name);
        if (entry.isDirectory()) {
            if (entry.name === 'bin' || entry.name === 'obj') continue;
            found.push(...listKernelFiles(full, entry.name === 'Kernels'));
            continue;
        }

        if (insideKernels && entry.isFile() && entry.name.endsWith('.cs')) {
            found.push(full);
        }
    }

    return found;
}

function loadFalsifiedIds() {
    if (!existsSync(FALSIFIED_INDEX_PATH)) fail(`找不到 ${relative(ROOT, FALSIFIED_INDEX_PATH)}`);
    // 索引文件带 BOM，JSON.parse 前必须剥掉。
    const text = readFileSync(FALSIFIED_INDEX_PATH, 'utf8').replace(/^\uFEFF/, '');
    const index = JSON.parse(text);
    if (!Array.isArray(index.entries)) fail('perf-falsified-index.json 缺少 entries 数组');
    return new Set(index.entries.map((entry) => entry.id));
}

function parseHeaders(file, knownBlIds, errors) {
    const lines = readFileSync(file, 'utf8').split(/\r?\n/);
    const kernelHits = [];
    const falsifiedHits = [];
    for (const line of lines) {
        const kernelMatch = KERNEL_LINE.exec(line);
        if (kernelMatch) kernelHits.push(kernelMatch[1]);
        const falsifiedMatch = FALSIFIED_LINE.exec(line);
        if (falsifiedMatch) falsifiedHits.push(falsifiedMatch[1]);
    }

    const rel = relative(ROOT, file).split(sep).join('/');
    if (kernelHits.length !== 1) errors.push(`${rel}：kernel 行应为 1 行，实际 ${kernelHits.length} 行`);
    if (falsifiedHits.length !== 1) errors.push(`${rel}：falsified 行应为 1 行，实际 ${falsifiedHits.length} 行`);
    if (kernelHits.length !== 1 || falsifiedHits.length !== 1) return null;

    const kernel = kernelHits[0];
    if (!KERNEL_ID.test(kernel)) errors.push(`${rel}：kernel 标识 "${kernel}" 不符合 格式.段[.子段] 形态`);

    const raw = falsifiedHits[0];
    let falsified;
    if (raw === 'none') {
        falsified = [];
    } else {
        falsified = raw.split(/\s+/).filter(Boolean);
        for (const id of falsified) {
            if (!BL_ID.test(id)) errors.push(`${rel}：falsified 项 "${id}" 不是 BL-<数字>`);
            else if (!knownBlIds.has(id)) errors.push(`${rel}：falsified 引用的 ${id} 不存在于 perf-falsified-index.json`);
        }
    }

    return { kernel, file: rel, falsified };
}

function build() {
    const kernelFiles = listKernelFiles(join(ROOT, 'src')).sort();
    if (kernelFiles.length === 0) fail('src/**/Kernels 下没有找到任何 .cs 文件');

    const knownBlIds = loadFalsifiedIds();
    const errors = [];
    const entries = [];
    const seen = new Map();

    for (const file of kernelFiles) {
        const entry = parseHeaders(file, knownBlIds, errors);
        if (entry === null) continue;
        if (seen.has(entry.kernel)) {
            errors.push(`kernel 标识重复：${entry.kernel} 出现于 ${seen.get(entry.kernel)} 与 ${entry.file}`);
            continue;
        }

        seen.set(entry.kernel, entry.file);
        entries.push(entry);
    }

    entries.sort((left, right) => left.kernel.localeCompare(right.kernel, 'en'));

    const lines = [
        '# 内核登记表',
        '',
        '> 由 `node tools/kernel-index.mjs` 从 `src/**/Kernels/*.cs` 的文件头生成，勿手改。',
        '> `falsified` 列是该内核已实测过的死路与下界编号，单一事实源是 `perf-falsified-index.json`；',
        '> `node tools/kernel-index.mjs --check` 校验文件头、编号可查与生成结果一致（ADR-009 验证体系 V5）。',
        '',
        `共 ${entries.length} 个内核，${entries.filter((entry) => entry.falsified.length > 0).length} 个带已证伪记录，` +
            `引用 ${new Set(entries.flatMap((entry) => entry.falsified)).size} 个不同的 BL 编号。`,
        '',
        '| kernel | 文件 | falsified |',
        '|---|---|---|',
        ...entries.map(
            (entry) =>
                `| \`${entry.kernel}\` | \`${entry.file}\` | ${entry.falsified.length === 0 ? '—' : entry.falsified.join(' ')} |`,
        ),
        '',
    ];

    return { content: lines.join('\n'), errors, entries };
}

const checkOnly = process.argv.includes('--check');
const unknownArgs = process.argv.slice(2).filter((arg) => arg !== '--check');
if (unknownArgs.length > 0) {
    console.error(`kernel-index: 未知参数 ${unknownArgs.join(' ')}`);
    console.error('用法：node tools/kernel-index.mjs [--check]');
    process.exit(2);
}

const { content, errors, entries } = build();
if (errors.length > 0) {
    for (const error of errors) console.error(`kernel-index: ${error}`);
    process.exit(1);
}

if (checkOnly) {
    if (!existsSync(REGISTRY_PATH)) fail('docs/kernel-registry.md 不存在，先运行 node tools/kernel-index.mjs');
    const current = readFileSync(REGISTRY_PATH, 'utf8');
    if (current !== content) {
        fail('docs/kernel-registry.md 与源码文件头不一致，运行 node tools/kernel-index.mjs 重新生成');
    }

    console.log(`kernel-index: 通过（${entries.length} 个内核，文件头与登记表一致）`);
    process.exit(0);
}

writeFileSync(REGISTRY_PATH, content, 'utf8');
console.log(`kernel-index: 已写入 docs/kernel-registry.md（${entries.length} 个内核）`);
