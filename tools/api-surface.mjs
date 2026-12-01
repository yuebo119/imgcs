#!/usr/bin/env node
// 公开 API 门禁：唯一标准签名、无 Obsolete、无旧重载与兼容命名。
// 精确符号匹配由 Release 构建的 PublicAPI 分析器负责；本脚本拦截已知旧表面与命名回归。
// 用法：node tools/api-surface.mjs --check
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';

const checkOnly = process.argv.includes('--check');
const apiFiles = ['src/ImgCs/PublicAPI.Unshipped.txt', 'src/ImgCs.Abstractions/PublicAPI.Unshipped.txt'];
const required = [
  'static ImgCs.ImageCodec.DetectFormat(',
  'static ImgCs.ImageCodec.GetMaxEncodedSize(int width, int height, ImgCs.ImageFormat format) -> int',
  'static ImgCs.ImageCodec.TryReadInfo(',
  'static ImgCs.ImageCodec.TryDecodeInto(',
  'static ImgCs.ImageCodec.TryDecode(',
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
  'System.IO.Stream',
  'RestartInterval',
  'CompressionLevel',
  'DeflateLevel',
  '.Effort',
  'static ImgCs.ImageCodec.TryEncode(',
];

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
const facadeApi = readFileSync(apiFiles[0], 'utf8');
const abstractionsApi = readFileSync(apiFiles[1], 'utf8');
for (const symbol of required) {
  if (!facadeApi.includes(symbol)) violations.push(`PublicAPI 缺少标准符号：${symbol}`);
}
for (const symbol of forbidden) {
  if (facadeApi.includes(symbol) || abstractionsApi.includes(symbol)) violations.push(`PublicAPI 含已删除符号：${symbol}`);
}
for (const file of walk('src')) {
  const lines = readFileSync(file, 'utf8').split(/\r?\n/);
  lines.forEach((line, index) => {
    if (/\[Obsolete(?:\s|\()/.test(line)) violations.push(`${relative(process.cwd(), file)}:${index + 1}: 公开 API 不得标记 Obsolete`);
    if (/\bpublic\s+[^;=]*\b(?:Legacy|Compatibility)[A-Za-z0-9_]*\b/.test(line)) {
      violations.push(`${relative(process.cwd(), file)}:${index + 1}: 公开 API 不得使用兼容命名`);
    }
    if (/\bpublic\s+static\s+class\s+ImageLimits\b/.test(line)) violations.push(`${relative(process.cwd(), file)}:${index + 1}: ImageLimits 不得公开`);
  });
}

if (violations.length > 0) {
  console.error('api-surface: FAIL');
  for (const violation of violations) console.error(`  ${violation}`);
  process.exit(1);
}
console.error(`api-surface: PASS（${checkOnly ? '--check' : '默认'}，标准 API 完整且无旧表面）`);
