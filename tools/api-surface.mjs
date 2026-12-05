#!/usr/bin/env node
// 公开 API 门禁：唯一标准签名、无 Obsolete、无旧重载与兼容命名。
// 精确符号匹配由 Release 构建的 PublicAPI 分析器负责；本脚本拦截已知旧表面与命名回归。
// 用法：node tools/api-surface.mjs --check
import { readFileSync, readdirSync, statSync, writeFileSync, existsSync } from 'node:fs';
import { join, relative } from 'node:path';
import { createHash } from 'node:crypto';

const checkOnly = process.argv.includes('--check');
const writeBaseline = process.argv.includes('--write-baseline');
const baselinePath = 'tools/api-surface-baseline.json';
// Shipped 与 Unshipped 都要读：发布前把全部 API 迁到 Shipped（任务 O-26），
// 之后新增 API 又落在 Unshipped。只读其中一个会在迁移后误报缺符号。
// G-3：三个公开程序集都要进基线。入口包之外的 Imaging 也暴露公开面，
// 只读两份契约会给「改 Imaging 签名不触发门禁」留后门。
const apiFiles = [
    ['src/ImgCs/PublicAPI.Shipped.txt', 'src/ImgCs/PublicAPI.Unshipped.txt'],
    ['src/ImgCs.Abstractions/PublicAPI.Shipped.txt', 'src/ImgCs.Abstractions/PublicAPI.Unshipped.txt'],
    ['src/ImgCs.Imaging/PublicAPI.Shipped.txt', 'src/ImgCs.Imaging/PublicAPI.Unshipped.txt'],
];
const required = [
  'static ImgCs.ImageCodec.DetectFormat(',
  'static ImgCs.ImageCodec.GetMaxEncodedSize(int width, int height, ImgCs.ImageFormat format) -> int',
  'static ImgCs.ImageCodec.GetMaxEncodedSizeFloat(int width, int height, ImgCs.ImageFormat format) -> int',
  'static ImgCs.ImageCodec.TryReadInfo(',
  'static ImgCs.ImageCodec.TryDecodeInto(',
  'static ImgCs.ImageCodec.TryDecode(',
  'static ImgCs.ImageCodec.TryDecodeFloat(',
  'static ImgCs.ImageCodec.TryDecodeFloatInto(',
  'static ImgCs.ImageCodec.TryEncodeFloat(System.ReadOnlySpan<float> rgba, int width, int height, int sourceStride, in ImgCs.TiffFloatEncodeOptions options',
  'static ImgCs.ImageCodec.TryEncodeFloat(System.ReadOnlySpan<float> rgba, int width, int height, int sourceStride, in ImgCs.ExrEncodeOptions options',
  'static ImgCs.ImageCodec.TryDecodeStream(',
  ...['Jpeg', 'Png', 'Gif', 'Bmp', 'Tiff', 'Tga', 'Pbm', 'Qoi', 'Webp'].map((format) => `static ImgCs.ImageCodec.TryEncode${format}(`),
];
const forbidden = [
  'SupportedFormatCount',
  'IsDecodeSupported',
  'IsEncodeSupported',
  'GetDefaultOptions',
  'DecodeLimits',
  'DecodeContext',
  'ImgCs.ImageLimits',
  'ImgCs.EncodeOptions',
  'ImgCs.QoiEncodeOptions',
  'ImgCs.WebpEncodeOptions',
  'RestartInterval',
  'DeflateLevel',
  '.Effort',
  'static ImgCs.ImageCodec.TryEncode(',
  // ADR-021：浮点入口统一为 Float 后缀，Stream 编码入口删除。
  'static ImgCs.ImageCodec.TryDecodeExr(',
  'static ImgCs.ImageCodec.TryDecodeExrInto(',
  'static ImgCs.ImageCodec.TryEncodeExr(',
  'static ImgCs.ImageCodec.TryDecodeTiffFloat(',
  'static ImgCs.ImageCodec.TryEncodeTiffFloat(',
  'static ImgCs.ImageCodec.GetMaxEncodedSizeTiffFloat(',
  'static ImgCs.ImageCodec.TryEncodeStream(',
];

// 2026-12-02：System.IO.Stream 曾由 ADR-007 决策二列为放弃项，故此前在 forbidden 中。
// ADR-019 重新引入解码侧流式入口（TryDecodeStream），禁令随之解除；
// ADR-021 删除编码侧 TryEncodeStream。既有的 span 入口不得改成收 Stream。
const forbiddenStreamOnSpanEntries = [
  'static ImgCs.ImageCodec.TryDecode(System.IO.Stream',
  'static ImgCs.ImageCodec.TryDecodeInto(System.IO.Stream',
  'static ImgCs.ImageCodec.TryReadInfo(System.IO.Stream',
];

const codecEntryFiles = new Set([
  'src/ImgCs.Codecs.Bmp/BmpCodec.cs',
  'src/ImgCs.Codecs.Gif/GifCodec.cs',
  'src/ImgCs.Codecs.Jpeg/JpegDecoder.cs',
  'src/ImgCs.Codecs.Jpeg/JpegEncoder.cs',
  'src/ImgCs.Codecs.Pbm/PbmCodec.cs',
  'src/ImgCs.Codecs.Png/PngEncoder.cs',
  'src/ImgCs.Codecs.Qoi/QoiCodec.cs',
  'src/ImgCs.Codecs.Tga/TgaCodec.cs',
  'src/ImgCs.Codecs.Tiff/TiffCodec.cs',
  'src/ImgCs.Codecs.Webp/WebpCodec.cs',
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

const violations = [];
const readApi = (files) => files.map((file) => readFileSync(file, 'utf8')).join('\n');
const facadeApi = readApi(apiFiles[0]);
const abstractionsApi = readApi(apiFiles[1]);
const imagingApi = readApi(apiFiles[2]);
for (const symbol of required) {
  if (!facadeApi.includes(symbol)) violations.push(`PublicAPI 缺少标准符号：${symbol}`);
}
for (const symbol of forbidden) {
  if (facadeApi.includes(symbol) || abstractionsApi.includes(symbol) || imagingApi.includes(symbol)) {
    violations.push(`PublicAPI 含已删除符号：${symbol}`);
  }
}
for (const symbol of forbiddenStreamOnSpanEntries) {
  if (facadeApi.includes(symbol)) violations.push(`span 入口不得改成收 Stream：${symbol}`);
}
for (const file of walk('src')) {
  const source = readFileSync(file, 'utf8');
  const displayPath = relative(process.cwd(), file).split(/[\\/]/).join('/');
  const lines = source.split(/\r?\n/);
  lines.forEach((line, index) => {
    if (/\[Obsolete(?:\s|\()/.test(line)) violations.push(`${displayPath}:${index + 1}: 公开 API 不得标记 Obsolete`);
    if (/\bpublic\s+[^;=]*\b(?:Legacy|Compatibility)[A-Za-z0-9_]*\b/.test(line)) {
      violations.push(`${displayPath}:${index + 1}: 公开 API 不得使用兼容命名`);
    }
    if (/\b(?:class|struct)\s+ImageLimits\b/.test(line)) violations.push(`${displayPath}:${index + 1}: ImageLimits 类型已内联，不得恢复`);
  });
  if (codecEntryFiles.has(displayPath)) {
    const oldEntry = /\bstatic\s+bool\s+TryEncode\s*\(\s*ReadOnlySpan\s*<\s*byte\s*>/.exec(source);
    if (oldEntry) {
      const line = source.slice(0, oldEntry.index).split(/\r?\n/).length;
      violations.push(`${displayPath}:${line}: Codec 不得保留标量参数编码入口`);
    }
  }
}

// 整表哈希基线：删任一 Shipped 行即红（G-3）。合法 API 变更必须显式跑
// --write-baseline 并提交基线，形成审计 trail。
const apiHash = (text) => createHash('sha256').update(text.replace(/\r\n/g, '\n').trimEnd()).digest('hex');
const hashes = {
  facade: apiHash(facadeApi),
  abstractions: apiHash(abstractionsApi),
  imaging: apiHash(imagingApi),
};

if (writeBaseline) {
  if (violations.length > 0) {
    console.error('api-surface: 存在违规，拒绝写基线');
    for (const violation of violations) console.error(`  ${violation}`);
    process.exit(1);
  }

  writeFileSync(baselinePath, `${JSON.stringify({ _readme: '公开 API 整表哈希基线（G-3）。改 API 必须重新生成并单独提交。', ...hashes }, null, 1)}
`, 'utf8');
  console.error(`api-surface: 已写入 ${baselinePath}`);
  process.exit(0);
}

if (!existsSync(baselinePath)) {
  violations.push(`缺少 ${baselinePath}，先运行 node tools/api-surface.mjs --write-baseline`);
} else {
  const baseline = JSON.parse(readFileSync(baselinePath, 'utf8'));
  for (const [assembly, hash] of Object.entries(hashes)) {
    if (baseline[assembly] !== hash) {
      violations.push(`PublicAPI 表已变更（${assembly}）：删行或改符号都会触发；合法变更请跑 --write-baseline 并提交基线`);
    }
  }
}

if (violations.length > 0) {
  console.error('api-surface: FAIL');
  for (const violation of violations) console.error(`  ${violation}`);
  process.exit(1);
}
console.error(`api-surface: PASS（${checkOnly ? '--check' : '默认'}，三程序集标准 API 完整、无旧表面、整表哈希一致）`);
