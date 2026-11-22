#!/usr/bin/env bash
# NR-06 机械载体：对照实现名称不得出现在提交信息与源码/文档正文。
#
# 允许位置（docs/compliance.md CR-07）：许可声明（THIRD-PARTY-NOTICES.md）、
# 语料来源登记（docs/corpus-registry.md）、bench 树、tests 对拍、tools/aot-probe、
# 报告图表的一次性代称映射（tools/report-chart.mjs）。
# 例外：docs/compliance-log.md 是违规事件记录，名称是被记录的对象本身；
# tools/name-scan.sh 自身持有名称清单（检测器的规则表，属必需自引用）。
#
# 用法：bash tools/name-scan.sh    退出码 0 = 零命中
# 历史：2026-11-22 之前靠人工 grep，三次漏扫（范围锚在近期提交、只看 subject、只看 src/），
# 因此固化成脚本并接进 tools/verify.sh。扫描范围必须是 `git log --all`（全历史、含正文）。
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT" || exit 1

NAMES='ImageSharp|SixLabors|Sdcb|libwebp|Pillow|libjpeg-turbo|libtiff|Skia|stb_image'
FAIL=0

echo "== 提交信息（全历史，含正文）=="
MSG_HITS=$(git log --all --format=%B | grep -cE "$NAMES" || true)
if [ "${MSG_HITS:-0}" -ne 0 ]; then
    echo "命中 $MSG_HITS 行，涉及提交："
    git log --all --format='%h %s' | while read -r sha rest; do
        n=$(git log -1 --format=%B "$sha" | grep -cE "$NAMES" || true)
        [ "${n:-0}" -ne 0 ] && echo "  $sha $rest"
    done
    FAIL=1
else
    echo "零命中"
fi

echo "== 源码与文档正文 =="
BODY_HITS=$(git grep -nEI "$NAMES" -- \
    src docs tools perf-thresholds.md README.md AGENTS.md \
    ':!THIRD-PARTY-NOTICES.md' ':!docs/corpus-registry.md' ':!docs/compliance-log.md' \
    ':!tools/aot-probe' ':!tools/report-chart.mjs' ':!tools/name-scan.sh' || true)
if [ -n "$BODY_HITS" ]; then
    echo "$BODY_HITS"
    FAIL=1
else
    echo "零命中"
fi

if [ $FAIL -eq 0 ]; then
    echo "NR-06 扫描通过"
    exit 0
fi

echo "NR-06 扫描未通过：先按 CR-07 判断该位置是否允许，否则改为代称" >&2
exit 1
