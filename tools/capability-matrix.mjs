#!/usr/bin/env node
// 能力矩阵的一致性门禁（ADR-022 决策 1）。
// 唯一事实源是 src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs；
// 本脚本由源码生成 docs/capability-matrix.md，不解析自然语言文档。
// 用法：
//   node tools/capability-matrix.mjs           打印生成的矩阵
//   node tools/capability-matrix.mjs --write   写入 docs/capability-matrix.md
//   node tools/capability-matrix.mjs --check   校验文件与源码一致（不一致 exit 1）
import { readFileSync, writeFileSync, existsSync } from 'node:fs';
import { join } from 'node:path';

const sourcePath = 'src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs';
const targetPath = 'docs/capability-matrix.md';
const checkOnly = process.argv.includes('--check');
const write = process.argv.includes('--write');

// All8 是表内常量：Info | Rgba8。
const constantExpansion = {
  All8: ['Info', 'Rgba8'],
};

function parseEntries(text) {
  const entries = [];
  const rowPattern = /new\(\s*ImageFormat\.(\w+)\s*,\s*([^,]+?)\s*,\s*([^,]+?)\s*,\s*(\d+)\s*\)/g;
  let match;
  while ((match = rowPattern.exec(text)) !== null) {
    const [, format, decodeRaw, encodeRaw, bits] = match;
    if (format === 'Unknown') continue;
    entries.push({
      format,
      decode: expand(decodeRaw, 'DecodeCapability'),
      encode: expand(encodeRaw, 'EncodeCapability'),
      maxBits: Number(bits),
    });
  }
  return entries;
}

function expand(raw, prefix) {
  const bits = [];
  for (const token of raw.split('|')) {
    const name = token.trim();
    if (name.startsWith(prefix + '.')) {
      bits.push(name.slice(prefix.length + 1));
    } else if (constantExpansion[name]) {
      bits.push(...constantExpansion[name]);
    } else if (name !== '') {
      throw new Error(`无法识别的能力表达式: ${name}`);
    }
  }
  return bits;
}

function render(entries) {
  const lines = [];
  lines.push('# 能力矩阵（生成产物）');
  lines.push('');
  lines.push('> 由 `node tools/capability-matrix.mjs --write` 从 `src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs` 生成。');
  lines.push('> 请勿手改；能力变化改代码表后重新生成。`--check` 在 CI 与 `verify.sh` 中校验一致性。');
  lines.push('');
  lines.push('| 格式 | 解码能力 | 编码能力 | 源位深上限 |');
  lines.push('|---|---|---|---:|');
  for (const entry of entries) {
    lines.push(`| ${entry.format} | ${entry.decode.join(', ') || 'None'} | ${entry.encode.join(', ') || 'None'} | ${entry.maxBits} |`);
  }
  lines.push('');
  lines.push('## 能力位含义');
  lines.push('');
  lines.push('| 能力位 | 含义 |');
  lines.push('|---|---|');
  lines.push('| Info | 读头信息 |');
  lines.push('| Rgba8 | 整图 8 位解码（含 16 位布局的兼容升位路径） |');
  lines.push('| Window | 行窗口区域快路径 |');
  lines.push('| Depth16 | 直写 16 位（保留位，本轮无格式声明） |');
  lines.push('| Float32 | 浮点输出域 |');
  lines.push('| Frames | 帧枚举 |');
  lines.push('| Pages | 多页读取 |');
  lines.push('| Metadata | 元数据块 |');
  lines.push('| Orientation | `ApplyOrientation` 生效 |');
  lines.push('| Scale | `ScaleDenom` 生效 |');
  lines.push('| Rgba8（编码） | 从 RGBA8 编码 |');
  lines.push('| Float32（编码） | 从 RGBA float 编码 |');
  lines.push('| Frames（编码） | 多尺寸图标编码 |');
  lines.push('| Tiles（编码） | 平铺编码 |');
  lines.push('| Lossy（编码） | 有损编码 |');
  lines.push('');
  return lines.join('\n');
}

const source = readFileSync(sourcePath, 'utf8');
const entries = parseEntries(source);
if (entries.length === 0) {
  console.error(`未从 ${sourcePath} 解析到任何条目，表结构可能已变更。`);
  process.exit(1);
}

const content = render(entries);

if (write) {
  writeFileSync(targetPath, content, 'utf8');
  console.log(`已写入 ${targetPath}（${entries.length} 个格式）`);
  process.exit(0);
}

if (checkOnly) {
  if (!existsSync(targetPath)) {
    console.error(`缺少 ${targetPath}，先运行 node tools/capability-matrix.mjs --write`);
    process.exit(1);
  }
  const actual = readFileSync(targetPath, 'utf8').replace(/\r\n/g, '\n');
  if (actual !== content) {
    console.error(`${targetPath} 与能力表不一致，重新运行 node tools/capability-matrix.mjs --write`);
    process.exit(1);
  }
  console.log(`能力矩阵一致（${entries.length} 个格式）`);
  process.exit(0);
}

console.log(content);
