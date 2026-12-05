#!/usr/bin/env node
// 包面门禁（任务 O-23 / 审计 A-1 / F-4）：dotnet pack 只能产出三个入口包，
// 且每个包 lib/net11.0 下的 dll 清单必须精确（两包不得含同名程序集）。
// 用法：
//   node tools/pack-check.mjs            报告模式（打印包与 dll 清单）
//   node tools/pack-check.mjs --check    门禁模式（集合或清单不符 exit 1）
// 前置：Release 构建产物已存在（verify.sh 第 1 步先构建，故这里用 --no-build）。
import { mkdtempSync, readdirSync, readFileSync, rmSync, statSync } from 'node:fs';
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

/** 最小 ZIP 中央目录解析：只返回 lib/net11.0 下的 dll 文件名（nupkg 是标准 zip，无 zip64）。 */
function listPackageDlls(path) {
    const buffer = readFileSync(path);
    let eocd = -1;
    const stop = Math.max(0, buffer.length - 22 - 65536);
    for (let i = buffer.length - 22; i >= stop; i--) {
        if (buffer.readUInt32LE(i) === 0x06054b50) {
            eocd = i;
            break;
        }
    }

    if (eocd < 0) throw new Error(`EOCD 未找到：${path}`);

    const count = buffer.readUInt16LE(eocd + 10);
    let offset = buffer.readUInt32LE(eocd + 16);
    const dlls = [];
    for (let n = 0; n < count; n++) {
        if (buffer.readUInt32LE(offset) !== 0x02014b50) throw new Error(`中央目录损坏：${path}`);
        const nameLength = buffer.readUInt16LE(offset + 28);
        const extraLength = buffer.readUInt16LE(offset + 30);
        const commentLength = buffer.readUInt16LE(offset + 32);
        const name = buffer.toString('utf8', offset + 46, offset + 46 + nameLength).replace(/\\/g, '/');
        if (name.toLowerCase().startsWith('lib/net11.0/') && name.toLowerCase().endsWith('.dll')) {
            dlls.push(name.split('/').pop());
        }

        offset += 46 + nameLength + extraLength + commentLength;
    }

    return dlls.sort();
}

function codecAssemblies() {
    return readdirSync('src')
        .filter((name) => name.startsWith('ImgCs.Codecs.') && statSync(join('src', name)).isDirectory())
        .sort();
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

        const packages = new Map();
        for (const name of readdirSync(outDir).filter((entry) => entry.endsWith('.nupkg'))) {
            packages.set(packageIdFromFileName(name), join(outDir, name));
        }

        const actual = [...packages.keys()].sort();
        const expected = [...EXPECTED].sort();
        const problems = [];

        const missing = expected.filter((id) => !actual.includes(id));
        const extra = actual.filter((id) => !expected.includes(id));
        if (missing.length > 0) problems.push(`缺少包：${missing.join(', ')}`);
        if (extra.length > 0) problems.push(`多余包：${extra.join(', ')}（内部项目不应可打包）`);

        if (problems.length === 0) {
            const codecs = codecAssemblies();
            const facadeDlls = listPackageDlls(packages.get('ImgCs'));
            const abstractionsDlls = listPackageDlls(packages.get('ImgCs.Abstractions'));
            const imagingDlls = listPackageDlls(packages.get('ImgCs.Imaging'));

            if (!checkOnly) {
                console.log(`ImgCs lib: ${facadeDlls.join(', ') || '（空）'}`);
                console.log(`ImgCs.Abstractions lib: ${abstractionsDlls.join(', ') || '（空）'}`);
                console.log(`ImgCs.Imaging lib: ${imagingDlls.join(', ') || '（空）'}`);
            }

            // 入口包把内部实现一起投递：门面 + Core + 全部 Codecs。
            const expectedFacade = ['ImgCs.dll', 'ImgCs.Core.dll', ...codecs.map((name) => `${name}.dll`)].sort();
            const facadeSet = new Set(facadeDlls);
            for (const dll of expectedFacade) {
                if (!facadeSet.has(dll)) problems.push(`ImgCs 包缺少 ${dll}`);
            }

            for (const dll of facadeDlls) {
                if (!expectedFacade.includes(dll)) problems.push(`ImgCs 包含多余程序集：${dll}`);
            }

            // Abstractions 与 Imaging 各自只投递自己的程序集。
            if (abstractionsDlls.join(',') !== 'ImgCs.Abstractions.dll') {
                problems.push(`ImgCs.Abstractions 包内容不符：${abstractionsDlls.join(', ') || '（空）'}`);
            }

            if (imagingDlls.join(',') !== 'ImgCs.Imaging.dll') {
                problems.push(`ImgCs.Imaging 包内容不符：${imagingDlls.join(', ') || '（空）'}`);
            }

            // 两包不得含同名程序集（A-1：曾出现两个包各带一份 ImgCs.Primitives.dll）。
            const shared = facadeDlls.filter((dll) => imagingDlls.includes(dll));
            if (shared.length > 0) problems.push(`两个入口包含同名程序集：${shared.join(', ')}`);

            if (facadeDlls.some((dll) => dll.includes('Primitives'))) {
                problems.push('入口包含 ImgCs.Primitives.dll（程序集已合并进 Abstractions）');
            }
        }

        if (problems.length > 0) {
            for (const problem of problems) console.error(`包面违规：${problem}`);
            return 1;
        }

        console.log(`包面通过（恰好 ${actual.length} 个：${actual.join(', ')}；三包 dll 清单精确，无同名程序集）`);
        return 0;
    } finally {
        rmSync(outDir, { recursive: true, force: true });
    }
}

process.exit(main());
