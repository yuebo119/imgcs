// 性能对比报告模板（2026-11-21 项目负责人裁决：保持此显示形态，后续批次沿用本脚本再生）。
// 形态：三柱（imgcs 真名 + 项目A/项目B 代称，映射只在顶部一处），以同批最快为基准倍数；
// 柱顶毫秒+倍数双行标签、文档基线灰虚线、纯色柱弹性占满、编码键柱下体积、悬浮明细、
// 不支持格式不画空槽（两柱段排最右）、面板 3/4 三尺寸、面板 5 观察矩阵。
// 同时导出三份 CSV 数据表（comparison-*.csv，UTF-8 BOM 便于 Excel）。
// 顶部映射仅此一处：项目A = Sdcb.SimdCodecs 2.1.0；项目B = ImageSharp 3.1.12。
// 主面板数据源：matrix3 三侧判定批（from-streams）；小尺寸面板为 imgcs 对项目B 双侧（项目A 无小尺寸批）。
// 生成后内嵌自检：柱数与抽值核对。
import { readFileSync, writeFileSync } from 'node:fs';

// 批次路径可传参覆盖，缺省沿用 2026-11-21 批（批间只换数据源，模板不变）：
//   node tools/report-chart.mjs --main <matrix3.json> --size256 <quick256.json> --size64 <quick64.json>
//                               --external <external.json> --date 2026-11-22
const argv = process.argv.slice(2);
const argOf = (name, def) => {
  const i = argv.indexOf('--' + name);
  return i >= 0 && i + 1 < argv.length ? argv[i + 1] : def;
};
const MAIN = argOf('main', 'bench/results/matrix3-1920x1080-20261121-201343.json'); // 三侧判定批（31 键）
const DATA = {
  '256x256': argOf('size256', 'bench/results/matrix-quick-256x256-20261121-201431.json'),
  '64x64': argOf('size64', 'bench/results/matrix-quick-64x64-20261121-201445.json'),
};
// 三尺寸列的取数源（2026-11-21 砍重复批）：1920 列直接用主批 ours/ref（键集与双侧批相同），不再单独跑 1920 双侧批
const SIZE_COLS = ['1920x1080', ...Object.keys(DATA)];
const keysFor = (size) => (size === '1920x1080' ? main.keys : batches[size].keys);
// 2026-12-06：原默认外部批随发布前审计移出仓库，改指最新入库批（调用方可显式覆盖）。
const EXTERNAL = argOf('external', 'bench/results/external-20261203-175524.json');
const ORDER = ['JPEG', 'PNG', 'GIF', 'WebP', 'BMP', 'TIFF', 'TGA', 'PBM', 'QOI'];
const DATE_TAG = argOf('date', '2026-11-21');
const OUT = argOf('out', `bench/reports/matrix-allsizes-${DATE_TAG}.html`);

const load = (f) => JSON.parse(readFileSync(f, 'utf8'));
const main = load(MAIN);
const batches = Object.fromEntries(Object.entries(DATA).map(([s, f]) => [s, load(f)]));
const external = load(EXTERNAL);

// 文档基线（bench/baselines/baseline-2026-11-19.md 基线中位 ms，静态批；null = 基线无该键数据）
const BASELINE = {
  'JPEG-baseline:dec': 10.42, 'JPEG-progressive:dec': null, 'JPEG-baseline-444:dec': 24.29,
  'PNG-noninterlaced:dec': 22.97, 'PNG-adam7:dec': 23.73, 'GIF:dec': 2.01, 'BMP:dec': 0.97,
  'TIFF-strips:dec': 0.68, 'TIFF-deflate:dec': 2.62, 'TIFF-lzw:dec': 71.84, 'TIFF-packbits:dec': 18.75,
  'WebP-lossless:dec': 48.93, 'WebP-lossy:dec': 103.31, 'QOI:dec': 5.33, 'TGA:dec': 0.32,
  'TGA-rle:dec': 5.92, 'PBM:dec': 0.18, 'PBM-ascii:dec': 62.70,
  'JPEG-baseline:enc': 8.08, 'JPEG-baseline-444:enc': 43.64, 'PNG:enc': 79.15, 'GIF:enc': 14.75,
  'BMP:enc': 4.66, 'TIFF-none:enc': 0.25, 'TIFF-deflate:enc': 136.37, 'WebP-lossless:enc': 535.74,
  'QOI:enc': 6.40, 'TGA:enc': 4.75, 'TGA-type2:enc': 0.36, 'PBM:enc': 0.27,
};
// 体积人类可读（10KB 形态；二进制 KB 但按习惯写 KB）
const humanBytes = (n) => n >= 1048576 ? (n / 1048576).toFixed(2) + 'MB' : n >= 1024 ? (n / 1024).toFixed(1) + 'KB' : n + 'B';

// ---- 线性色阶（观察矩阵用） ----
const STOPS = [
  { v: 0, r: 0x16, g: 0xa3, b: 0x4a },
  { v: 1, r: 0xe0, g: 0xb0, b: 0x30 },
  { v: 2, r: 0xf9, g: 0x71, b: 0x16 },
  { v: 3, r: 0xdc, g: 0x26, b: 0x26 },
];
function colorOf(ratio) {
  const v = Math.max(0, Math.min(3, ratio));
  for (let i = 0; i < STOPS.length - 1; i++) {
    const a = STOPS[i], b = STOPS[i + 1];
    if (v >= a.v && v <= b.v) {
      const t = (v - a.v) / (b.v - a.v);
      const mix = (x, y) => Math.round(x + (y - x) * t);
      return `rgb(${mix(a.r, b.r)},${mix(a.g, b.g)},${mix(a.b, b.b)})`;
    }
  }
  return 'rgb(220,38,38)';
}

// ---- 三柱：y = 相对同批最快（imgcs/项目A/项目B 三者最小值）的倍数，最快者 = 1.00 ----
// y 上限取 imgcs 视角的最大落后倍数（对照侧个别极慢值会拉爆尺度，超出截断并在柱顶标注实际倍数）
const Y_MAX = Math.ceil(Math.max(...main.keys.map((k) => {
  const times = [k.oursMs, k.refMs, ...(k.sdcbMs != null ? [k.sdcbMs] : [])];
  return k.oursMs / Math.min(...times);
})));
const hPct = (v) => (Math.min(v, Y_MAX) / Y_MAX) * 100;
const clipped = (v) => v > Y_MAX;
const f2 = (x) => (x >= 10 ? x.toFixed(1) : x.toFixed(2));
const C = { imgcs: '#3b82f6', a: '#22c55e', b: '#f59e0b' };
const SHORT = {
  'JPEG-baseline': 'JPEG-base', 'JPEG-progressive': 'JPEG-prog', 'JPEG-baseline-444': 'JPEG-444',
  'PNG-noninterlaced': 'PNG-nonint', 'PNG-adam7': 'PNG-adam7', 'TIFF-deflate': 'TIFF-defl',
  'TIFF-packbits': 'TIFF-pbits', 'TIFF-strips': 'TIFF-strips', 'WebP-lossless': 'WebP-ll',
  'PBM-ascii': 'PBM-ascii', 'TGA-type2': 'TGA-type2',
};
const short = (n) => SHORT[n] ?? n;

function barPanel(rows, title, cls = '') {
  // 按格式分组包装（交替底色 + 格式标签）；有"项目A 不支持"键的段（两柱）排最右，三柱段在前
  const byFormat = ORDER.map((fmt) => ({ fmt, keys: rows.filter((k) => k.format === fmt) }))
    .filter((g) => g.keys.length > 0)
    .sort((a, b) => Number(a.keys.some((k) => k.sdcbMs == null)) - Number(b.keys.some((k) => k.sdcbMs == null)));
  const fmtSections = byFormat.map((g, gi) => {
    const inner = g.keys.map((k) => {
    const name = k.key.split('@')[0];
    const times = [k.oursMs, k.refMs, ...(k.sdcbMs != null ? [k.sdcbMs] : [])];
    const fastest = Math.min(...times);
    const ours = k.oursMs / fastest, ref = k.refMs / fastest;
    const sdcb = k.sdcbMs != null ? k.sdcbMs / fastest : null;
    const fast = (v) => (Math.abs(v - 1) < 1e-9 ? 'fast' : '');
    const bl = BASELINE[name + ':' + k.op];
    // 悬浮明细（全键对照，三柱与键名共用；&#10; 为 title 换行）
    const detail = [
      `${name} ${k.op === 'dec' ? '解码' : '编码'} @1920×1080（五形态 worst-of-5）`,
      `imgcs：${f2(k.oursMs)}ms（最快者 ${f2(ours)}x${fast(ours) ? '，三者最快' : ''}）`,
      sdcb != null ? `项目A：${f2(k.sdcbMs)}ms（最快者 ${f2(sdcb)}x${fast(sdcb) ? '，三者最快' : ''}）` : '项目A：不支持该格式',
      `项目B：${f2(k.refMs)}ms（最快者 ${f2(ref)}x${fast(ref) ? '，三者最快' : ''}）`,
      bl != null ? `文档基线：${f2(bl)}ms（静态批，量级参考）` : '文档基线：无该键数据',
      ...(k.op === 'enc' && k.oursBytes != null ? [`产物体积：imgcs ${humanBytes(k.oursBytes)} / 项目B ${humanBytes(k.refBytes)}（比 ${f2(k.oursBytes / k.refBytes)}x）`] : []),
    ].join('&#10;');
    // 基线虚线：基线 ms 换算到倍数坐标系；无基线数据则不画（悬浮明细仍有说明）
    let blLine = '';
    if (bl != null) {
      const blRatio = bl / fastest;
      const over = clipped(blRatio);
      const y = hPct(blRatio);
      blLine = `<div class="bline${over ? ' over' : ''}" style="bottom:${y.toFixed(2)}%" title="${detail}"></div><span class="blab${over ? ' over' : ''}" style="bottom:calc(${y.toFixed(2)}% + 2px)" title="${detail}">${f2(bl)}ms</span>`;
    }

    const sizeLine = k.op === 'enc' && k.oursBytes != null
      ? `<div class="size" title="${detail}">${humanBytes(k.oursBytes)}</div>`
      : '';
    const mul = (v, cls) => `<span class="mul ${cls}">${f2(v)}x</span>`;
    return `<div class="grp">
      <div class="cols">
        <div class="col" title="${detail}"><span class="val ${fast(ours)}">${f2(k.oursMs)}ms</span>${mul(ours, fast(ours))}<div class="bar i" style="height:${hPct(ours).toFixed(2)}%"></div></div>
        ${sdcb != null
          ? `<div class="col" title="${detail}"><span class="val ${fast(sdcb)}">${clipped(sdcb) ? f2(k.sdcbMs) + 'ms↑' : f2(k.sdcbMs) + 'ms'}</span>${mul(sdcb, fast(sdcb) + (clipped(sdcb) ? ' clipm' : ''))}<div class="bar a${clipped(sdcb) ? ' clip' : ''}" style="height:${hPct(sdcb).toFixed(2)}%"></div></div>`
          : ''}
        <div class="col" title="${detail}"><span class="val ${fast(ref)}">${clipped(ref) ? f2(k.refMs) + 'ms↑' : f2(k.refMs) + 'ms'}</span>${mul(ref, fast(ref) + (clipped(ref) ? ' clipm' : ''))}<div class="bar b${clipped(ref) ? ' clip' : ''}" style="height:${hPct(ref).toFixed(2)}%"></div></div>
        ${blLine}
      </div>
      <div class="lbl" title="${detail}">${short(name)}</div>
      ${sizeLine}
    </div>`;
    }).join('');
    return `<div class="fmtgrp f${gi % 2}" style="flex:${g.keys.length} 1 0"><div class="fmtlbl">${g.fmt}</div><div class="fmtinner">${inner}</div></div>`;
  }).join('');
  const ticks = [];
  for (let t = 1; t <= Y_MAX; t++) ticks.push(`<div class="tick" style="bottom:${hPct(t).toFixed(2)}%"><span>${t}</span></div>`);
  return `<h2>${title}</h2><div class="chart ${cls}"><div class="gridline">${ticks.join('')}</div><div class="groups">${fmtSections}</div></div>`;
}

const orderedKeys = (op) => ORDER.flatMap((fmt) => main.keys.filter((k) => k.format === fmt && k.op === op));
const panel1 = barPanel(orderedKeys('dec'), `面板 1：解码 ${orderedKeys('dec').length} 键 @1920×1080（柱高 = 相对同批最快的倍数，1.00 = 该键最快；项目A 不支持的键为空槽）`, 'p1');
const panel2 = barPanel(orderedKeys('enc'), `面板 2：编码 ${orderedKeys('enc').length} 键 @1920×1080（同上）`, 'p1');

// 面板 3/4：三尺寸（双侧：imgcs 对项目B；项目A 无小尺寸三侧批，标题注明）
function sizePanel(op) {
  const groups = ORDER.map((fmt) => {
    const cols = SIZE_COLS.map((size) => {
      const ks = keysFor(size).filter((k) => k.format === fmt && k.op === op);
      if (!ks.length) return '<div class="col"><span class="val"></span><div class="bar none"></div></div>';
      const worst = Math.max(...ks.map((k) => Math.max(k.oursMs, k.refMs) / Math.min(k.oursMs, k.refMs)));
      const aFast = ks.every((k) => k.oursMs <= k.refMs) ? 'fast' : '';
      // 超 Y_MAX 的比值与主面板同语义：标签加 ↑、柱带 clip（柱高仍裁到顶，真实值看标签）
      const wClip = clipped(worst);
      return `<div class="col"><span class="val ${aFast}">${f2(worst)}${wClip ? '↑' : ''}</span><div class="bar i${wClip ? ' clip' : ''}" style="height:${hPct(worst).toFixed(2)}%"></div></div>`;
    }).join('');
    return `<div class="grp"><div class="cols">${cols}</div><div class="lbl">${fmt}</div></div>`;
  }).join('');
  const ticks = [];
  for (let t = 1; t <= Y_MAX; t++) ticks.push(`<div class="tick" style="bottom:${hPct(t).toFixed(2)}%"><span>${t}</span></div>`);
  return `<div class="chart"><div class="gridline">${ticks.join('')}</div><div class="groups sizes">${groups}</div>
    <div class="sizelbl"><span></span>${SIZE_COLS.map((s) => `<span>@${s}</span>`).join('')}</div></div>`;
}

// 面板 5：外部图观察矩阵（imgcs 对项目B）
let figExt = '';
for (const fmt of ORDER) {
  const cells = [];
  for (const op of ['dec', 'enc']) {
    const rs = external.keys.filter((k) => k.format === fmt && k.op === op).map((k) => k.ratio).sort((a, b) => a - b);
    cells.push(rs.length ? `<td class="cell" style="background:${colorOf(rs[Math.floor(rs.length / 2)])}">${rs[Math.floor(rs.length / 2)].toFixed(2)}</td>` : '<td class="cell empty"></td>');
    cells.push(rs.length ? `<td class="cell" style="background:${colorOf(rs[rs.length - 1])}">${rs[rs.length - 1].toFixed(2)}</td>` : '<td class="cell empty"></td>');
  }
  figExt += `<tr><th class="rowh">${fmt}</th>${cells.join('')}</tr>`;
}

const html = `<!DOCTYPE html>
<html lang="zh"><head><meta charset="utf-8">
<title>imgcs 性能对比 ${DATE_TAG}（三柱，最快基准）</title>
<style>
  body { font-family: "Segoe UI", "Microsoft YaHei", sans-serif; margin: 0; padding: 28px 32px 44px; color: #1f2937;
    background: linear-gradient(180deg, #eef2f7 0%, #f8fafc 260px); }
  h1 { font-size: 22px; margin: 0 0 4px; letter-spacing: .2px; }
  h2 { font-size: 15px; margin: 32px 0 10px; padding-left: 10px; border-left: 4px solid #2563eb; color: #0f172a; }
  .mapping { background: #fff; border: 1px solid #e2e8f0; border-left: 4px solid #2563eb; border-radius: 10px;
    padding: 11px 16px; font-size: 14px; margin: 14px 0 8px; box-shadow: 0 1px 3px rgb(15 23 42 / .07); }
  .note { color: #64748b; font-size: 12.5px; margin: 6px 0 12px; line-height: 1.65; max-width: 1120px; }
  .legend { display: inline-flex; gap: 14px; font-size: 13px; margin: 4px 0 12px; align-items: center; flex-wrap: wrap;
    background: #fff; border: 1px solid #e2e8f0; border-radius: 999px; padding: 7px 18px; box-shadow: 0 1px 3px rgb(15 23 42 / .07); }
  .sw { display: inline-block; width: 12px; height: 12px; border-radius: 3px; margin-right: 5px; vertical-align: -1px; }
  .chart { position: relative; background: #fff; border: 1px solid #e2e8f0; border-radius: 12px;
    padding: 16px 18px 8px; overflow-x: auto; box-shadow: 0 1px 5px rgb(15 23 42 / .08); }
  .groups { display: flex; align-items: flex-end; height: 330px; position: relative; z-index: 1; padding: 0 20px 0 40px; }
  .chart.p1 .groups { padding: 0 14px 0 38px; }
  .fmtgrp { display: flex; flex-direction: column; height: 100%; flex: 1 1 0; min-width: 0; }
  .fmtgrp.f0 { background: linear-gradient(180deg, rgb(241 245 249 / .75), rgb(241 245 249 / .3)); border-radius: 8px; }
  .fmtgrp:last-child { margin-right: 2px; }
  .fmtlbl { font-size: 10px; font-weight: 700; color: #94a3b8; letter-spacing: .1em; text-align: center; padding: 3px 0 5px; }
  .fmtinner { display: flex; align-items: flex-end; gap: 0; padding: 0 5px; height: calc(100% - 20px); }
  .grp { display: flex; flex-direction: column; align-items: center; flex: 1 1 0; min-width: 0; height: 100%; justify-content: flex-end; }
  .grp:hover .bar { filter: brightness(1.15) saturate(1.12); }
  .grp:hover .lbl { color: #0f172a; font-weight: 600; }
  .cols { display: flex; gap: 5px; align-items: flex-end; height: calc(100% - 40px); position: relative; }
  .bline { position: absolute; left: -6px; right: -6px; border-top: 2px dashed #94a3b8; z-index: 2; }
  .bline:hover { border-top-color: #334155; }
  .blab { position: absolute; left: 50%; transform: translateX(-50%); font-size: 9px; color: #64748b; white-space: nowrap; z-index: 2; }
  .blab.over { color: #94a3b8; font-style: italic; }
  .size { font-size: 10px; color: #059669; margin-top: 1px; font-variant-numeric: tabular-nums; }
  .col { display: flex; flex-direction: column; align-items: center; justify-content: flex-end; height: 100%; width: 30px; }
  .bar { width: 100%; border-radius: 4px 4px 2px 2px; min-height: 3px; transition: filter .12s ease; }
  .bar.i { background: ${C.imgcs}; }
  .bar.a { background: ${C.a}; }
  .bar.b { background: ${C.b}; }
  .bar.none { background: transparent; }
  .bar.clip { box-shadow: inset 0 3px 0 #ffffffaa; }
  .val { font-size: 10px; color: #334155; margin-bottom: 0; font-variant-numeric: tabular-nums; white-space: nowrap; }
  .val.fast { font-weight: 700; color: #0f172a; }
  .mul { font-size: 9px; color: #94a3b8; margin-bottom: 3px; white-space: nowrap; }
  .mul.fast { color: #0f172a; font-weight: 700; }
  .mul.clipm { font-style: italic; }
  .lbl { font-size: 11.5px; margin-top: 5px; color: #475569; white-space: nowrap; transition: color .12s; }
  .gridline { position: absolute; inset: 16px 20px 48px 40px; z-index: 0; }
  .chart.p1 .gridline { inset: 16px 14px 48px 38px; }
  .tick { position: absolute; left: 0; right: 0; border-top: 1px solid #eef2f7; font-size: 10px; color: #94a3b8; }
  .tick span { position: absolute; left: 2px; top: -13px; }
  .groups.sizes { gap: 0; }
  .groups.sizes .grp { flex: 1 1 0; min-width: 0; }
  /* 面板 1 紧凑档：18 键面向窄屏一屏显示；ms 标签斜排防重叠 */
  .chart.p1 .col { width: 24px; }
  .chart.p1 .cols { gap: 2px; }
  .chart.p1 .lbl { font-size: 10.5px; }
  .chart.p1 .val { font-size: 8.5px; transform: rotate(-44deg) translateY(-3px); transform-origin: 50% 100%; margin-bottom: 0; }
  .chart.p1 .mul { font-size: 8px; margin-top: 2px; }
  .sizelbl { display: flex; font-size: 11px; color: #64748b; margin-top: 2px; padding: 0 20px 0 40px; }
  .sizelbl span { flex: 1 1 0; text-align: center; }
  table { border-collapse: separate; border-spacing: 0; margin-top: 4px; background: #fff;
    border: 1px solid #e2e8f0; border-radius: 10px; overflow: hidden; box-shadow: 0 1px 5px rgb(15 23 42 / .08); }
  th, td.cell { border-bottom: 1px solid #f1f5f9; padding: 6px 12px; text-align: center; font-size: 13px; font-variant-numeric: tabular-nums; }
  th.rowh { background: #f8fafc; text-align: left; padding: 6px 16px; font-weight: 600; }
  th.colh { background: #f8fafc; font-weight: 600; color: #475569; }
  tr:last-child th, tr:last-child td { border-bottom: none; }
  td.cell.empty { background: #fafafa; }
  td.cell:hover { outline: 2px solid #93c5fd; outline-offset: -2px; }
</style></head><body>
<h1>imgcs 性能对比 <span class="accent" style="color:#2563eb">·</span> ${DATE_TAG} 判定批 <span style="font-size:14px;color:#64748b;font-weight:400">三柱对比，以同批最快为基准</span></h1>
<div class="mapping"><b>项目对照说明（仅此一处，图中一律用代称）</b>：<b>imgcs</b> = 本库（Release JIT）；
<b>项目A</b> = Sdcb.SimdCodecs 2.1.0；<b>项目B</b> = ImageSharp 3.1.12（两者均为 bench 树黑盒公开 API，版本锁定）。
项目A 不支持 TGA 家族（图内空槽）。</div>
<p class="note">柱高 = 耗时 ÷ 同批最快实现耗时（倍数，线性刻度，1.00 基准线 = 该键最快者）；柱顶标注实际耗时（单位 ms，带 ↑ 为超出 y 上限截断）。
灰色虚线 = 文档基线（bench/baselines/baseline-2026-11-19.md 基线中位，静态批，与柱同为耗时换算到倍数坐标；跨日期非同轮，量级参考）。
编码键柱下绿色数字 = imgcs 产物体积（悬浮可见项目B 产物）。蓝柱 = imgcs，绿柱 = 项目A，橙柱 = 项目B。
主面板（1/2）数据源为三侧判定批（from-streams 同源输入）；面板 3/4 三尺寸为 imgcs 对项目B（项目A 无小尺寸批），@1920 列取自主批 ours/ref（同键集不重复测量），@256/@64 为小尺寸 quick 监视批。
五形态合成语料 worst-of-5。数据真源见页脚。</p>
<div class="legend"><span><span class="sw" style="background:${C.imgcs}"></span>imgcs（本库）</span>
<span><span class="sw" style="background:${C.a}"></span>项目A</span>
<span><span class="sw" style="background:${C.b}"></span>项目B</span>
<span><span class="sw" style="background:repeating-linear-gradient(90deg,#8a929c 0 6px,transparent 6px 10px)"></span>文档基线（bench/baselines 静态批基线中位，跨日期量级参考）</span></div>

${panel1}
${panel2}
<h2>面板 3：每格式最差倍数 × 三尺寸（解码；imgcs 对项目B，每格式三柱 = @1920 / @256 / @64）</h2>
${sizePanel('dec')}
<h2>面板 4：每格式最差倍数 × 三尺寸（编码；imgcs 对项目B）</h2>
${sizePanel('enc')}
<h2>面板 5：真实图观察口径（imgcs 对项目B 同批比值，GB82/GB82-SC 35 张 CC0；观察不进判定）</h2>
<table>
<tr><th class="colh">格式</th>${['dec', 'enc'].map((op) => `<th class="colh">${op} 中位</th><th class="colh">${op} 最差</th>`).join('')}</tr>
${figExt}
</table>
<p class="note">数据真源：${MAIN.split('/').pop()}（含三尺寸面板 @1920 列）、${Object.values(DATA).map((f) => f.split('/').pop()).join('、')}、${EXTERNAL.split('/').pop()}。可再生：node tools/report-chart.mjs --main ${MAIN} --size256 ${DATA['256x256']} --size64 ${DATA['64x64']} --external ${EXTERNAL} --date ${DATE_TAG}。</p>
</body></html>
`;

writeFileSync(OUT, html);

// ---- CSV 数据表导出（UTF-8 BOM，Excel 直接打开） ----
const csvEscape = (v) => {
  const s = String(v);
  return /[",\n]/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s;
};
const writeCsv = (file, header, rows) => {
  const body = [header.join(','), ...rows.map((r) => r.map(csvEscape).join(','))].join('\r\n');
  writeFileSync(`bench/reports/${file}`, '\uFEFF' + body + '\r\n');
};

// 主表：@1920 逐键三侧（数据源 matrix3 判定批）
const fmtTag = (v) => v.toFixed(4);
writeCsv(`comparison-1920-${DATE_TAG}.csv`,
  ['格式', '基准键', '操作', 'imgcs_ms', '项目A_ms', '项目B_ms', '同批最快', 'imgcs对最快', 'imgcs对项目B', 'imgcs产物B', '项目B产物B', '体积比', '文档基线ms'],
  ORDER.flatMap((fmt) => main.keys.filter((k) => k.format === fmt).map((k) => {
    const name = k.key.split('@')[0];
    const times = [k.oursMs, k.refMs, ...(k.sdcbMs != null ? [k.sdcbMs] : [])];
    const fastest = Math.min(...times);
    const fastestWho = k.sdcbMs === fastest ? '项目A' : k.refMs === fastest ? '项目B' : 'imgcs';
    return [fmt, name, k.op, fmtTag(k.oursMs), k.sdcbMs != null ? fmtTag(k.sdcbMs) : '', fmtTag(k.refMs),
      fastestWho, fmtTag(k.oursMs / fastest) + 'x', fmtTag(k.oursMs / k.refMs),
      k.oursBytes ?? '', k.refBytes ?? '', k.oursBytes && k.refBytes ? fmtTag(k.oursBytes / k.refBytes) : '',
      BASELINE[name + ':' + k.op] ?? ''];
  })));

// 三尺寸表：imgcs 对项目B 逐键（1920 列取自主批，256/64 为双侧判定批）
writeCsv(`comparison-sizes-${DATE_TAG}.csv`,
  ['尺寸', '格式', '基准键', '操作', 'imgcs_ms', '项目B_ms', 'imgcs对项目B'],
  SIZE_COLS.flatMap((size) => {
    const ks = keysFor(size);
    return ORDER.flatMap((fmt) => ks.filter((k) => k.format === fmt).map((k) =>
      [size, fmt, k.key.split('@')[0], k.op, fmtTag(k.oursMs), fmtTag(k.refMs), fmtTag(k.oursMs / k.refMs)]));
  }));

// 观察表：真实图逐图（GB82/GB82-SC）
writeCsv(`comparison-external-${DATE_TAG}.csv`,
  ['数据集', '文件', '图像尺寸', '格式', '操作', 'imgcs_ms', '项目B_ms', 'imgcs对项目B'],
  external.keys.map((k) => [k.dataset, k.file, k.size, k.format, k.op, fmtTag(k.oursMs), fmtTag(k.refMs), fmtTag(k.ratio)]));

// ---- Markdown 数据表（回复/文档直接可用，格式与 CSV 主表同口径） ----
const ratio = (v) => f2(v) + 'x';
const ms2 = (v) => v.toFixed(2);
const bold = (s) => `**${s}**`;
const mdRow = (k) => {
  const name = k.key.split('@')[0];
  const times = [k.oursMs, k.refMs, ...(k.sdcbMs != null ? [k.sdcbMs] : [])];
  const fastest = Math.min(...times);
  const ours = ratio(k.oursMs / fastest);
  const sizeCols = k.op === 'enc' && k.oursBytes != null ? ` ${ratio(k.oursBytes / k.refBytes)} |` : '';
  return `| ${k.format} | ${name} | ${ms2(k.oursMs)} | ${k.sdcbMs != null ? ms2(k.sdcbMs) : '不支持'} | ${ms2(k.refMs)} | ${k.oursMs === fastest ? bold(ours) : ours} |${sizeCols}`;
};
const mdTable = (op) => {
  const keys = orderedKeys(op);
  const hasSize = op === 'enc';
  const head = `| 格式 | 键 | imgcs ms | 项目A ms | 项目B ms | 对最快 |${hasSize ? ' 体积比 |' : ''}`;
  const sep = `|---|---|---:|---:|---:|---:|${hasSize ? '---:|' : ''}`;
  return [head, sep, ...keys.map(mdRow)].join('\n');
};
const mdOut = [
  `# 性能对比数据表（${DATE_TAG} 判定批 @1920×1080）`,
  '',
  '> 项目对照说明（仅此一处）：**imgcs** = 本库（Release JIT）；**项目A** = Sdcb.SimdCodecs 2.1.0；**项目B** = ImageSharp 3.1.12（bench 树黑盒公开 API，版本锁定）。项目A 不支持 TGA 家族。',
  '> 对最快 = imgcs ÷ 同批三者最快（1.00x = imgcs 最快，粗体）；体积比 = imgcs ÷ 项目B 产物。',
  '',
  `## 解码 ${main.keys.filter((k) => k.op === 'dec').length} 键`,
  '',
  mdTable('dec'),
  '',
  `## 编码 ${main.keys.filter((k) => k.op === 'enc').length} 键`,
  '',
  mdTable('enc'),
  '',
  `数据真源：${MAIN.split('/').pop()}；可再生：node tools/report-chart.mjs。`,
].join('\n');
const MD_OUT = `bench/reports/comparison-tables-${DATE_TAG}.md`;
writeFileSync(MD_OUT, mdOut);

// ---- 自检：柱数 + 基线线数 + 抽值（毫秒值/基线值/体积） ----
const failures = [];
const barCount = (html.match(/class="bar /g) || []).length;
// 数据驱动：有项目A 数据的键三柱，无则两柱；面板 3/4 每格式固定 3 列 × 2 面板
const barsFor = (keys) => keys.reduce((n, k) => n + (k.sdcbMs != null ? 3 : 2), 0);
const fmtInMain = new Set(main.keys.map((k) => k.format)).size;
const expectedBars = barsFor(main.keys) + fmtInMain * 3 * 2;
if (barCount !== expectedBars) failures.push(`柱数 ${barCount} ≠ ${expectedBars}`);
const blCount = (html.match(/class="bline/g) || []).length;
const expectedBl = Object.values(BASELINE).filter((v) => v != null).length; // 29 键有基线
if (blCount !== expectedBl) failures.push(`基线线数 ${blCount} ≠ ${expectedBl}`);
for (const key of ['JPEG-baseline', 'PNG-adam7', 'GIF', 'TIFF-deflate', 'QOI', 'WebP-lossless']) {
  for (const op of ['dec', 'enc']) {
    const row = main.keys.find((k) => k.key.startsWith(key + '@') && k.op === op);
    if (!row) continue;
    if (!html.includes(`>${f2(row.oursMs)}ms<`)) failures.push(`抽值失败 ${key}/${op}：缺 imgcs ${f2(row.oursMs)}ms`);
    const times2 = [row.oursMs, row.refMs, ...(row.sdcbMs != null ? [row.sdcbMs] : [])];
    const fastest2 = Math.min(...times2);
    if (!html.includes(`>${f2(row.oursMs / fastest2)}x<`)) failures.push(`倍数失败 ${key}/${op}：缺 ${f2(row.oursMs / fastest2)}x`);
    const bl = BASELINE[key + ':' + op];
    if (bl != null && !html.includes(`>${f2(bl)}ms</span>`)) failures.push(`基线值失败 ${key}/${op}：缺 ${f2(bl)}ms`);
    if (!html.includes(`${key} ${op === 'dec' ? '解码' : '编码'} @1920×1080`)) failures.push(`悬浮明细失败 ${key}/${op}`);
  }
}
for (const key of ['WebP-lossless', 'QOI', 'GIF']) {
  const row = main.keys.find((k) => k.key.startsWith(key + '@') && k.op === 'enc');
  if (!row?.oursBytes) { failures.push(`体积缺失 ${key}：批数据无 oursBytes`); continue; }
  const hb = humanBytes(row.oursBytes);
  if (!html.includes(`>${hb}<`)) failures.push(`体积缺失 ${key}：${hb}`);
}
console.log(failures.length === 0 ? `自检 PASS：柱数 ${barCount}、基线线 ${blCount}、抽值全对、y 上限 ${Y_MAX}。已写入 ${OUT}、${MD_OUT} 与 3 份 comparison-*.csv` : '自检 FAIL：\n' + failures.join('\n'));
process.exit(failures.length === 0 ? 0 : 1);
