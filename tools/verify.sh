#!/usr/bin/env bash
# 验证入口（T-M0-14）：一条命令串起构建、测试、架构测试、AOT、EPSL 对账与 bench 自检。
# 用法：
#   bash tools/verify.sh                 全量
#   bash tools/verify.sh --format jpeg   该格式的 DoD 子集（对拍/截断/畸形/分配/AOT 用例）
#   bash tools/verify.sh --fast          跳过 AOT 与对账之外的耗时步骤（仍跑构建与测试）
# 退出码：任一步失败为非 0；AOT 因环境缺 MSVC 而无法链接时记为 SKIP（见 perf-budgets 4.1）。
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT" || exit 1

FORMAT=""
FAST=0
while [ $# -gt 0 ]; do
    case "$1" in
        --format) FORMAT="${2:-}"; shift 2 ;;
        --fast) FAST=1; shift ;;
        *) echo "未知参数：$1" >&2; exit 2 ;;
    esac
done

LOG_DIR="bench/logs"
mkdir -p "$LOG_DIR" "$(dirname "$0")/../bench/reports"
STAMP="$(date +%Y%m%d-%H%M%S)"
FAILURES=0
SKIPS=0
declare -a SUMMARY

step_start() { STEP_NAME="$1"; STEP_T0=$(date +%s); echo; echo "== $1 =="; }
step_end() {
    local status="$1"
    local elapsed=$(( $(date +%s) - STEP_T0 ))
    SUMMARY+=("$(printf '%-34s %-6s %ss' "$STEP_NAME" "$status" "$elapsed")")
    [ "$status" = "FAIL" ] && FAILURES=$((FAILURES + 1))
    [ "$status" = "SKIP" ] && SKIPS=$((SKIPS + 1))
    echo "-- $STEP_NAME: $status (${elapsed}s)"
}

# 1) Release 构建
step_start "构建（Release）"
dotnet build -c Release >"$LOG_DIR/verify-build-$STAMP.log" 2>&1
BUILD_EXIT=$?
[ $BUILD_EXIT -eq 0 ] && step_end OK || { tail -20 "$LOG_DIR/verify-build-$STAMP.log"; step_end FAIL; }

# 2) 全部测试
if [ $BUILD_EXIT -eq 0 ]; then
    step_start "测试（dotnet test）"
    if [ -n "$FORMAT" ]; then
        FILTER_ARGS=(--filter "Category=$FORMAT")
        STEP_NAME="测试（$FORMAT 子集）"
    else
        FILTER_ARGS=()
    fi
    dotnet test -c Release --no-build "${FILTER_ARGS[@]}" >"$LOG_DIR/verify-test-$STAMP.log" 2>&1
    TEST_EXIT=$?
    if [ $TEST_EXIT -eq 0 ]; then
        grep -E "总计|失败:|成功:" "$LOG_DIR/verify-test-$STAMP.log" | tail -3
        step_end OK
    elif [ -n "$FORMAT" ] && grep -q "没有发现测试\|No test" "$LOG_DIR/verify-test-$STAMP.log"; then
        echo "该格式用例尚未接入：$FORMAT"
        step_end FAIL
    else
        tail -25 "$LOG_DIR/verify-test-$STAMP.log"
        step_end FAIL
    fi
fi

# 3) 架构测试（与全量测试重复，但作为独立门禁单独报告）
if [ $BUILD_EXIT -eq 0 ] && [ -z "$FORMAT" ]; then
    step_start "架构测试（依赖方向）"
    dotnet test tests/ImgCs.ArchitectureTests -c Release --no-build >"$LOG_DIR/verify-arch-$STAMP.log" 2>&1
    ARCH_EXIT=$?
    [ $ARCH_EXIT -eq 0 ] && step_end OK || { tail -20 "$LOG_DIR/verify-arch-$STAMP.log"; step_end FAIL; }
fi

# 4) AOT 发布与探针
AOT_STATE="SKIP"
if [ $FAST -eq 0 ]; then
    step_start "AOT 发布与探针"
    AOT_LOG="$LOG_DIR/verify-aot-$STAMP.log"
    dotnet publish tools/aot-probe/ImgCs.AotProbe -c Release -r win-x64 -p:PublishAot=true >"$AOT_LOG" 2>&1
    AOT_EXIT=$?
    if [ $AOT_EXIT -eq 0 ]; then
        PROBE_EXE="tools/aot-probe/ImgCs.AotProbe/bin/Release/net11.0/win-x64/publish/ImgCs.AotProbe.exe"
        if timeout 120 "$PROBE_EXE" >>"$AOT_LOG" 2>&1; then
            AOT_STATE="OK"
            step_end OK
        else
            AOT_STATE="FAIL"
            tail -10 "$AOT_LOG"
            step_end FAIL
        fi
    elif grep -qE "vswhere.exe failed to locate Visual Studio|VC.Tools.x86.x64" "$AOT_LOG"; then
        echo "环境缺少 MSVC 链接器，AOT 链接阶段跳过（结论见 bench/reports/aot-probe-*.md 与 perf-budgets 4.1）"
        step_end SKIP
    else
        AOT_STATE="FAIL"
        tail -10 "$AOT_LOG"
        step_end FAIL
    fi
else
    echo "== AOT 发布与探针 ==（--fast 跳过）"
fi

# 5) EPSL 对账
if [ $FAST -eq 0 ]; then
    step_start "EPSL 对账（eps-perf-check）"
    node "$HOME/.zcode/scripts/eps-perf-check.mjs" --project . >"$LOG_DIR/verify-eps-$STAMP.log" 2>&1
    EPS_EXIT=$?
    if [ $EPS_EXIT -eq 0 ]; then
        grep -E "结果：|基准类数|基准类接入" "$LOG_DIR/verify-eps-$STAMP.log" | tail -4
        step_end OK
    else
        tail -20 "$LOG_DIR/verify-eps-$STAMP.log"
        step_end FAIL
    fi
fi

# 6) bench 自检四项
if [ $BUILD_EXIT -eq 0 ]; then
    step_start "bench 自检四项"
    dotnet run -c Release --no-build --project bench/ImgCs.Benchmarks -- --selfcheck all >"$LOG_DIR/verify-selfcheck-$STAMP.log" 2>&1
    SC_EXIT=$?
    grep -E "^\[selfcheck|自检四项" "$LOG_DIR/verify-selfcheck-$STAMP.log" | tail -6
    [ $SC_EXIT -eq 0 ] && step_end OK || step_end FAIL
fi

# 7) AOT 产物跑 bench 自检（AOT 链路可用时才有意义）
if [ $FAST -eq 0 ] && [ "$AOT_STATE" = "OK" ]; then
    step_start "AOT 产物跑 bench 自检"
    BENCH_AOT_LOG="$LOG_DIR/verify-bench-aot-$STAMP.log"
    if dotnet publish bench/ImgCs.Benchmarks -c Release -r win-x64 -p:PublishAot=true >"$BENCH_AOT_LOG" 2>&1; then
        BENCH_EXE="bench/ImgCs.Benchmarks/bin/Release/net11.0/win-x64/publish/ImgCs.Benchmarks.exe"
        timeout 300 "$BENCH_EXE" --selfcheck all >>"$BENCH_AOT_LOG" 2>&1
        [ $? -eq 0 ] && step_end OK || step_end FAIL
    else
        tail -10 "$BENCH_AOT_LOG"
        step_end FAIL
    fi
elif [ $FAST -eq 0 ]; then
    echo "== AOT 产物跑 bench 自检 ==（AOT 链路不可用，跳过）"
fi

echo
echo "================ 汇总 ================"
for line in "${SUMMARY[@]}"; do echo "$line"; done
echo "--------------------------------------"
echo "失败 $FAILURES 步，跳过 $SKIPS 步，日志目录 $LOG_DIR（时间戳 $STAMP）"
[ $FAILURES -eq 0 ] || exit 1
exit 0
