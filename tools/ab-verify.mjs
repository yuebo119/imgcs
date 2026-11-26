#!/usr/bin/env node
// 优化验证一条命令（ADR-009 决策 5）。
//
// 现状是「改一处内核后要手动跑段级探针、再跑端到端批、再手工比对阈值表」，每步都有已知陷阱：
// 段级探针的 9 轮窗口会落在 tier0（段值高估 1.6×，两次独立踩中）、端到端跨批漂移可达 2.6×、
// 死路索引与代码无链接。本脚本把这条路径收成一条命令与一份固定口径。
//
// 口径（ADR-004 修订与 perf-test-system v2 的既定形态）：
//   · 基线侧用 git worktree 检出，与当前工作树各自独立构建；
//   · 24 轮交替执行（偶数轮基线先跑、奇数轮当前先跑，抵消顺序带来的机器漂移），取末 6 轮中位；
//   · 噪声带 = 两侧末 6 轮的相对半极差与 2% 噪声门取大者；比值落在带内直接判「不可判定」，不报方向。
//
// 一处与 ADR 原文的实现偏差：ADR 写的是「同进程交替」。两个构建是两份同名程序集，
// 同一进程无法并存加载；此处退一步用「同一批次内进程级交替」（perf-test-system v2 的既定做法），
// 跨批漂移由交替顺序与末 6 轮中位控制。需要真正的同进程对照时，用 bench 里已有的
// `--kernel *-ab` 沙盒（同一构建内两种实现交替），它测的是形态选择而不是版本对照。
//
// 用法：
//   node tools/ab-verify.mjs --kernel crc32 [--baseline HEAD~1]
//   node tools/ab-verify.mjs --kernel jpeg-fdct --baseline main~3 --rounds 24 --tail 6
//   node tools/ab-verify.mjs --kernel crc32 --e2e JPEG --e2e-key jpeg-baseline
//   node tools/ab-verify.mjs --calibrate
//   node tools/ab-verify.mjs ... --json
//
// 退出码：0 有方向且方向可信 / 1 不可判定或参数错误 / 2 用法错误 / 3 校准失败。
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, unlinkSync } from 'node:fs';
import { dirname, join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const WORKTREE_ROOT = join(ROOT, '.ab-verify');
const DEFAULT_METRIC = String.raw`(-?\d+\.\d+)\s*ms`;
const NOISE_FLOOR = 0.02; // perf-thresholds / performance-plan 的 2% 噪声门

const IS_WINDOWS = process.platform === 'win32';
const EXE = IS_WINDOWS ? 'ImgCs.Benchmarks.exe' : 'ImgCs.Benchmarks.dll';

function usage() {
    console.error(`用法：
  node tools/ab-verify.mjs --kernel <名称> [--kernel-args "<参数>"] [--baseline <ref>]
                          [--rounds 24] [--tail 6] [--metric-regex <正则>] [--metric-line <行内子串>] [--metric-index <n>（0 = 第一处，-1 = 最后一处）]
                          [--e2e <格式>] [--e2e-key <键名子串>] [--e2e-rounds 3] [--e2e-full] [--json]
  node tools/ab-verify.mjs --calibrate [--rounds 24] [--tail 6] [--json]

口径：24 轮进程级交替、取末 6 轮中位；比值落在噪声带内判「不可判定」。
--calibrate 用已确认的 1.43× 改动（CRC32 去边界检查）验证工具能测出方向。`);
    process.exit(2);
}

function parseArgs(argv) {
    const options = {
        kernel: null,
        kernelArgs: '',
        baseline: 'HEAD~1',
        rounds: 24,
        tail: 6,
        metricRegex: DEFAULT_METRIC,
        metricLine: null,
        metricIndex: 0, // 探针多数把主度量放在第一处；打印多个数值时用 --metric-index 指定（-1 = 最后一处）
        e2e: null,
        e2eKey: null,
        e2eRounds: 3,
        e2eFull: false,
        json: false,
        calibrate: false,
    };

    for (let i = 0; i < argv.length; i++) {
        const arg = argv[i];
        const next = () => {
            if (i + 1 >= argv.length) usage();
            return argv[++i];
        };

        switch (arg) {
            case '--kernel':
                options.kernel = next();
                break;
            case '--kernel-args':
                options.kernelArgs = next();
                break;
            case '--baseline':
                options.baseline = next();
                break;
            case '--rounds':
                options.rounds = Number.parseInt(next(), 10);
                break;
            case '--tail':
                options.tail = Number.parseInt(next(), 10);
                break;
            case '--metric-regex':
                options.metricRegex = next();
                break;
            case '--metric-line':
                options.metricLine = next();
                break;
            case '--metric-index':
                options.metricIndex = Number.parseInt(next(), 10);
                break;
            case '--e2e':
                options.e2e = next();
                break;
            case '--e2e-key':
                options.e2eKey = next();
                break;
            case '--e2e-rounds':
                options.e2eRounds = Number.parseInt(next(), 10);
                break;
            case '--e2e-full':
                // 端到端一栏默认走 --quick（省时、只报方向）；需要判定档口径时加这个开关。
                options.e2eFull = true;
                break;
            case '--json':
                options.json = true;
                break;
            case '--calibrate':
                options.calibrate = true;
                break;
            default:
                console.error(`ab-verify: 未知参数 ${arg}`);
                usage();
        }
    }

    if (!options.calibrate && !options.kernel) usage();
    if (options.tail < 2 || options.tail > options.rounds) usage();
    if (options.e2eRounds < 1) usage();
    return options;
}

function git(args, cwd = ROOT) {
    return execFileSync('git', args, { cwd, encoding: 'utf8' }).trim();
}

function resolveCommit(ref) {
    return git(['rev-parse', '--verify', `${ref}^{commit}`]);
}

/** 保证某个提交的只读工作树存在，返回路径。 */
function ensureWorktree(ref) {
    const commit = resolveCommit(ref);
    const dir = join(WORKTREE_ROOT, `side-${commit.slice(0, 8)}`);
    if (!existsSync(join(dir, 'ImgCs.slnx'))) {
        mkdirSync(WORKTREE_ROOT, { recursive: true });
        git(['worktree', 'add', '--detach', dir, commit]);
    }

    return { dir, commit };
}

function build(tree) {
    const project = join(tree, 'bench', 'ImgCs.Benchmarks', 'ImgCs.Benchmarks.csproj');
    const result = spawnSync('dotnet', ['build', '-c', 'Release', project, '--nologo', '-v', 'quiet'], {
        cwd: tree,
        encoding: 'utf8',
        timeout: 15 * 60 * 1000,
        maxBuffer: 32 * 1024 * 1024,
    });
    if (result.status !== 0) {
        console.error(`ab-verify: 构建失败（${relative(ROOT, tree) || '.'}）`);
        console.error((result.stdout ?? '') + (result.stderr ?? ''));
        process.exit(3);
    }
}

function probePath(tree) {
    return join(tree, 'bench', 'ImgCs.Benchmarks', 'bin', 'Release', 'net11.0', EXE);
}

/** 跑一次探针，返回 stdout+stderr 全文。 */
function runProbe(tree, args) {
    const exe = probePath(tree);
    const [command, commandArgs] = IS_WINDOWS ? [exe, args] : ['dotnet', [exe, ...args]];
    const result = spawnSync(command, commandArgs, {
        cwd: tree,
        encoding: 'utf8',
        timeout: 10 * 60 * 1000,
        maxBuffer: 64 * 1024 * 1024,
    });
    const text = `${result.stdout ?? ''}${result.stderr ?? ''}`;
    if (result.status !== 0) {
        console.error(`ab-verify: 探针返回 ${result.status}（${relative(ROOT, tree) || '.'}）`);
        console.error(text.slice(-4000));
        process.exit(3);
    }

    return text;
}

function extractMetric(text, regex, index, lineFilter) {
    // --metric-line：先按行过滤再匹配。多个度量同屏的探针（如 crc32 打印三档尺寸 × 两种实现）
    // 用它锁定唯一目标行，比数「第几处匹配」稳。
    const source = lineFilter
        ? text.split(/\r?\n/).filter((line) => line.includes(lineFilter)).join('\n')
        : text;
    const matcher = new RegExp(regex, 'gm');
    const matches = [...source.matchAll(matcher)];
    if (matches.length === 0) {
        console.error(`ab-verify: 探针输出里匹配不到度量值（正则 ${regex}${lineFilter ? `，行过滤 "${lineFilter}"` : ''}）`);
        console.error(text.slice(-2000));
        process.exit(3);
    }

    const chosen = index < 0 ? matches[matches.length - 1] : matches[index];
    if (!chosen) {
        console.error(`ab-verify: --metric-index ${index} 越界（共 ${matches.length} 个匹配）`);
        process.exit(3);
    }

    return Number.parseFloat(chosen[1]);
}

function median(values) {
    const sorted = [...values].sort((left, right) => left - right);
    const middle = Math.floor(sorted.length / 2);
    return sorted.length % 2 === 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
}

/** 末 N 轮的相对半极差：噪声带的实测来源。 */
function relativeHalfRange(values) {
    const center = median(values);
    if (center === 0) return 0;
    return (Math.max(...values) - Math.min(...values)) / 2 / center;
}

function verdict(ratio, band) {
    if (Math.abs(ratio - 1) <= band) return { decidable: false, label: '不可判定（比值落在噪声带内）' };
    return ratio < 1
        ? { decidable: true, label: `当前更快 ${(1 / ratio).toFixed(2)}×` }
        : { decidable: true, label: `当前更慢 ${ratio.toFixed(2)}×` };
}

/**
 * 核心：两侧各自构建后进程级交替跑 rounds 轮，取末 tail 轮中位。
 * baselineSide/currentSide 是 { label, dir }。
 */
function measure(options, baselineSide, currentSide) {
    console.log(`ab-verify: 基线 ${baselineSide.label}（${baselineSide.commit.slice(0, 8)}） ↔ 当前 ${currentSide.label}`);
    console.log(`ab-verify: 构建两侧…`);
    build(baselineSide.dir);
    build(currentSide.dir);

    const probeArgs = ['--kernel', options.kernel];
    if (options.kernelArgs) probeArgs.push(...options.kernelArgs.split(/\s+/).filter(Boolean));

    const baselineSamples = [];
    const currentSamples = [];
    for (let round = 0; round < options.rounds; round++) {
        const baselineFirst = round % 2 === 0;
        const run = (tree) =>
            extractMetric(runProbe(tree, probeArgs), options.metricRegex, options.metricIndex, options.metricLine);
        if (baselineFirst) {
            baselineSamples.push(run(baselineSide.dir));
            currentSamples.push(run(currentSide.dir));
        } else {
            currentSamples.push(run(currentSide.dir));
            baselineSamples.push(run(baselineSide.dir));
        }

        process.stdout.write(`\r ab-verify: ${round + 1}/${options.rounds} 轮`);
    }

    process.stdout.write('\n');
    const tailBaseline = baselineSamples.slice(-options.tail);
    const tailCurrent = currentSamples.slice(-options.tail);
    const baselineMedian = median(tailBaseline);
    const currentMedian = median(tailCurrent);
    const ratio = currentMedian / baselineMedian;
    const band = Math.max(relativeHalfRange(tailBaseline), relativeHalfRange(tailCurrent), NOISE_FLOOR);

    return {
        kernel: options.kernel,
        baseline: { commit: baselineSide.commit, medianMs: baselineMedian, tail: tailBaseline },
        current: { commit: currentSide.commit, medianMs: currentMedian, tail: tailCurrent },
        ratio,
        band,
        ...verdict(ratio, band),
    };
}

/**
 * 端到端一栏：两侧交替跑 `--matrix <w> <h> --format X --quick [键名过滤]`，解析 ours= 列。
 * 端到端单轮成本远高于段级，默认只跑 3 轮，噪声带按实测半极差与 2% 取大者。
 */
function measureEndToEnd(options, baselineSide, currentSide) {
    const keyFilter = options.e2eKey;
    const matrixArgs = ['--matrix', '1920', '1080', '--format', options.e2e];
    if (!options.e2eFull) matrixArgs.push('--quick');
    if (keyFilter) matrixArgs.push(keyFilter);

    // 矩阵判定行形态：`BMP@1920x1080 dec | ours 2.28 ms | ref 1.96 ms | ratio 1.162`
    const linePattern = /^(\S+)\s+(dec|enc)\s+\|\s+ours\s+([\d.]+)\s+ms\s+\|\s+ref\s+([\d.]+)\s+ms\s+\|\s+ratio\s+([\d.]+)/;
    const collect = (text) => {
        const collected = new Map();
        for (const line of text.split(/\r?\n/)) {
            const match = linePattern.exec(line);
            if (!match) continue;
            collected.set(`${match[1]} ${match[2]}`, Number.parseFloat(match[3]));
        }

        return collected;
    };

    // --matrix 会把结果写进 <tree>/bench/results/。端到端一栏只是方向探测，产物不是入库数据，
    // 每次跑完按输出里的 written 行删掉，避免污染工作树。
    const windowsSeparator = String.fromCharCode(92);
    const runMatrix = (tree) => {
        const text = runProbe(tree, matrixArgs);
        const written = /written\s+(\S+\.json)/.exec(text);
        if (written) {
            const relativePath = written[1].split(windowsSeparator).join('/');
            const path = join(tree, relativePath);
            if (existsSync(path)) unlinkSync(path);
        }

        return text;
    };

    const baselineRuns = [];
    const currentRuns = [];
    for (let round = 0; round < options.e2eRounds; round++) {
        const baselineFirst = round % 2 === 0;
        if (baselineFirst) {
            baselineRuns.push(collect(runMatrix(baselineSide.dir)));
            currentRuns.push(collect(runMatrix(currentSide.dir)));
        } else {
            currentRuns.push(collect(runMatrix(currentSide.dir)));
            baselineRuns.push(collect(runMatrix(baselineSide.dir)));
        }
    }

    const rows = [];
    for (const key of baselineRuns[0].keys()) {
        const baselineValues = baselineRuns.map((run) => run.get(key)).filter((value) => value !== undefined);
        const currentValues = currentRuns.map((run) => run.get(key)).filter((value) => value !== undefined);
        if (baselineValues.length === 0 || currentValues.length === 0) continue;

        const baselineMedian = median(baselineValues);
        const currentMedian = median(currentValues);
        const ratio = currentMedian / baselineMedian;
        // 端到端一栏的噪声底取 5%：判定批的跨批漂移可达数倍（.ai/state.md），单键 2–3 ms 的
        // 相对半极差在小样本下会低估噪声。这一栏只报方向，不进 perf-thresholds 判定表。
        const band = Math.max(relativeHalfRange(baselineValues), relativeHalfRange(currentValues), NOISE_FLOOR * 2.5);
        const sampleNote = baselineValues.length < 3 ? '（样本 <3 轮，仅参考）' : '';
        rows.push({ key, baselineMs: baselineMedian, currentMs: currentMedian, ratio, band, ...verdict(ratio, band), sampleNote });
    }

    return rows;
}

function printReport(result, e2eRows) {
    console.log('');
    console.log('================ ab-verify ================');
    console.log(`段级 ${result.kernel}`);
    console.log(
        `  基线 ${result.baseline.medianMs.toFixed(4)} ms（末 ${result.baseline.tail.length} 轮）` +
            ` ↔ 当前 ${result.current.medianMs.toFixed(4)} ms`,
    );
    console.log(`  比值 ${result.ratio.toFixed(4)}  噪声带 ±${(result.band * 100).toFixed(2)}%  ⇒ ${result.label}`);
    if (result.band > 0.05) {
        console.log('  注意：噪声带超过 5%，机器当前不安静；方向结论请在两批同向后采信（perf-test-system 5.x）。');
    }

    if (e2eRows && e2eRows.length > 0) {
        console.log('端到端（--quick 口径，不进判定表，只用于同批方向）');
        for (const row of e2eRows) {
            console.log(
                `  ${row.key.padEnd(34)} 基线 ${row.baselineMs.toFixed(2)} ms ↔ 当前 ${row.currentMs.toFixed(2)} ms` +
                    `  比值 ${row.ratio.toFixed(3)} ±${(row.band * 100).toFixed(1)}%  ⇒ ${row.label}${row.sampleNote ?? ''}`,
            );
        }
    }

    console.log('==========================================');
}

const options = parseArgs(process.argv.slice(2));
const started = Date.now();

if (options.calibrate) {
    // 校准用例：86d7942「CRC32 去掉每轮 Slice 边界检查，1.43×」是已确认的正收益改动。
    // 断言工具能测出当前（改动后）明显快于基线（改动前），否则固定口径本身不可信。
    const anchor = '86d7942';
    options.kernel = 'crc32';
    // 该探针打印三档尺寸 × 两种实现：锁 8.3 MB 行的「切片 by-16」（走 Update 的生产路径）。
    options.metricLine ??= '8299611 B';
    options.metricIndex = 0;
    const baselineSide = { ...ensureWorktree(`${anchor}^`), label: `${anchor}^（CRC 改动前）` };
    const currentSide = { ...ensureWorktree(anchor), label: `${anchor}（CRC 改动后）` };
    const result = measure(options, baselineSide, currentSide);
    printReport(result, null);

    // 判据只要求「测出方向且超出噪声带」：幅度本身不作门槛——同一改动的绝对值跨批漂移可达 2.6×，
    // 拿台账上的 1.43× 去卡本机会把机器差异读成工具失效。
    const passed = result.decidable && result.ratio <= 0.95;
    console.log(
        passed
            ? `ab-verify 校准通过：测得 CRC 段降幅 ${((1 - result.ratio) * 100).toFixed(0)}%（1/${result.ratio.toFixed(2)}，方向与预期一致）`
            : `ab-verify 校准失败：比值 ${result.ratio.toFixed(3)}，预期明显小于 1（已知正收益改动）`,
    );
    if (options.json) {
        console.log(JSON.stringify({ mode: 'calibrate', passed, result }, null, 2));
    }

    process.exit(passed ? 0 : 3);
}

const baselineSide = { ...ensureWorktree(options.baseline), label: options.baseline };
const currentSide = { dir: ROOT, commit: resolveCommit('HEAD'), label: 'HEAD（工作树）' };
const result = measure(options, baselineSide, currentSide);
const e2eRows = options.e2e ? measureEndToEnd(options, baselineSide, currentSide) : null;
printReport(result, e2eRows);

console.log(`ab-verify: 用时 ${((Date.now() - started) / 1000).toFixed(1)}s`);
if (options.json) {
    console.log(JSON.stringify({ mode: 'kernel', result, e2e: e2eRows }, null, 2));
}

// 只有「可判定 + 有方向」才返回 0：不可判定在 CI 里不能当通过。
process.exit(result.decidable ? 0 : 1);
