#!/usr/bin/env node
// 批有效性核对：
//   node tools/compare-batches.mjs <新批.json> <旧批.json>   逐键对比（±0.15 门 + 带宽 + fromStreams + worst 翻转）
//   node tools/compare-batches.mjs --check-latest            门禁形态：取最近两批入库判定批，校验结构完整性
//
// 门禁形态只检查「这一批能不能作为判定依据」，不比较耗时数值（跨批漂移 2.6× 下比值差异不构成判据）。
// 检查项：fromStreams=true、非 quick、键集合一致、每键 ratio/worstProfile/耗时字段有效、
// 带宽起止未塌陷（末值 ≥ 起值 50%）。不足两批时 SKIP（退出 0），坏批退出 1。
import { readFileSync, readdirSync, existsSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const RESULTS = join(ROOT, 'bench', 'results');

function load(file) {
  return JSON.parse(readFileSync(file, 'utf8'));
}

function keyMap(batch) {
  const map = new Map();
  for (const key of batch.keys) map.set(`${key.key}:${key.op}`, key);
  return map;
}

function batchProblems(name, batch) {
  const problems = [];
  if (!batch.meta) return [`${name}: 缺 meta`];
  if (batch.meta.fromStreams !== true) problems.push(`${name}: fromStreams=${batch.meta.fromStreams}（判定批要求 true）`);
  if (batch.meta.quick === true) problems.push(`${name}: quick 批不得入判定`);
  const start = Number(batch.meta.fillBandwidthGBpsStart);
  const end = Number(batch.fillBandwidthGBpsEnd);
  if (!(start > 0) || !(end > 0)) problems.push(`${name}: 带宽起止缺失（${batch.meta.fillBandwidthGBpsStart}/${batch.fillBandwidthGBpsEnd}）`);
  else if (end < start * 0.5) problems.push(`${name}: 带宽末值塌陷 ${start} → ${end} GB/s（批已失效）`);
  if (!Array.isArray(batch.keys) || batch.keys.length === 0) problems.push(`${name}: 无键`);
  for (const key of batch.keys ?? []) {
    const id = `${key.key}:${key.op}`;
    if (!(key.ratio > 0) || !Number.isFinite(key.ratio)) problems.push(`${name}: ${id} ratio 无效（${key.ratio}）`);
    if (!(key.oursMs >= 0) || !(key.refMs > 0)) problems.push(`${name}: ${id} 耗时字段无效`);
    if (typeof key.worstProfile !== 'string' || key.worstProfile.length === 0) problems.push(`${name}: ${id} worstProfile 缺失`);
  }
  return problems;
}

/** 找最近两批可比的入库判定批：文件名时间戳倒序、fromStreams=true、非 quick、键集合相同。 */
function pickLatestPair() {
  if (!existsSync(RESULTS)) return null;
  const files = readdirSync(RESULTS)
    .filter((name) => name.endsWith('.json') && name.startsWith('matrix-') && !name.includes('-quick-'))
    .sort()
    .reverse();
  const loaded = [];
  for (const name of files) {
    try {
      const batch = load(join(RESULTS, name));
      if (batch.meta?.fromStreams !== true || batch.meta?.quick === true) continue;
      loaded.push({ name, batch, keys: keyMap(batch) });
    } catch (error) {
      console.error(`跳过不可读批 ${name}：${error.message}`);
    }
  }
  for (let i = 0; i < loaded.length; i++) {
    for (let j = i + 1; j < loaded.length; j++) {
      if (loaded[i].keys.size !== loaded[j].keys.size) continue;
      let same = true;
      for (const id of loaded[i].keys.keys()) {
        if (!loaded[j].keys.has(id)) { same = false; break; }
      }
      if (same) return [loaded[i], loaded[j]];
    }
  }
  return null;
}

if (process.argv.includes('--check-latest')) {
  const pair = pickLatestPair();
  if (pair === null) {
    console.log('批有效性：SKIP（bench/results 中没有两批键集合相同的入库判定批）');
    process.exit(0);
  }
  const [a, b] = pair;
  const problems = [...batchProblems(a.name, a.batch), ...batchProblems(b.name, b.batch)];
  for (const [id, key] of a.keys) {
    const other = b.keys.get(id);
    if (!other) problems.push(`${a.name} 独有键 ${id}`);
    else if (key.op !== other.op) problems.push(`${id}: op 不一致`);
  }
  console.log(`批有效性：${a.name} vs ${b.name}（各 ${a.keys.size} 键）`);
  if (problems.length === 0) {
    console.log('批有效性：PASS');
    process.exit(0);
  }
  for (const problem of problems) console.log(`  ! ${problem}`);
  console.log(`批有效性：FAIL（${problems.length} 项）`);
  process.exit(1);
}

const [, , newF, oldF] = process.argv;
if (!newF || !oldF) {
  console.error('用法: node tools/compare-batches.mjs <新批.json> <旧批.json> | --check-latest');
  process.exit(2);
}

const a = load(newF); // 新
const b = load(oldF); // 旧

console.log(`新批 ${newF.split(/[\\/]/).pop()}`);
console.log(`  fromStreams=${a.meta.fromStreams} quick=${a.meta.quick} fill ${a.meta.fillBandwidthGBpsStart} -> ${a.fillBandwidthGBpsEnd} GB/s 内存负载 ${a.meta.memoryLoadPct}%`);
console.log(`旧批 ${oldF.split(/[\\/]/).pop()}`);
console.log(`  fromStreams=${b.meta.fromStreams} quick=${b.meta.quick} fill ${b.meta.fillBandwidthGBpsStart} -> ${b.fillBandwidthGBpsEnd} GB/s 内存负载 ${b.meta.memoryLoadPct}%`);

const amap = keyMap(a);
const bmap = keyMap(b);
if (amap.size !== bmap.size) console.log(`!! 键数不同：新 ${amap.size} 旧 ${bmap.size}`);

let within = 0, out = [], flipped = 0, oursShift = [];
for (const [id, nk] of amap) {
  const ok = bmap.get(id);
  if (!ok) { console.log(`!! 新批独有键 ${id}`); continue; }
  const d = Math.abs(nk.ratio - ok.ratio);
  if (d <= 0.15) within++;
  else out.push(`${id} ${ok.ratio.toFixed(3)} -> ${nk.ratio.toFixed(3)} (Δ${(nk.ratio - ok.ratio >= 0 ? '+' : '')}${(nk.ratio - ok.ratio).toFixed(3)}) ours ${ok.oursMs.toFixed(2)} -> ${nk.oursMs.toFixed(2)} ref ${ok.refMs.toFixed(2)} -> ${nk.refMs.toFixed(2)}`);
  if (nk.worstProfile !== ok.worstProfile) flipped++;
  const oShift = nk.oursMs / ok.oursMs;
  if (oShift > 1.2 || oShift < 0.83) oursShift.push(`${id} ours ×${oShift.toFixed(2)}`);
}
console.log(`\n逐键 |Δratio| ≤ 0.15：${within}/${amap.size}`);
console.log(`worst 语料翻转：${flipped} 键`);
if (out.length) { console.log('越门键（|Δratio| > 0.15）：'); out.forEach((s) => console.log('  ' + s)); } else console.log('越门键：无');
if (oursShift.length) { console.log('ours 绝对耗时跨批漂移 >20% 的键：'); oursShift.forEach((s) => console.log('  ' + s)); } else console.log('ours 绝对耗时漂移 >20% 的键：无');
// 未改动键方向统计（越门键里 ours 与 ref 同向 = 机器状态，反向 = 本库行为变化）
for (const s of out) {
  const m = s.match(/ours ([\d.]+) -> ([\d.]+) ref ([\d.]+) -> ([\d.]+)/);
  if (m) {
    const o = +m[2] / +m[1], r = +m[4] / +m[3];
    console.log(`  归因线索：${s.slice(0, s.indexOf('ours'))} ours ×${o.toFixed(2)} ref ×${r.toFixed(2)} ${o > 0.83 && o < 1.2 && r > 0.83 && r < 1.2 ? '（两侧同向噪声内）' : o > 1.2 && r > 1.2 ? '（三方同步慢，机器状态）' : o < 0.83 && r < 0.83 ? '（三方同步快，机器状态）' : '（单侧变化，需归因）'}`);
  }
}
