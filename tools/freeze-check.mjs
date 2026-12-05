#!/usr/bin/env node
// 冻结清单校验（ADR-027 §6，F-5）：关键契约文件的哈希清单，发布时启用。
// 用法：
//   node tools/freeze-check.mjs --write   生成 tools/freeze-manifest.json
//   node tools/freeze-check.mjs --check   比对（任一文件缺失或内容变化即 exit 1）
// 清单故意只覆盖「发布契约」文件：PublicAPI、ADR-027、架构文档、门禁基线。
// 改这些文件必须显式重生成清单并单独提交，形成发布前的审计 trail。
import { readFileSync, writeFileSync, existsSync } from 'node:fs';
import { createHash } from 'node:crypto';

const manifestPath = 'tools/freeze-manifest.json';
const write = process.argv.includes('--write');
const check = process.argv.includes('--check');

const files = [
    'README.md',
    'docs/architecture.md',
    'docs/format-scope.md',
    'docs/decisions/ADR-027-architecture-freeze.md',
    'perf-thresholds.md',
    'perf-budgets.md',
    'src/ImgCs.Abstractions/PublicAPI.Shipped.txt',
    'src/ImgCs.Abstractions/PublicAPI.Unshipped.txt',
    'src/ImgCs/PublicAPI.Shipped.txt',
    'src/ImgCs/PublicAPI.Unshipped.txt',
    'src/ImgCs.Imaging/PublicAPI.Shipped.txt',
    'src/ImgCs.Imaging/PublicAPI.Unshipped.txt',
    'tools/api-surface-baseline.json',
    'tools/arch-invariants-baseline.json',
    'tools/public-struct-baseline.json',
];

const hash = (text) => createHash('sha256').update(text.replace(/\r\n/g, '\n')).digest('hex');

if (write) {
    const entries = {};
    for (const file of files) {
        if (!existsSync(file)) {
            console.error(`缺少关键文件：${file}`);
            process.exit(1);
        }

        entries[file] = hash(readFileSync(file, 'utf8'));
    }

    writeFileSync(manifestPath, `${JSON.stringify({ _readme: '发布契约文件哈希清单（ADR-027 §6）。改文件必须显式重生成。', files: entries }, null, 1)}\n`, 'utf8');
    console.log(`已写入 ${manifestPath}（${files.length} 个文件）`);
    process.exit(0);
}

if (!check) {
    console.error('用法：node tools/freeze-check.mjs --write | --check');
    process.exit(2);
}

if (!existsSync(manifestPath)) {
    console.error(`缺少 ${manifestPath}，先运行 --write`);
    process.exit(1);
}

const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'));
const problems = [];
for (const [file, expected] of Object.entries(manifest.files ?? {})) {
    if (!existsSync(file)) {
        problems.push(`关键文件缺失：${file}`);
        continue;
    }

    if (hash(readFileSync(file, 'utf8')) !== expected) problems.push(`关键文件已变更：${file}`);
}

if (problems.length > 0) {
    console.error('freeze-check: FAIL');
    for (const problem of problems) console.error(`  ${problem}`);
    console.error('如为合法变更，重跑 node tools/freeze-check.mjs --write 并单独提交清单。');
    process.exit(1);
}

console.log(`freeze-check: PASS（${Object.keys(manifest.files ?? {}).length} 个关键文件一致）`);
