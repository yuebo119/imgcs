#!/usr/bin/env node
// 诊断代码门禁（架构卫生）：生产源码不得无条件启动 Stopwatch。
//
// 背景：PngDecoder/PngEncoder/JpegDecoder/PngParser/Vp8lEncoder 曾每次解码/编码
// 无条件 `Stopwatch.StartNew()`，每次分配一个对象，违背 FR-D-02 的零分配目标。
// 2026-12-01 架构卫生轮统一改为 `Diagnostics.Timing ? Stopwatch.StartNew() : null`。
//
// 判据：`Stopwatch.StartNew()` 所在行若无 `?` 门控即违规。白名单见 ALLOW。
// 用法：node tools/diagnostic-guard.mjs [src 目录，缺省 src]
// 退出码：0 = 通过，1 = 有违规。
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';

const root = process.argv[2] ?? 'src';

// 白名单：GifCodec 的 phaseWatch 是无条件计时（ADR-009 §6 记录的 GifCodec 例外，
// 待 GIF 编码进入优化轮随拆分处理）；Diagnostics 自身定义开关，不扫描。
const ALLOW = new Set(['Diagnostics.cs', 'GifCodec.cs']);

function* walk(dir) {
  for (const name of readdirSync(dir)) {
    if (name === 'bin' || name === 'obj') continue;
    const p = join(dir, name);
    const st = statSync(p);
    if (st.isDirectory()) yield* walk(p);
    else if (name.endsWith('.cs')) yield p;
  }
}

const violations = [];
for (const file of walk(root)) {
  const base = file.split(/[\\/]/).pop();
  if (ALLOW.has(base)) continue;
  const lines = readFileSync(file, 'utf8').split(/\r?\n/);
  lines.forEach((line, i) => {
    if (!line.includes('Stopwatch.StartNew()')) return;
    if (line.includes('?')) return; // 三元门控 `timing ? StartNew() : null`
    violations.push(`${relative(process.cwd(), file)}:${i + 1}: ${line.trim()}`);
  });
}

if (violations.length === 0) {
  console.error(`diagnostic-guard: PASS（扫描 ${root}，生产源码无无条件 Stopwatch）`);
  process.exit(0);
}

console.error('diagnostic-guard: FAIL（发现无条件 Stopwatch，应改为 `Diagnostics.Timing ? Stopwatch.StartNew() : null`）：');
for (const v of violations) console.error('  ' + v);
process.exit(1);
