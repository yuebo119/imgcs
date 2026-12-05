#!/usr/bin/env node
// 错误模型一致性门禁（ADR-024）。三套错误枚举共用一批通用概念，数值必须一致；
// 同一枚举内数值不得重复；旧名 BufferTooSmall 不得复活。
// 用法：node tools/error-model-check.mjs [--check]   未命中即 exit 1（仅 --check）
import { readFileSync } from 'node:fs';

const checkOnly = process.argv.includes('--check');

// 通用概念 → 约定数值。三套枚举出现这些名称时必须取同一值。
const COMMON = {
    None: 0,
    UnsupportedFeature: 4,
    DimensionTooLarge: 5,
    DestinationTooSmall: 6,
    InvalidArgument: 8,
};

const SOURCES = [
    { file: 'src/ImgCs.Abstractions/DecodeError.cs', type: 'DecodeError' },
    { file: 'src/ImgCs.Abstractions/EncodeError.cs', type: 'EncodeError' },
    { file: 'src/ImgCs.Imaging/ImagingTypes.cs', type: 'ProcessingError' },
];

function enumMembers(text, typeName) {
    const head = new RegExp(`\\benum\\s+${typeName}\\b[^{]*\\{`).exec(text);
    if (head === null) return null;
    let depth = 0;
    const start = head.index + head[0].length;
    let end = start;
    for (let i = start - 1; i < text.length; i++) {
        if (text[i] === '{') depth++;
        else if (text[i] === '}') {
            depth--;
            if (depth === 0) { end = i; break; }
        }
    }

    const body = text.slice(start, end);
    const members = [];
    const memberPattern = /^\s*([A-Za-z_]\w*)\s*=\s*(\d+)/gm;
    let m;
    while ((m = memberPattern.exec(body)) !== null) {
        members.push({ name: m[1], value: Number(m[2]) });
    }
    return members;
}

const problems = [];
const seen = [];

for (const { file, type } of SOURCES) {
    const text = readFileSync(file, 'utf8');
    const members = enumMembers(text, type);
    if (members === null) {
        problems.push(`${file}: 未找到 enum ${type}`);
        continue;
    }

    seen.push(`${type}: ${members.map((x) => `${x.name}=${x.value}`).join(', ')}`);

    const byValue = new Map();
    for (const { name, value } of members) {
        if (Object.hasOwn(COMMON, name) && COMMON[name] !== value) {
            problems.push(`${type}.${name} = ${value}，约定值 ${COMMON[name]}（ADR-024）`);
        }
        if (name === 'BufferTooSmall') {
            problems.push(`${type}.BufferTooSmall 已并入 DestinationTooSmall，不得复活`);
        }
        if (byValue.has(value)) {
            problems.push(`${type} 数值重复：${byValue.get(value)} 与 ${name} 都是 ${value}`);
        }
        byValue.set(value, name);
    }
}

if (problems.length === 0) {
    for (const line of seen) console.log(line);
    console.log('错误模型门禁通过：三套枚举通用概念数值一致');
    process.exit(0);
}

for (const p of problems) console.error(`  ${p}`);
console.error(`错误模型门禁失败：${problems.length} 项`);
process.exit(checkOnly ? 1 : 1);
