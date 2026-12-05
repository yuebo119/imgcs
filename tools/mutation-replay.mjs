#!/usr/bin/env node
// 变异回放（任务 O-24）：源码级变异 + 跑测试 + 判 killed/survived + 自动恢复。
//
// 为什么不用 Stryker.NET：5.0.0 不支持 Microsoft.Testing.Platform（stryker-net#3094），
// 本仓测试项目是 xunit v3 + MTP。切到 VSTest 形态后变异体可以执行，但实测 172 个
// 变异体全部 Survived、测试发现数远少于实际（Abstractions 报 906 但 0 killed，
// Qoi 报 12 项却 375 个变异体全存活），属工具与 .NET 11 的兼容缺陷，不是配置可修。
//
// 本脚本做的是最小可信版本：按清单对指定源码做单点替换，跑一遍测试，看是否变红。
// 变红 = killed（测试有效）；仍绿 = survived（测试缺口）。每个变异体都恢复原文件，
// 恢复失败立即退出（不留脏工作树）。
//
// 用法：
//   node tools/mutation-replay.mjs                 跑全部清单
//   node tools/mutation-replay.mjs --list          只列出清单
//   node tools/mutation-replay.mjs --only <id>     只跑一个
//   node tools/mutation-replay.mjs --json          机器可读输出
//
// 退出码：0 全部 killed / 1 存在 survived / 2 用法或清单错误 / 3 恢复失败（工作树需人工检查）。
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
let MANIFEST = join(ROOT, 'tools', 'mutation-replay.json');

function usage() {
    console.error(`用法：
  node tools/mutation-replay.mjs [--list] [--only <id>] [--json] [--manifest <path>]

清单在 tools/mutation-replay.json：每条含 id、file、find、replace、reason、testFilter。
每个变异体跑完后文件自动恢复。`);
    process.exit(2);
}

function parseArgs(argv) {
    const options = { list: false, only: null, json: false, manifest: null };
    for (let i = 0; i < argv.length; i++) {
        switch (argv[i]) {
            case '--list':
                options.list = true;
                break;
            case '--only':
                if (i + 1 >= argv.length) usage();
                options.only = argv[++i];
                break;
            case '--json':
                options.json = true;
                break;
            case '--manifest':
                if (i + 1 >= argv.length) usage();
                options.manifest = argv[++i];
                break;
            case '--help':
            case '-h':
                usage();
                break;
            default:
                console.error(`未知参数：${argv[i]}`);
                usage();
        }
    }

    return options;
}

function loadManifest() {
    let entries;
    try {
        entries = JSON.parse(readFileSync(MANIFEST, 'utf8'));
    } catch (error) {
        console.error(`无法读取清单 ${MANIFEST}：${error.message}`);
        process.exit(2);
    }

    if (!Array.isArray(entries) || entries.length === 0) {
        console.error('清单为空或格式不是数组');
        process.exit(2);
    }

    for (const entry of entries) {
        for (const key of ['id', 'file', 'find', 'replace', 'reason']) {
            if (typeof entry[key] !== 'string' || entry[key].length === 0) {
                console.error(`清单项缺字段 ${key}：${JSON.stringify(entry)}`);
                process.exit(2);
            }
        }
    }

    return entries;
}

/**
 * 跑一次测试并分类结果（G-4）：pass / test-failed / compile-failed / timeout。
 * 只有 test-failed 才算 killed；编译失败与超时记 invalid，不能冒充「测试抓住了变异」。
 */
function runTests(testFilter) {
    const args = ['test', join(ROOT, 'tests', 'ImgCs.Tests', 'ImgCs.Tests.csproj'), '-c', 'Release', '--nologo'];
    if (testFilter) args.push('--filter', testFilter);
    try {
        execFileSync('dotnet', args, { cwd: ROOT, stdio: 'pipe', timeout: 600_000 });
        return 'pass';
    } catch (error) {
        if (error.code === 'ETIMEDOUT' || error.signal) return 'timeout';
        const output = `${String(error.stdout ?? '')}${String(error.stderr ?? '')}`;
        if (/error CS\d+/.test(output) || /生成失败|Build FAILED/.test(output)) return 'compile-failed';
        return 'test-failed';
    }
}

function applyMutation(entry) {
    const path = join(ROOT, entry.file);
    const original = readFileSync(path, 'utf8');
    const occurrences = original.split(entry.find).length - 1;
    if (occurrences !== 1) {
        return { ok: false, message: `find 文本命中 ${occurrences} 次（要求恰好 1 次）：${entry.file}` };
    }

    writeFileSync(path, original.replace(entry.find, entry.replace));
    return { ok: true, path, original };
}

function restore(path, original) {
    try {
        writeFileSync(path, original);
        return true;
    } catch {
        return false;
    }
}

const options = parseArgs(process.argv.slice(2));
if (options.manifest !== null) MANIFEST = options.manifest;
const entries = loadManifest();
const selected = options.only ? entries.filter((entry) => entry.id === options.only) : entries;

if (options.only && selected.length === 0) {
    console.error(`清单里没有 id=${options.only}`);
    process.exit(2);
}

if (options.list) {
    for (const entry of selected) {
        console.log(`${entry.id}\t${entry.file}\t${entry.reason}`);
    }

    process.exit(0);
}

// 基线必须绿：基线就红的话，killed 无从判定。
const baselineStatus = runTests(null);
if (baselineStatus !== 'pass') {
    console.error(`基线测试未通过（${baselineStatus}），无法判定变异体是否被杀。先修测试。`);
    process.exit(2);
}

const results = [];
for (const entry of selected) {
    const applied = applyMutation(entry);
    if (!applied.ok) {
        console.error(applied.message);
        process.exit(2);
    }

    let status;
    try {
        status = runTests(entry.testFilter ?? null);
    } finally {
        if (!restore(applied.path, applied.original)) {
            console.error(`恢复失败：${entry.file}（工作树需人工检查）`);
            process.exit(3);
        }
    }

    // 变异后仍绿 = survived（测试没抓住）；测试失败 = killed；
    // 编译失败或超时 = invalid：变异体没能进入测试执行，不能算 killed（G-4）。
    const outcome = status === 'pass' ? 'survived' : status === 'test-failed' ? 'killed' : 'invalid';
    results.push({ id: entry.id, file: entry.file, reason: entry.reason, status: outcome, detail: status });
    if (!options.json) {
        const label = { survived: 'SURVIVED', killed: 'KILLED  ', invalid: 'INVALID ' }[outcome];
        console.log(`${label}  ${entry.id}  ${entry.reason}${outcome === 'invalid' ? `（${status}）` : ''}`);
    }
}

// 恢复源码后重建测试产物：否则下一次 --no-build 跑到的还是变异体编出的 DLL（产物新鲜度）。
try {
    execFileSync('dotnet', ['build', join(ROOT, 'tests', 'ImgCs.Tests', 'ImgCs.Tests.csproj'), '-c', 'Release', '--nologo'], { cwd: ROOT, stdio: 'pipe', timeout: 300_000 });
} catch {
    console.error('警告：变异回放结束后重建失败，后续测试请先手动 build。');
}

if (options.json) {
    console.log(JSON.stringify(results, null, 2));
} else {
    const killed = results.filter((result) => result.status === 'killed').length;
    console.log(`\n变异体 ${results.length} 个，killed ${killed}，survived ${results.length - killed}`);
}

process.exit(results.every((result) => result.status === 'killed') ? 0 : 1);
