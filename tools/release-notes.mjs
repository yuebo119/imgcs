#!/usr/bin/env node
// 发布说明提取：从 CHANGELOG.md 取指定版本的节，供 GitHub Release body 使用。
// 本地预览与 CI 走同一实现，避免两套提取逻辑漂移。
//
// 用法：
//   node tools/release-notes.mjs --version 0.1.0 --check              仅校验节存在且非空
//   node tools/release-notes.mjs --version 0.1.0 --write body.md      写出正文
// 版本匹配忽略 v 前缀：标题 `## v0.1.0（2026-12-06）` 与 `--version 0.1.0` 等价。
import { readFileSync, writeFileSync } from 'node:fs';

const args = process.argv.slice(2);
function arg(name, fallback) {
    const index = args.indexOf(name);
    return index >= 0 ? args[index + 1] : fallback;
}

const version = (arg('--version') || '').replace(/^v/, '');
const output = arg('--write');
const check = args.includes('--check');
if (!version) {
    console.error('用法：node tools/release-notes.mjs --version X.Y.Z [--write <path>] [--check]');
    process.exit(2);
}
if (!check && !output) {
    console.error('至少指定 --check 或 --write <path>');
    process.exit(2);
}

const lines = readFileSync('CHANGELOG.md', 'utf8').split(/\r?\n/);
const escaped = version.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const heading = new RegExp(`^##\\s+v?${escaped}(?:\\s|$|（|\\()`);
const start = lines.findIndex((line) => heading.test(line));
if (start < 0) {
    console.error(`CHANGELOG.md 未找到版本 ${version} 的节（期望标题形如 "## v${version}"）`);
    process.exit(1);
}

let end = start + 1;
while (end < lines.length && !/^##\s/.test(lines[end])) {
    end++;
}

const body = lines.slice(start + 1, end).join('\n').trim();
if (!body) {
    console.error(`版本 ${version} 的节为空：发布说明必须有内容`);
    process.exit(1);
}
if (!/^###\s/m.test(body)) {
    console.error(`版本 ${version} 的节缺少 "### 新功能 / 优化 / 问题修复" 三节结构`);
    process.exit(1);
}

if (output) {
    writeFileSync(output, `${body}\n`, 'utf8');
    console.log(`已写出 ${output}（${Buffer.byteLength(body)} 字节）`);
}

if (check) {
    console.log(`CHANGELOG 版本节校验通过：v${version}（${body.split('\n').length} 行）`);
}
