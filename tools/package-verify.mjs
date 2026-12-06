#!/usr/bin/env node
// 发布产物校验：三个 nupkg 的版本、包内 README/许可文件、repository commit 与发布提交一致。
// 用法：
//   node tools/package-verify.mjs --dir artifacts/v0.1.0 --version 0.1.0
//   node tools/package-verify.mjs --dir artifacts/v0.1.0 --version 0.1.0 --commit <sha>
// 默认用当前 HEAD 作为期望提交；任一不符 exit 1。
// 动机：dotnet pack 会复用 obj 缓存，改文档后重打包可能仍指向旧提交（已实际发生一次）。
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { spawnSync } from 'node:child_process';
import { inflateRawSync } from 'node:zlib';

const args = process.argv.slice(2);
function arg(name) {
    const i = args.indexOf(name);
    return i >= 0 ? args[i + 1] : undefined;
}

const dir = arg('--dir');
const version = arg('--version');
if (!dir || !version) {
    console.error('用法：node tools/package-verify.mjs --dir artifacts/vX.Y.Z --version X.Y.Z [--commit <sha>]');
    process.exit(2);
}

let expectedCommit = arg('--commit');
if (!expectedCommit) {
    const head = spawnSync('git', ['rev-parse', 'HEAD'], { encoding: 'utf8' });
    if (head.status !== 0) {
        console.error('无法读取 HEAD 提交；用 --commit 显式指定');
        process.exit(2);
    }
    expectedCommit = head.stdout.trim();
}

const EXPECTED = ['ImgCs', 'ImgCs.Abstractions', 'ImgCs.Imaging'];
const REQUIRED_FILES = ['README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md'];

/** 最小 ZIP 解析：返回 [name, 解压后文本] 列表，只覆盖 nupkg 用到的 stored/deflate。 */
function readZipEntries(path) {
    const b = readFileSync(path);
    let eocd = -1;
    const stop = Math.max(0, b.length - 22 - 65536);
    for (let i = b.length - 22; i >= stop; i--) {
        if (b.readUInt32LE(i) === 0x06054b50) {
            eocd = i;
            break;
        }
    }
    if (eocd < 0) throw new Error(`EOCD 未找到：${path}`);

    const count = b.readUInt16LE(eocd + 10);
    let offset = b.readUInt32LE(eocd + 16);
    const entries = [];
    for (let n = 0; n < count; n++) {
        if (b.readUInt32LE(offset) !== 0x02014b50) throw new Error(`中央目录损坏：${path}`);
        const method = b.readUInt16LE(offset + 10);
        const compressedSize = b.readUInt32LE(offset + 20);
        const nameLength = b.readUInt16LE(offset + 28);
        const extraLength = b.readUInt16LE(offset + 30);
        const commentLength = b.readUInt16LE(offset + 32);
        const localOffset = b.readUInt32LE(offset + 42);
        const name = b.toString('utf8', offset + 46, offset + 46 + nameLength).replace(/\\/g, '/');

        const localNameLength = b.readUInt16LE(localOffset + 26);
        const localExtraLength = b.readUInt16LE(localOffset + 28);
        const dataStart = localOffset + 30 + localNameLength + localExtraLength;
        const raw = b.subarray(dataStart, dataStart + compressedSize);
        const data = method === 8 ? inflateRawSync(raw) : raw;

        entries.push({ name, data });
        offset += 46 + nameLength + extraLength + commentLength;
    }
    return entries;
}

function text(entries, name) {
    const entry = entries.find((e) => e.name === name);
    return entry ? entry.data.toString('utf8') : undefined;
}

const packages = existsSync(dir)
    ? readdirSync(dir).filter((name) => name.endsWith('.nupkg')).sort()
    : [];
const failures = [];

if (packages.length !== EXPECTED.length) {
    failures.push(`包数量 ${packages.length}，期望 ${EXPECTED.length}：${packages.join(', ') || '（空）'}`);
}

for (const id of EXPECTED) {
    const file = `${id}.${version}.nupkg`;
    if (!packages.includes(file)) {
        failures.push(`缺少 ${file}`);
        continue;
    }

    const entries = readZipEntries(join(dir, file));
    const nuspecName = entries.map((e) => e.name).find((name) => name.endsWith('.nuspec'));
    const nuspec = nuspecName ? text(entries, nuspecName) : '';
    if (!nuspec) {
        failures.push(`${file}：没有 nuspec`);
        continue;
    }

    const idMatch = nuspec.match(/<id>([^<]+)<\/id>/);
    if (!idMatch || idMatch[1] !== id) failures.push(`${file}：包 ID 为 ${idMatch?.[1] ?? '（缺失）'}，期望 ${id}`);

    const versionMatch = nuspec.match(/<version>([^<]+)<\/version>/);
    if (!versionMatch || versionMatch[1] !== version) {
        failures.push(`${file}：版本为 ${versionMatch?.[1] ?? '（缺失）'}，期望 ${version}`);
    }

    const commitMatch = nuspec.match(/<repository[^>]*\bcommit="([0-9a-f]+)"/);
    if (!commitMatch) {
        failures.push(`${file}：nuspec 缺少 repository commit`);
    } else if (commitMatch[1] !== expectedCommit) {
        failures.push(`${file}：repository commit 为 ${commitMatch[1].slice(0, 8)}，期望 ${expectedCommit.slice(0, 8)}（obj 缓存旧提交，需 --no-incremental 重建后重打包）`);
    }

    for (const required of REQUIRED_FILES) {
        if (!entries.some((e) => e.name === required)) failures.push(`${file}：包内缺少 ${required}`);
    }

    if (!entries.some((e) => e.name.startsWith('lib/net11.0/') && e.name.endsWith('.dll'))) {
        failures.push(`${file}：lib/net11.0 下没有 dll`);
    }
}

if (failures.length > 0) {
    console.error('包产物校验失败：');
    for (const failure of failures) console.error(`  - ${failure}`);
    process.exit(1);
}

console.log(`包产物校验通过：${packages.length} 个包，版本 ${version}，repository commit ${expectedCommit.slice(0, 8)}`);
