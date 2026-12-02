#!/usr/bin/env node
// 命名与职责门禁（ADR-022 决策 4）。
// 规则：文件名基名必须等于文件内某个顶层类型名，或以「类型名.」为前缀（同类型按职责分片）。
// 存量违规由 tools/naming-baseline.txt 放行；新增违规 exit 1。
// 用法：
//   node tools/naming-check.mjs                报告模式
//   node tools/naming-check.mjs --write-baseline  生成基线
//   node tools/naming-check.mjs --check        门禁模式
import { readFileSync, readdirSync, statSync, writeFileSync, existsSync } from 'node:fs';
import { join, basename } from 'node:path';

const srcRoot = 'src';
const baselinePath = 'tools/naming-baseline.txt';
const writeBaseline = process.argv.includes('--write-baseline');
const checkOnly = process.argv.includes('--check');

const exceptions = new Set(['AssemblyInfo.cs', 'GlobalUsings.cs']);

// 聚合文件约定：一个文件承载一族类型（选项、枚举、常量）。基名以这些后缀结尾时跳过。
const aggregateSuffixes = ['Types', 'Options', 'Enums', 'Constants'];

function* walk(dir) {
  for (const name of readdirSync(dir)) {
    if (name === 'bin' || name === 'obj') continue;
    const path = join(dir, name);
    const stat = statSync(path);
    if (stat.isDirectory()) yield* walk(path);
    else if (name.endsWith('.cs')) yield path;
  }
}

const typePattern = /^[ \t]*(?:(?:public|internal|private|protected|static|sealed|abstract|readonly|partial|ref|unsafe|new|file)\s+)*(?:class|struct|interface|enum|record)\s+([A-Za-z_]\w*)/gm;

const violations = [];
for (const path of walk(srcRoot)) {
  const name = basename(path);
  if (exceptions.has(name) || name.endsWith('.g.cs')) continue;

  const stem = name.slice(0, -3);
  if (aggregateSuffixes.some((suffix) => stem.endsWith(suffix))) continue;

  const text = readFileSync(path, 'utf8');
  const types = [...text.matchAll(typePattern)].map((match) => match[1]);
  if (types.length === 0) continue;

  const matches = types.some((type) => type === stem || stem.startsWith(type + '.'));
  if (!matches) {
    violations.push({ path: path.replace(/\\/g, '/'), stem, types: [...new Set(types)] });
  }
}

violations.sort((a, b) => a.path.localeCompare(b.path));

if (writeBaseline) {
  const content = [
    '# 命名门禁基线（ADR-022 决策 4）',
    '# 格式：路径。存量违规放行；新增文件不在此列时必须满足命名规则。',
    ...violations.map((entry) => entry.path),
    '',
  ].join('\n');
  writeFileSync(baselinePath, content, 'utf8');
  console.log(`已写入 ${baselinePath}（${violations.length} 个存量违规）`);
  process.exit(0);
}

const baseline = new Set();
if (existsSync(baselinePath)) {
  for (const line of readFileSync(baselinePath, 'utf8').split('\n')) {
    if (line.startsWith('#') || line.trim() === '') continue;
    baseline.add(line.trim());
  }
}

const fresh = violations.filter((entry) => !baseline.has(entry.path));

if (!checkOnly) {
  console.log(`命名报告（新增违规 ${fresh.length} 个，存量 ${violations.length} 个）`);
  for (const entry of fresh) {
    console.log(`  新增：${entry.path}  基名 ${entry.stem}，文件内类型 ${entry.types.join(', ')}`);
  }
}

if (checkOnly && fresh.length > 0) {
  for (const entry of fresh) {
    console.error(`命名违规：${entry.path}（基名 ${entry.stem} 不匹配类型 ${entry.types.join(', ')}）`);
  }
  process.exit(1);
}

if (checkOnly) console.log(`命名通过（存量违规 ${baseline.size} 个已登记）`);
process.exit(0);
