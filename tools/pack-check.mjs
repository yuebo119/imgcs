#!/usr/bin/env node
// 包面门禁（任务 O-23）：dotnet pack 只能产出三个入口包。
// 多一个包（内部实现被误设 IsPackable=true）或少一个包（入口包丢失）都 exit 1。
// 用法：
//   node tools/pack-check.mjs            报告模式（打印实际包清单）
//   node tools/pack-check.mjs --check    门禁模式（集合不符 exit 1）
// 前置：Release 构建产物已存在（verify.sh 第 1 步先构建，故这里用 --no-build）。
import { mkdtempSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { spawnSync } from 'node:child_process';

const checkOnly = process.argv.includes('--check');
const EXPECTED = ['ImgCs', 'ImgCs.Abstractions', 'ImgCs.Imaging'];

// 包文件名形如 ImgCs.1.0.0.nupkg 或 ImgCs.1.0.0-test1.nupkg；包 ID 是去掉版本后缀。
function packageIdFromFileName(fileName) {
    const stem = fileName.slice(0, -'.nupkg'.length);
    return stem.replace(/\.\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/, '');
}

function main() {
    const outDir = mkdtempSync(join(tmpdir(), 'imgcs-pack-check-'));
    try {
        const result = spawnSync('dotnet', ['pack', '-c', 'Release', '--no-build', '-o', outDir], {
            encoding: 'utf8',
            shell: false,
        });
        if (result.status !== 0) {
            console.error('pack-check：dotnet pack 失败');
            console.error((result.stdout || '') + (result.stderr || ''));
            return 1;
        }

        const actual = readdirSync(outDir)
            .filter((name) => name.endsWith('.nupkg'))
            .map(packageIdFromFileName)
            .sort();
        const expected = [...EXPECTED].sort();

        if (!checkOnly) {
            console.log(`实际包（${actual.length}）：${actual.join(', ') || '（无）'}`);
            console.log(`期望包（${expected.length}）：${expected.join(', ')}`);
        }

        const missing = expected.filter((id) => !actual.includes(id));
        const extra = actual.filter((id) => !expected.includes(id));
        if (missing.length > 0 || extra.length > 0) {
            if (missing.length > 0) console.error(`缺少包：${missing.join(', ')}`);
            if (extra.length > 0) console.error(`多余包：${extra.join(', ')}（内部项目不应可打包）`);
            return 1;
        }

        console.log(`包面通过（恰好 ${actual.length} 个：${actual.join(', ')}）`);
        return 0;
    } finally {
        rmSync(outDir, { recursive: true, force: true });
    }
}

process.exit(main());
