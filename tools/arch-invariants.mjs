#!/usr/bin/env node
// 架构不变量门禁（2026-12-02）。
// 补齐 format / kernel / diagnostic / api 四类门禁之外的空缺：查「架构形态」本身是否退化。
// 用法：
//   node tools/arch-invariants.mjs              报告模式
//   node tools/arch-invariants.mjs --write-baseline  生成基线
//   node tools/arch-invariants.mjs --check      门禁模式（违规 exit 1）
import { readFileSync, readdirSync, statSync, writeFileSync, existsSync } from 'node:fs';
import { join } from 'node:path';

const srcRoot = 'src';
const baselinePath = 'tools/arch-invariants-baseline.json';
const checkOnly = process.argv.includes('--check');
const writeBaseline = process.argv.includes('--write-baseline');

// 容器格式（图标）不实现通用 RGBA8 解码入口，走门面 TryDecodeIcon。白名单必须带理由。
const codecEntryExempt = new Map([
  ['ImgCs.Codecs.Icon', '容器格式：多尺寸条目由门面 TryDecodeIcon 分派，无单一 RGBA8 入口'],
]);

function* walk(dir) {
  for (const name of readdirSync(dir)) {
    if (name === 'bin' || name === 'obj') continue;
    const path = join(dir, name);
    const stat = statSync(path);
    if (stat.isDirectory()) yield* walk(path);
    else if (name.endsWith('.cs')) yield path;
  }
}

function codecProjects() {
  return readdirSync(srcRoot)
    .filter((name) => name.startsWith('ImgCs.Codecs.'))
    .filter((name) => statSync(join(srcRoot, name)).isDirectory());
}

/** 按顶层逗号切分参数串，跳过泛型尖括号与嵌套括号内部。 */
function splitParams(text) {
  const parts = [];
  let depth = 0;
  let start = 0;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (ch === '<' || ch === '(' || ch === '[') depth++;
    else if (ch === '>' || ch === ')' || ch === ']') depth--;
    else if (ch === ',' && depth === 0) {
      parts.push(text.slice(start, i).trim());
      start = i + 1;
    }
  }
  const tail = text.slice(start).trim();
  if (tail.length > 0) parts.push(tail);
  return parts.filter((part) => part.length > 0);
}

function normalizeSignature(params) {
  return params.map((p) => p.replace(/\s+/g, ' ').trim()).join(', ');
}

// 检查 1：codec 解码入口签名一致（只认 in DecodeRequest 的入口，内部解码器方法不参与）
function checkCodecEntries() {
  const problems = [];
  const signatures = new Map();
  for (const project of codecProjects()) {
    const dir = join(srcRoot, project);
    let found = 0;
    for (const path of walk(dir)) {
      const text = readFileSync(path, 'utf8');
      const pattern = /static\s+bool\s+TryDecode\s*\(\s*(in\s+DecodeRequest[^)]*)\)/g;
      let match;
      while ((match = pattern.exec(text)) !== null) {
        const signature = normalizeSignature(splitParams(match[1]));
        found++;
        if (!signatures.has(signature)) signatures.set(signature, []);
        signatures.get(signature).push(`${path.replace(/\\/g, '/')}`);
      }
    }
    if (found === 0 && !codecEntryExempt.has(project)) {
      problems.push(`${project}：未找到 TryDecode(in DecodeRequest, out DecodeResult) 入口`);
    }
  }
  if (signatures.size > 1) {
    for (const [signature, files] of signatures) {
      problems.push(`入口签名不一致：(${signature}) 出现于 ${files.join(', ')}`);
    }
  }
  const canonical = signatures.size === 1 ? [...signatures.keys()][0] : null;
  return { problems, canonical, signatures };
}

// 检查 2：门面公开方法参数上限
function checkFacadeParams(limit = 8) {
  const problems = [];
  const dir = join(srcRoot, 'ImgCs');
  for (const path of walk(dir)) {
    const text = readFileSync(path, 'utf8');
    const pattern = /public\s+static\s+[A-Za-z0-9_<>\[\], .?]+\s+([A-Za-z_]\w*)\s*\(([^)]*)\)/g;
    let match;
    while ((match = pattern.exec(text)) !== null) {
      const count = splitParams(match[2]).length;
      if (count > limit) {
        problems.push(`${path.replace(/\\/g, '/')}：${match[1]} 有 ${count} 个参数（上限 ${limit}）`);
      }
    }
  }
  return problems;
}

// 检查 3：DecodeRequest 字段集合（只增不改）。只取 DecodeRequest 结构体内的字段。
function readDecodeRequestFields() {
  const path = 'src/ImgCs.Core/DecodeRequest.cs';
  const text = readFileSync(path, 'utf8');
  const start = text.indexOf('struct DecodeRequest');
  const end = text.indexOf('struct DecodeResult');
  const block = start >= 0 && end > start ? text.slice(start, end) : text;
  const fields = [];
  const pattern = /public\s+readonly\s+[A-Za-z0-9_<>\[\], .?]+\s+([A-Za-z_]\w*)\s*;/g;
  let match;
  while ((match = pattern.exec(block)) !== null) fields.push(match[1]);
  return fields;
}

// 检查 4：能力表条目数与格式数
function checkCapabilityCoverage() {
  const tableText = readFileSync('src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs', 'utf8');
  const tableFormats = [...tableText.matchAll(/new\(ImageFormat\.(\w+)/g)]
    .map((m) => m[1])
    .filter((name) => name !== 'Unknown');
  const enumText = readFileSync('src/ImgCs.Abstractions/ImageFormat.cs', 'utf8');
  const enumFormats = [...enumText.matchAll(/^\s*([A-Za-z_]\w*)\s*=\s*\d+/gm)]
    .map((m) => m[1])
    .filter((name) => name !== 'Unknown');
  const problems = [];
  const missing = enumFormats.filter((name) => !tableFormats.includes(name));
  const extra = tableFormats.filter((name) => !enumFormats.includes(name));
  if (missing.length > 0) problems.push(`能力表缺少格式：${missing.join(', ')}`);
  if (extra.length > 0) problems.push(`能力表含未定义格式：${extra.join(', ')}`);
  return { problems, tableFormats, enumFormats };
}

const entries = checkCodecEntries();
const facadeProblems = checkFacadeParams();
const requestFields = readDecodeRequestFields();
const capability = checkCapabilityCoverage();

if (writeBaseline) {
  const baseline = {
    _readme: '架构不变量基线（2026-12-02）。字段只增不改：删除或改名即判违规。',
    codecEntrySignature: entries.canonical,
    decodeRequestFields: requestFields,
  };
  writeFileSync(baselinePath, `${JSON.stringify(baseline, null, 1)}\n`, 'utf8');
  console.log(`已写入 ${baselinePath}（入口签名 1 种、DecodeRequest 字段 ${requestFields.length} 个）`);
  process.exit(0);
}

const baseline = existsSync(baselinePath)
  ? JSON.parse(readFileSync(baselinePath, 'utf8'))
  : null;
if (!baseline) {
  console.error(`缺少 ${baselinePath}，先运行 node tools/arch-invariants.mjs --write-baseline`);
  process.exit(1);
}

const problems = [...entries.problems, ...facadeProblems, ...capability.problems];
if (entries.canonical !== baseline.codecEntrySignature) {
  problems.push(`入口签名已变更：基线 (${baseline.codecEntrySignature})，当前 (${entries.canonical ?? '多种或不一致'})`);
}
for (const field of baseline.decodeRequestFields) {
  if (!requestFields.includes(field)) {
    problems.push(`DecodeRequest 字段被删除或改名：${field}（字段只增不改）`);
  }
}
const addedFields = requestFields.filter((field) => !baseline.decodeRequestFields.includes(field));

if (!checkOnly) {
  console.log('架构不变量报告');
  console.log(`  codec 入口签名：${entries.canonical ?? '不一致'}（${entries.signatures.size} 种）`);
  console.log(`  DecodeRequest 字段：${requestFields.length} 个（新增 ${addedFields.length}：${addedFields.join(', ') || '无'}）`);
  console.log(`  能力表覆盖：${capability.tableFormats.length} / ${capability.enumFormats.length} 格式`);
  console.log(`  违规：${problems.length}`);
}

if (checkOnly && problems.length > 0) {
  for (const problem of problems) console.error(`架构不变量违规：${problem}`);
  process.exit(1);
}

if (checkOnly) {
  console.log(`架构不变量通过（入口签名 1 种、门面参数上限 8、DecodeRequest 字段 ${requestFields.length} 个、能力表 ${capability.tableFormats.length} 格式）`);
}
process.exit(0);
