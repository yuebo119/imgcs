#!/usr/bin/env node
// 架构不变量门禁（2026-12-02，批 2 加固 2026-12-06）。
// 补齐 format / kernel / diagnostic / api 四类门禁之外的空缺：查「架构形态」本身是否退化。
// 用法：
//   node tools/arch-invariants.mjs              报告模式
//   node tools/arch-invariants.mjs --write-baseline  生成基线（只许收紧，见下）
//   node tools/arch-invariants.mjs --check      门禁模式（违规 exit 1）
//
// 基线只许收敛（G-6）：写基线前与旧基线比较，删字段、改字段类型、改入口签名一律拒绝写入；
// 新增字段允许（字段只增不改）。要改类型必须手工编辑基线并在提交信息里带 api-baseline: 前缀。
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

/**
 * 从方法名后的 '(' 起做括号配对，返回参数串（G-2）。
 * 原实现用 [^)]* 会在 default(DecodeOptions) 的 ')' 处截断：参数列表被误判为更短，
 * 多参数方法因此漏过上限检查。这里按嵌套深度扫描并跳过字符串字面量。
 */
function extractArguments(text, openIndex) {
  let depth = 0;
  let quote = null;
  for (let i = openIndex; i < text.length; i++) {
    const ch = text[i];
    if (quote !== null) {
      if (ch === '\\') { i++; continue; }
      if (ch === quote) quote = null;
      continue;
    }
    if (ch === '"' || ch === "'") { quote = ch; continue; }
    if (ch === '(') depth++;
    else if (ch === ')') {
      depth--;
      if (depth === 0) return text.slice(openIndex + 1, i);
    }
  }
  return null;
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

// 检查 2：门面公开方法参数上限（G-2：括号配对扫描，不被 default(...) 截断）
// 上限 9：编码入口的既定形态是 rgba/width/height/stride/options/destination/
// bytesWritten/error/sourceFormat 九项（S-1 的源布局参数不放选项里，见 ADR-027）。
function checkFacadeParams(limit = 9) {
  const problems = [];
  const dir = join(srcRoot, 'ImgCs');
  for (const path of walk(dir)) {
    const text = readFileSync(path, 'utf8');
    const pattern = /public\s+static\s+[A-Za-z0-9_<>\[\], .?]+\s+([A-Za-z_]\w*)\s*\(/g;
    let match;
    while ((match = pattern.exec(text)) !== null) {
      const openIndex = match.index + match[0].length - 1;
      const args = extractArguments(text, openIndex);
      if (args === null) continue;
      const count = splitParams(args).length;
      if (count > limit) {
        const line = text.slice(0, match.index).split(/\r?\n/).length;
        problems.push(`${path.replace(/\\/g, '/')}:${line}：${match[1]} 有 ${count} 个参数（上限 ${limit}）`);
      }
    }
  }
  return problems;
}

/** 读取请求结构的字段名 → 声明类型（G-8）。只取指定 struct 到下一个 struct 之间的块。 */
function readRequestFields(path, structName, nextStructName) {
  const text = readFileSync(path, 'utf8');
  const start = text.indexOf(`struct ${structName}`);
  const end = text.indexOf(`struct ${nextStructName}`);
  const block = start >= 0 && end > start ? text.slice(start, end) : text;
  const fields = {};
  const pattern = /public\s+readonly\s+([A-Za-z0-9_<>\[\], .?]+?)\s+([A-Za-z_]\w*)\s*;/g;
  let match;
  while ((match = pattern.exec(block)) !== null) {
    fields[match[2]] = match[1].replace(/\s+/g, ' ').trim();
  }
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

// 检查 5：依赖方向（ADR-027 不变量 1）。按 csproj 的 ProjectReference 判定。
function checkDependencyDirections() {
  const problems = [];
  const readRefs = (path) => {
    const text = readFileSync(path, 'utf8');
    return [...text.matchAll(/ProjectReference\s+Include="[^"]*?([A-Za-z0-9_.]+)\.csproj"/g)].map((m) => m[1]);
  };
  const allow = (path, allowed, label) => {
    for (const ref of readRefs(path)) {
      if (!allowed.includes(ref)) problems.push(`${label} 非法引用：${ref}`);
    }
  };

  allow('src/ImgCs.Abstractions/ImgCs.Abstractions.csproj', [], 'Abstractions');
  allow('src/ImgCs.Core/ImgCs.Core.csproj', ['ImgCs.Abstractions'], 'Core');
  allow('src/ImgCs.Imaging/ImgCs.Imaging.csproj', ['ImgCs.Abstractions'], 'Imaging');
  const codecs = codecProjects().map((name) => `src/${name}/${name}.csproj`);
  for (const path of codecs) allow(path, ['ImgCs.Core', 'ImgCs.Abstractions'], path);
  const facadeAllowed = ['ImgCs.Core', 'ImgCs.Abstractions', ...codecProjects()];
  allow('src/ImgCs/ImgCs.csproj', facadeAllowed, '门面');
  return problems;
}

// 检查 6：编码入口与上界入口成对（ADR-027 不变量 3）。
function checkEncodeBoundPairs() {
  const api = ['src/ImgCs/PublicAPI.Shipped.txt', 'src/ImgCs/PublicAPI.Unshipped.txt']
    .filter((file) => existsSync(file))
    .map((file) => readFileSync(file, 'utf8'))
    .join('\n');
  const problems = [];
  const hasByteBound = api.includes('static ImgCs.ImageCodec.GetMaxEncodedSize(int width, int height, ImgCs.ImageFormat format) -> int');
  const hasFloatBound = api.includes('static ImgCs.ImageCodec.GetMaxEncodedSizeFloat(int width, int height, ImgCs.ImageFormat format) -> int');
  const byteEncoders = [...api.matchAll(/static ImgCs\.ImageCodec\.(TryEncode\w*)\(System\.ReadOnlySpan<byte>/g)].map((m) => m[1]);
  const floatEncoders = [...api.matchAll(/static ImgCs\.ImageCodec\.(TryEncode\w*)\(System\.ReadOnlySpan<float>/g)].map((m) => m[1]);
  if (byteEncoders.length > 0 && !hasByteBound) problems.push('存在字节域编码入口但缺少 GetMaxEncodedSize 上界入口');
  if (floatEncoders.length > 0 && !hasFloatBound) problems.push('存在浮点编码入口但缺少 GetMaxEncodedSizeFloat 上界入口');
  return { problems, byteEncoders, floatEncoders };
}

// 检查 7：门面公开方法集合（ADR-027 不变量 4）。增删方法必须显式更新基线。
function readFacadeMethods() {
  const api = ['src/ImgCs/PublicAPI.Shipped.txt', 'src/ImgCs/PublicAPI.Unshipped.txt']
    .filter((file) => existsSync(file))
    .map((file) => readFileSync(file, 'utf8'))
    .join('\n');
  return [...new Set([...api.matchAll(/static ImgCs\.ImageCodec\.(\w+)\(/g)].map((m) => m[1]))].sort();
}

// 检查 9：选项校验三层（F-4，B-2 逐属性化）
// 判据：每个含 init 的公开属性，块内必须有校验标记；bool/byte 全值域合法或白名单例外。
// 文件级检查曾放过 PixelFormat 的缺校验：只要文件里出现过任意一次 throw 就绿（2026-12-06 审计 B-2）。
const optionFiles = [
  'src/ImgCs.Abstractions/DecodeOptions.cs',
  'src/ImgCs.Abstractions/EncodeOptions.cs',
  'src/ImgCs.Imaging/ImagingTypes.cs',
  'src/ImgCs.Imaging/ImagingFilterTypes.cs',
  'src/ImgCs.Imaging/TransformOptions.cs',
  'src/ImgCs.Imaging/QuantizeTypes.cs',
];

// 白名单：每条都必须写明为什么 init 无法或不应校验。
const guardExemptProperties = new Map([
  ['PixelFormat', '前向兼容：未定义值由入口返回 UnsupportedFeature（architecture §12 例外）'],
  ['HotspotX', '跨字段约束：依赖图像宽高，入口校验'],
  ['HotspotY', '跨字段约束：依赖图像宽高，入口校验'],
  ['M11', '跨字段约束：有限性与行列式，入口校验'],
  ['M12', '跨字段约束：有限性与行列式，入口校验'],
  ['M21', '跨字段约束：有限性与行列式，入口校验'],
  ['M22', '跨字段约束：有限性与行列式，入口校验'],
  ['OffsetX', '跨字段约束：有限性与行列式，入口校验'],
  ['OffsetY', '跨字段约束：有限性与行列式，入口校验'],
]);

/** 从 openIndex 的 '{' 起做括号配对，返回块内文本。 */
function extractBraces(text, openIndex) {
  let depth = 0;
  for (let i = openIndex; i < text.length; i++) {
    const ch = text[i];
    if (ch === '{') depth++;
    else if (ch === '}') {
      depth--;
      if (depth === 0) return text.slice(openIndex + 1, i);
    }
  }
  return null;
}

function checkOptionGuards() {
  const markers = ['OptionGuard.', 'OptionRange.', 'ArgumentOutOfRangeException'];
  const problems = [];
  for (const path of optionFiles) {
    const text = readFileSync(path, 'utf8');
    const pattern = /public\s+(?!readonly\b|struct\b|class\b|enum\b|record\b|interface\b|static\b)([A-Za-z0-9_<>\[\], .?]+?)\s+([A-Za-z_]\w*)\s*\{/g;
    let match;
    while ((match = pattern.exec(text)) !== null) {
      const type = match[1].trim();
      const name = match[2];
      const body = extractBraces(text, match.index + match[0].length - 1);
      if (body === null || !body.includes('init')) continue;
      if (name === 'get' || name === 'init') continue;
      if (type === 'bool' || type === 'byte') continue;
      if (guardExemptProperties.has(name)) continue;
      if (!markers.some((marker) => body.includes(marker))) {
        problems.push(`${path}: ${name} 的 init 缺少值域校验（ADR-027 三层规则；确需豁免请登记白名单与理由）`);
      }
    }
  }

  return problems;
}

// 检查 8：AOT 探针覆盖全部门面方法（G-5）。缺任一方法即判红。
function checkAotCoverage() {
  const api = ['src/ImgCs/PublicAPI.Shipped.txt', 'src/ImgCs/PublicAPI.Unshipped.txt']
    .filter((file) => existsSync(file))
    .map((file) => readFileSync(file, 'utf8'))
    .join('\n');
  const methods = [...new Set([...api.matchAll(/static ImgCs\.ImageCodec\.(\w+)\(/g)].map((m) => m[1]))].sort();
  const probe = readFileSync('tools/aot-probe/ImgCs.AotProbe/Program.cs', 'utf8');
  const missing = methods.filter((name) => !probe.includes(`ImageCodec.${name}(`));
  return { methods, missing };
}

const entries = checkCodecEntries();
const facadeProblems = checkFacadeParams();
const decodeRequestFields = readRequestFields('src/ImgCs.Core/DecodeRequest.cs', 'DecodeRequest', 'DecodeResult');
const encodeRequestFields = readRequestFields('src/ImgCs.Core/EncodeRequest.cs', 'EncodeRequest<TConfig>', 'EncodeResult');
const capability = checkCapabilityCoverage();
const dependencyProblems = [...checkDependencyDirections(), ...checkOptionGuards()];
const encodePairs = checkEncodeBoundPairs();
const facadeMethods = readFacadeMethods();
const aot = checkAotCoverage();

/** 旧基线的字段表：兼容两种格式（数组 = 无类型旧格式；对象 = name → type）。 */
function normalizeFieldMap(value) {
  if (Array.isArray(value)) return Object.fromEntries(value.map((name) => [name, null]));
  return value ?? {};
}

/** G-6：写基线前拒绝放宽。返回违规列表（非空即不写）。 */
function baselineRelaxations(previous, next) {
  const problems = [];
  if (!previous) return problems;
  if (previous.codecEntrySignature && previous.codecEntrySignature !== next.codecEntrySignature) {
    problems.push(`入口签名变更：旧 (${previous.codecEntrySignature}) → 新 (${next.codecEntrySignature})`);
  }
  for (const key of ['decodeRequestFields', 'encodeRequestFields']) {
    const oldFields = normalizeFieldMap(previous[key]);
    const newFields = next[key] ?? {};
    for (const [name, type] of Object.entries(oldFields)) {
      if (!(name in newFields)) problems.push(`${key} 字段被删除或改名：${name}`);
      else if (type !== null && newFields[name] !== type) {
        problems.push(`${key} 字段类型变更：${name}（${type} → ${newFields[name]}）`);
      }
    }
  }
  return problems;
}

if (writeBaseline) {
  const previous = existsSync(baselinePath) ? JSON.parse(readFileSync(baselinePath, 'utf8')) : null;
  const next = {
    _readme: '架构不变量基线（2026-12-02，批 2 加固）。字段只增不改：删除、改名或改类型即判违规；写基线自身也拒绝放宽。',
    codecEntrySignature: entries.canonical,
    decodeRequestFields,
    encodeRequestFields,
    facadeMethods,
  };
  const relaxations = baselineRelaxations(previous, next);
  if (relaxations.length > 0) {
    console.error('基线写入被拒绝（只许收紧，G-6）：');
    for (const relaxation of relaxations) console.error(`  ${relaxation}`);
    process.exit(1);
  }

  writeFileSync(baselinePath, `${JSON.stringify(next, null, 1)}\n`, 'utf8');
  console.log(`已写入 ${baselinePath}（入口签名 1 种、DecodeRequest 字段 ${Object.keys(decodeRequestFields).length} 个、EncodeRequest 字段 ${Object.keys(encodeRequestFields).length} 个）`);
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
if (aot.missing.length > 0) {
  problems.push(`AOT 探针未覆盖门面方法：${aot.missing.join(', ')}`);
}
if (entries.canonical !== baseline.codecEntrySignature) {
  problems.push(`入口签名已变更：基线 (${baseline.codecEntrySignature})，当前 (${entries.canonical ?? '多种或不一致'})`);
}
problems.push(...dependencyProblems, ...encodePairs.problems);
const baselineFacade = new Set(baseline.facadeMethods ?? []);
for (const method of baselineFacade) {
  if (!facadeMethods.includes(method)) problems.push(`门面方法被删除或改名：${method}（基线集合只增不减）`);
}
for (const method of facadeMethods) {
  if (!baselineFacade.has(method)) problems.push(`门面方法新增：${method}（更新基线并单独提交）`);
}

const baselineDecode = normalizeFieldMap(baseline.decodeRequestFields);
const baselineEncode = normalizeFieldMap(baseline.encodeRequestFields);
for (const [name, type] of Object.entries(baselineDecode)) {
  if (!(name in decodeRequestFields)) problems.push(`DecodeRequest 字段被删除或改名：${name}（字段只增不改）`);
  else if (type !== null && decodeRequestFields[name] !== type) {
    problems.push(`DecodeRequest 字段类型变更：${name}（${type} → ${decodeRequestFields[name]}）`);
  }
}
for (const [name, type] of Object.entries(baselineEncode)) {
  if (!(name in encodeRequestFields)) problems.push(`EncodeRequest 字段被删除或改名：${name}（字段只增不改）`);
  else if (type !== null && encodeRequestFields[name] !== type) {
    problems.push(`EncodeRequest 字段类型变更：${name}（${type} → ${encodeRequestFields[name]}）`);
  }
}
const addedDecode = Object.keys(decodeRequestFields).filter((name) => !(name in baselineDecode));
const addedEncode = Object.keys(encodeRequestFields).filter((name) => !(name in baselineEncode));

if (!checkOnly) {
  console.log('架构不变量报告');
  console.log(`  codec 入口签名：${entries.canonical ?? '不一致'}（${entries.signatures.size} 种）`);
  console.log(`  DecodeRequest 字段：${Object.keys(decodeRequestFields).length} 个（新增 ${addedDecode.length}：${addedDecode.join(', ') || '无'}）`);
  console.log(`  EncodeRequest 字段：${Object.keys(encodeRequestFields).length} 个（新增 ${addedEncode.length}：${addedEncode.join(', ') || '无'}）`);
  console.log(`  能力表覆盖：${capability.tableFormats.length} / ${capability.enumFormats.length} 格式`);
  console.log(`  编码入口成对：${encodePairs.byteEncoders.length} 字节 + ${encodePairs.floatEncoders.length} 浮点`);
  console.log(`  门面方法集合：${facadeMethods.length} 个`);
  console.log(`  AOT 探针覆盖：${aot.methods.length - aot.missing.length} / ${aot.methods.length} 门面方法`);
  console.log(`  违规：${problems.length}`);
}

if (checkOnly && problems.length > 0) {
  for (const problem of problems) console.error(`架构不变量违规：${problem}`);
  process.exit(1);
}

if (checkOnly) {
  console.log(`架构不变量通过（入口签名 1 种、门面参数上限 9、依赖方向与入口成对、门面方法 ${facadeMethods.length} 个、DecodeRequest 字段 ${Object.keys(decodeRequestFields).length} 个、EncodeRequest 字段 ${Object.keys(encodeRequestFields).length} 个、AOT 覆盖 ${aot.methods.length}/${aot.methods.length}、能力表 ${capability.tableFormats.length} 格式）`);
}
process.exit(0);
