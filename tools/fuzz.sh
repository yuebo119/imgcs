#!/usr/bin/env bash
# 模糊测试入口（T-M1-11）：对合法样本做随机变异并连续解码，统计路径与未处理异常。
# 用法：bash tools/fuzz.sh <格式> <时长>，例如 bash tools/fuzz.sh jpeg 30m
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT" || exit 1

FORMAT="${1:-}"
DURATION="${2:-1m}"
if [ -z "$FORMAT" ]; then
    echo "用法：bash tools/fuzz.sh <格式> <时长，如 30m/90s>" >&2
    exit 2
fi

case "$DURATION" in
    *m) MINUTES="${DURATION%m}" ;;
    *s) MINUTES="$(awk -v s="${DURATION%s}" 'BEGIN { printf "%.4f", s / 60 }')" ;;
    *) echo "无法识别的时长：$DURATION（用 30m 或 90s）" >&2; exit 2 ;;
esac

echo "fuzz 格式=$FORMAT 时长=$DURATION"
dotnet run -c Release --project bench/ImgCs.Benchmarks -- --fuzz "$FORMAT" "$MINUTES"
