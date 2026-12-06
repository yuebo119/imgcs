// README 性能概览图：从判定批 JSON 生成精简三柱 SVG 与 Markdown 表格。
// 形态沿用报告模板裁决（2026-11-21）：三柱纯色、同批最快为 1.00、柱顶标毫秒、编码键柱下不标体积。
// 图内只用代称；真名与版本的一次性映射见 tools/report-chart.mjs（CR-07 允许位置）。
// 用法：
//   node tools/readme-perf-chart.mjs [--batch <matrix3.json>] [--out docs/assets/perf-overview.svg] [--strict]
// 输出：SVG 文件；--strict 时额外把 Markdown 表格打印到 stdout（README 手工粘贴，避免脚本改文档）。
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { dirname } from 'node:path';

const argv = process.argv.slice(2);
const argOf = (name, def) => {
  const i = argv.indexOf('--' + name);
  return i >= 0 && i + 1 < argv.length ? argv[i + 1] : def;
};
const BATCH = argOf('batch', 'bench/results/matrix3-1920x1080-20261203-174258.json');
const OUT = argOf('out', 'docs/assets/perf-overview.svg');
const STRICT = argv.includes('--strict');

const batch = JSON.parse(readFileSync(BATCH, 'utf8'));
const byKey = new Map(batch.keys.map((k) => [`${k.key.split('@')[0]}:${k.op}`, k]));
const get = (name, op) => {
  const k = byKey.get(`${name}:${op}`);
  if (!k) throw new Error(`判定批缺少键：${name}（${op}）`);
  // 只接受三侧数据齐全、且 refMs 为项目B 判定基准的键（TABLE/CHART 为固定键集，不含以项目A 为基准的键）。
  if (k.sdcbMs == null || !(k.oursMs > 0) || !(k.refMs > 0))
    throw new Error(`键 ${name}（${op}）的对照字段不完整：sdcb=${k.sdcbMs} ref=${k.refMs}`);
  return k;
};

// 图内 6 组：常用格式的解码与编码各取代表项。
const CHART = [
  ['JPEG 解码', get('JPEG-baseline', 'dec')],
  ['PNG 解码', get('PNG-noninterlaced', 'dec')],
  ['WebP 无损解码', get('WebP-lossless', 'dec')],
  ['JPEG 编码', get('JPEG-baseline', 'enc')],
  ['PNG 编码', get('PNG', 'enc')],
  ['WebP 无损编码', get('WebP-lossless', 'enc')],
];

// README 精简表 10 行。
const TABLE = [
  ['JPEG', '解码', get('JPEG-baseline', 'dec')],
  ['PNG', '解码', get('PNG-noninterlaced', 'dec')],
  ['GIF', '解码', get('GIF', 'dec')],
  ['WebP 无损', '解码', get('WebP-lossless', 'dec')],
  ['WebP 有损', '解码', get('WebP-lossy', 'dec')],
  ['TIFF Deflate', '解码', get('TIFF-deflate', 'dec')],
  ['JPEG', '编码', get('JPEG-baseline', 'enc')],
  ['PNG', '编码', get('PNG', 'enc')],
  ['GIF', '编码', get('GIF', 'enc')],
  ['WebP 无损', '编码', get('WebP-lossless', 'enc')],
];

const ms = (v) => (v >= 10 ? v.toFixed(1) : v.toFixed(2));
const ratio = (k) => k.oursMs / Math.min(k.oursMs, k.sdcbMs, k.refMs);

if (STRICT) {
  const lines = [
    '| 格式 | 操作 | imgcs | 项目A | 项目B | imgcs / 最快 |',
    '|---|---|---:|---:|---:|---:|',
    ...TABLE.map(([fmt, op, k]) => {
      const r = k.oursMs / Math.min(k.oursMs, k.sdcbMs, k.refMs);
      const tag = r.toFixed(2) + '×';
      return `| ${fmt} | ${op} | ${ms(k.oursMs)} ms | ${ms(k.sdcbMs)} ms | ${ms(k.refMs)} ms | ${tag} |`;
    }),
  ];
  console.log(lines.join('\n'));
}

// ---------- SVG ----------
const W = 1000, H = 400;
const PLOT = { x: 64, y: 36, w: 904, h: 262 };
const Y_MAX = 4; // 倍数轴上限；超出截断并标实际倍数（WebP 无损编码的项目A柱）
const groupW = PLOT.w / CHART.length;
const barW = 30, barGap = 7;
const colors = { ours: '#2563eb', a: '#f59e0b', b: '#64748b' };
const esc = (s) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
const yOf = (m) => PLOT.y + PLOT.h - (Math.min(m, Y_MAX) / Y_MAX) * PLOT.h;
const hOf = (m) => (Math.min(m, Y_MAX) / Y_MAX) * PLOT.h;

let bars = '';
const labels = '';
CHART.forEach(([label, k], i) => {
  const vals = [
    [k.oursMs, colors.ours, k.oursMs],
    [k.sdcbMs, colors.a, k.sdcbMs],
    [k.refMs, colors.b, k.refMs],
  ];
  const min = Math.min(...vals.map((v) => v[0]));
  const gx = PLOT.x + i * groupW + (groupW - (barW * 3 + barGap * 2)) / 2;
  vals.forEach(([t, color], j) => {
    const m = t / min;
    const x = gx + j * (barW + barGap);
    const y = yOf(m);
    const h = hOf(m);
    bars += `<rect x="${x.toFixed(1)}" y="${y.toFixed(1)}" width="${barW}" height="${Math.max(h, 0.5).toFixed(1)}" fill="${color}" rx="2"/>`;
    const top = y - 6;
    const text = m > Y_MAX ? `${m.toFixed(1)}×` : `${ms(t)}`;
    bars += `<text x="${(x + barW / 2).toFixed(1)}" y="${top.toFixed(1)}" text-anchor="middle" font-size="11" fill="#334155">${text}</text>`;
  });
});

let axis = '';
for (let v = 1; v <= Y_MAX; v++) {
  const y = yOf(v);
  axis += `<line x1="${PLOT.x}" y1="${y.toFixed(1)}" x2="${PLOT.x + PLOT.w}" y2="${y.toFixed(1)}" stroke="${v === 1 ? '#94a3b8' : '#e2e8f0'}" stroke-width="${v === 1 ? 1.2 : 1}"/>`;
  axis += `<text x="${PLOT.x - 10}" y="${(y + 4).toFixed(1)}" text-anchor="end" font-size="11" fill="#64748b">${v.toFixed(0)}×</text>`;
}

let xLabels = '';
CHART.forEach(([label], i) => {
  const cx = PLOT.x + i * groupW + groupW / 2;
  xLabels += `<text x="${cx.toFixed(1)}" y="${PLOT.y + PLOT.h + 24}" text-anchor="middle" font-size="12" fill="#334155">${esc(label)}</text>`;
});

const legend = `
<g font-size="12" fill="#334155">
  <rect x="${PLOT.x}" y="${H - 62}" width="12" height="12" fill="${colors.ours}" rx="2"/><text x="${PLOT.x + 18}" y="${H - 52}">imgcs</text>
  <rect x="${PLOT.x + 84}" y="${H - 62}" width="12" height="12" fill="${colors.a}" rx="2"/><text x="${PLOT.x + 102}" y="${H - 52}">项目A</text>
  <rect x="${PLOT.x + 168}" y="${H - 62}" width="12" height="12" fill="${colors.b}" rx="2"/><text x="${PLOT.x + 186}" y="${H - 52}">项目B</text>
  <text x="${PLOT.x}" y="${H - 28}" font-size="11" fill="#64748b">1920×1080，2026-12-03 判定批；柱顶为单次耗时（ms），y 轴为相对同批最快倍数，1.00× 为最快；超 4× 的柱按 4× 截断并标实际倍数。</text>
</g>`;

const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${H}" width="${W}" height="${H}" role="img" aria-label="imgcs 与两个对照实现的单图耗时对比">
<rect width="${W}" height="${H}" fill="#ffffff"/>
${axis}
${bars}
${xLabels}
${legend}
</svg>
`;
mkdirSync(dirname(OUT), { recursive: true });
writeFileSync(OUT, svg);
console.log(`已生成 ${OUT}（${CHART.length} 组三柱）`);
