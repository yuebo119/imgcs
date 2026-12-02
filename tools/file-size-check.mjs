#!/usr/bin/env node
// 文件规模门禁（ADR-022 决策 4）。
// 规则：src 下单文件超过 400 行即红；存量超限文件由 tools/file-size-baseline.txt 放行，
// 但行数不得超过基线值（只许收敛，不许继续膨胀）。
// 用法：
//   node tools/file-size-check.mjs            报告模式（列出超限与基线状态）
//   node tools/file-size-check.mjs --write-baseline  生成基线
//   node tools/file-size-check.mjs --check    门禁模式（违规 exit 1）
import { readFileSync, readdirSync, statSync, writeFileSync, existsSync } from 'node:fs';
import { join } from 'node:path';

const Limit = 400;
const srcRoot = 'src';
const baselinePath = 'tools/file-size-baseline.txt';
const writeBaseline = process.argv.includes('--write-baseline');
const checkOnly = process.argv.includes('--check');

function* walk(dir) {
  for (const name of readdirSync(dir)) {
    if (name === 'bin' || name === 'obj') continue;
    const path = join(dir, name);
    const stat = statSync(path);
    if (stat.isDirectory()) yield* walk(path);
    else if (name.endsWith('.cs')) yield path;
  }
}

function lineCount(path) {
  return readFileSync(path, 'utf8').replace(/\r\n/g, '\n').split('\n').length;
}

const oversized = [];
for (const path of walk(srcRoot)) {
  const lines = lineCount(path);
  if (lines > Limit) oversized.push({ path: path.replace(/\\/g, '/'), lines });
}
oversized.sort((a, b) => b.lines - a.lines);

if (writeBaseline) {
  const content = [
    '# 文件规模基线（ADR-022 决策 4）',
    '# 格式：路径<TAB>当前行数。只许收敛：改动后的行数不得超过此处记录。',
    ...oversized.map((entry) => `${entry.path}\t${entry.lines}`),
    '',
  ].join('\n');
  writeFileSync(baselinePath, content, 'utf8');
  console.log(`已写入 ${baselinePath}（${oversized.length} 个超限文件）`);
  process.exit(0);
}

const baseline = new Map();
if (existsSync(baselinePath)) {
  for (const line of readFileSync(baselinePath, 'utf8').split('\n')) {
    if (line.startsWith('#') || line.trim() === '') continue;
    const [path, lines] = line.split('\t');
    if (path) baseline.set(path.trim(), Number(lines));
  }
}

const violations = [];
for (const entry of oversized) {
  const cap = baseline.get(entry.path);
  if (cap === undefined) {
    violations.push(`新增超限文件：${entry.path}（${entry.lines} 行，上限 ${Limit}）`);
  } else if (entry.lines > cap) {
    violations.push(`超限文件继续膨胀：${entry.path}（${entry.lines} 行，基线 ${cap}）`);
  }
}

if (!checkOnly) {
  console.log(`文件规模报告（上限 ${Limit} 行）`);
  for (const entry of oversized) {
    const cap = baseline.get(entry.path);
    const state = cap === undefined ? '未登记' : entry.lines > cap ? '膨胀' : `基线 ${cap}`;
    console.log(`  ${entry.lines}  ${entry.path}  [${state}]`);
  }
  console.log(`超限文件 ${oversized.length} 个，违规 ${violations.length} 个`);
}

if (checkOnly && violations.length > 0) {
  for (const violation of violations) console.error(violation);
  process.exit(1);
}

if (checkOnly) console.log(`文件规模通过（超限 ${oversized.length} 个，均在基线内）`);
process.exit(0);
