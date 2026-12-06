// 阈值表判定分布核对：从 perf-thresholds.md 的两张表逐行读判定列，输出实测分布。
// 存在理由：判定分布此前是手写进审计行的（stop 21 / structure-limit 11 与实际 19 / 12 不符），
// 手写计数会随行数变化而静默失真。任何审计行引用分布时必须先跑本脚本取值。
//
// 用法：node tools/threshold-tally.mjs            # 打印分布
//       node tools/threshold-tally.mjs --check     # 与文档 §7 最后一行声明的分布比对，不一致 exit 1
import { readFileSync } from 'node:fs';

const VERDICTS = ['continue', 'stop', 'structure-limit', 'review'];
const NOT_APPLICABLE = '首版不做';
// 不参与判定的键（图标容器、Imaging、EXR）判定列写「观察（依据）」：不属于四态，单独统计。
const OBSERVE = '观察';

function parseRows(text) {
  const lines = text.split('\n');
  let mode = 0;
  const rows = [];

  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];
    if (/^## 1\. 解码/.test(line)) { mode = 1; continue; }
    if (/^## 2\. 编码/.test(line)) { mode = 2; continue; }
    if (/^## 3\./.test(line)) { mode = 0; continue; }
    if (!mode) continue;
    if (!line.startsWith('| ') || line.includes('基准键')) continue;
    if (/^\|[-| ]+\|$/.test(line)) continue;

    const cells = line.split('|');
    if (cells.length < 7) continue;

    const key = (cells[1] || '').trim();
    const judge = (cells[6] || '').replace(/\*\*/g, '').trim();
    const verdict = VERDICTS.find((v) => judge.startsWith(v))
      ?? (judge.startsWith(NOT_APPLICABLE) ? NOT_APPLICABLE : (judge.startsWith(OBSERVE) ? OBSERVE : null));

    rows.push({ line: i + 1, key, op: mode === 1 ? 'dec' : 'enc', verdict, judge: judge.slice(0, 40) });
  }

  return rows;
}

const text = readFileSync('perf-thresholds.md', 'utf8');
const rows = parseRows(text);

const unknown = rows.filter((r) => r.verdict === null);
if (unknown.length > 0) {
  console.error('判定列无法识别：');
  for (const r of unknown) console.error(`  L${r.line} ${r.key} → "${r.judge}"`);
  process.exit(1);
}

const tally = Object.fromEntries(VERDICTS.map((v) => [v, 0]));
tally[NOT_APPLICABLE] = 0;
tally[OBSERVE] = 0;
for (const r of rows) tally[r.verdict]++;

const judged = rows.length - tally[NOT_APPLICABLE] - tally[OBSERVE];
const summary = `行数 ${rows.length}（${judged} 行有判定 + ${tally[NOT_APPLICABLE]} 行「${NOT_APPLICABLE}」+ ${tally[OBSERVE]} 行「${OBSERVE}」）`
  + `；stop ${tally.stop} / structure-limit ${tally['structure-limit']} / review ${tally.review} / continue ${tally.continue}`;

console.log(summary);
for (const v of VERDICTS) {
  const list = rows.filter((r) => r.verdict === v);
  if (list.length === 0) continue;
  console.log(`\n${v}（${list.length}）`);
  for (const r of list) console.log(`  L${String(r.line).padStart(3)} ${r.op}  ${r.key}`);
}

if (process.argv.includes('--check')) {
  // 文档 §7 的审计行会引用分布；核对最近一行里出现的四个数字是否本脚本一致。
  // 范围必须限制在 §7 小节内：§8/§9/§10 的历史复核行含同形态文本（如 2026-11-25 行的
  // 「stop 22 / structure-limit 14 / review 0 / continue 2 不变」），切到文末会把历史
  // 记载当成最新审计行，导致实测分布一变就假红（2026-11-27 第六十轮实测踩中）。
  const from = text.indexOf('## 7.');
  const next = text.indexOf('\n## ', from + 1);
  const section7 = next < 0 ? text.slice(from) : text.slice(from, next);
  const claims = [...section7.matchAll(/stop (\d+)[^\n]{0,40}?structure-limit (\d+)[^\n]{0,40}?review (\d+)[^\n]{0,40}?continue (\d+)/g)];
  if (claims.length === 0) {
    console.error('\n§7 未找到分布声明，无法核对');
    process.exit(1);
  }

  const last = claims[claims.length - 1];
  const claimed = { stop: +last[1], 'structure-limit': +last[2], review: +last[3], continue: +last[4] };
  const mismatched = VERDICTS.filter((v) => claimed[v] !== tally[v]);
  if (mismatched.length > 0) {
    console.error('\n§7 最后一行声明的分布与实测不一致：');
    for (const v of mismatched) console.error(`  ${v}: 声明 ${claimed[v]}，实测 ${tally[v]}`);
    process.exit(1);
  }

  console.log('\n§7 分布声明与实测一致');
}
