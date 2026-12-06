#!/usr/bin/env bash
# NR-06 机械载体：对照实现名称不得出现在提交信息与源码/文档正文。
#
# 允许位置（docs/compliance.md CR-07）：许可声明（THIRD-PARTY-NOTICES.md）、
# 语料来源登记（docs/corpus-registry.md）、bench 树、tests 对拍、tools/aot-probe、
# 报告图表的一次性代称映射（tools/report-chart.mjs）。
# 例外：docs/compliance-log.md 是违规事件记录，名称是被记录的对象本身；
# tools/forbidden-names.txt 是名单单一事实源（检测器的规则表，属必需自引用）。
#
# 用法：bash tools/name-scan.sh    退出码 0 = 零命中
# 历史：2026-11-22 之前靠人工 grep，三次漏扫（范围锚在近期提交、只看 subject、只看 src/），
# 因此固化成脚本并接进 tools/verify.sh。
# 扫描范围：提交信息取 `git log --all --format=%B` 全历史；正文只取当前树
# （src docs tools perf-thresholds.md README.md AGENTS.md perf-falsified-index.json，排除 CR-07 允许文件）。
# 不覆盖：历史 blob 中的文档正文与 bench/tests 树。历史 blob 需用全量 diff 另查
# （2026-12-06 发布前审计用过此法，方法见交付报告；bench/tests 属 CR-07 允许位置，不在本脚本范围）。
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT" || exit 1

LIST="tools/forbidden-names.txt"
if [ ! -f "$LIST" ]; then
    echo "缺少名单文件 $LIST" >&2
    exit 2
fi
NAMES="$(grep -vE '^[[:space:]]*(#|$)' "$LIST" | paste -sd'|' -)"
if [ -z "$NAMES" ]; then
    echo "名单文件 $LIST 为空" >&2
    exit 2
fi

# 预防层自检：提交时钩子是否已安装（未装则只有事后扫描，拦不住新提交）。
HOOKS_PATH="$(git config --get core.hooksPath 2>/dev/null || true)"
if [ "$HOOKS_PATH" != "tools/githooks" ]; then
    echo "警告：core.hooksPath 未指向 tools/githooks，提交时无拦截（安装：git config core.hooksPath tools/githooks）"
fi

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
# README 性能节的对照代称映射按 CR-07 允许；扫描前剔除标记区段，其余 README 正文照常扫描。
README_SCAN="$(mktemp)"
awk '
    /<!-- name-scan: allowed start -->/ { skip = 1; next }
    /<!-- name-scan: allowed end -->/ { skip = 0; next }
    !skip { print "README.md:" NR ":" $0 }
' README.md > "$README_SCAN"
BODY_HITS=$(
    { git grep -nEI "$NAMES" -- \
        src docs tools perf-thresholds.md AGENTS.md perf-falsified-index.json \
        ':!THIRD-PARTY-NOTICES.md' ':!docs/corpus-registry.md' ':!docs/compliance-log.md' \
        ':!tools/aot-probe' ':!tools/report-chart.mjs' ':!tools/forbidden-names.txt' || true
      grep -EI "$NAMES" "$README_SCAN" || true
    }
)
rm -f "$README_SCAN"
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
