// 批有效性核对：新批 vs 上一入库批逐键对比（±0.15 门）+ 带宽起止 + fromStreams + worst 语料翻转统计。
// 用法：node tools/compare-batches.mjs <新批.json> <旧批.json>
import { readFileSync } from 'node:fs';

const [, , newF, oldF] = process.argv;
if (!newF || !oldF) {
  console.error('用法: node tools/compare-batches.mjs <新批.json> <旧批.json>');
  process.exit(2);
}
const load = (f) => JSON.parse(readFileSync(f, 'utf8'));
const a = load(newF); // 新
const b = load(oldF); // 旧

console.log(`新批 ${newF.split('/').pop()}`);
console.log(`  fromStreams=${a.meta.fromStreams} quick=${a.meta.quick} fill ${a.meta.fillBandwidthGBpsStart} -> ${a.fillBandwidthGBpsEnd} GB/s 内存负载 ${a.meta.memoryLoadPct}%`);
console.log(`旧批 ${oldF.split('/').pop()}`);
console.log(`  fromStreams=${b.meta.fromStreams} quick=${b.meta.quick} fill ${b.meta.fillBandwidthGBpsStart} -> ${b.fillBandwidthGBpsEnd} GB/s 内存负载 ${b.meta.memoryLoadPct}%`);

const amap = new Map(a.keys.map((k) => [k.key + ':' + k.op, k]));
const bmap = new Map(b.keys.map((k) => [k.key + ':' + k.op, k]));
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
