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
    # 本机的 VS 未注册到 vswhere，但 MSVC 与 Windows SDK 齐全：source env.sh
    # 导出 PATH/INCLUDE/LIB（LIB 必须与 publish 同环境链，否则 LNK1181）。
    AOT_ENV_ARG=""
    # shellcheck disable=SC1091
    if source tools/aot-probe/env.sh; then
        AOT_ENV_ARG="$AOT_ENV_ARG"
    fi
    dotnet publish tools/aot-probe/ImgCs.AotProbe -c Release -r win-x64 -p:PublishAot=true $AOT_ENV_ARG >"$AOT_LOG" 2>&1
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

# 6) bench 自检五项
if [ $BUILD_EXIT -eq 0 ]; then
    step_start "bench 自检五项"
    dotnet run -c Release --no-build --project bench/ImgCs.Benchmarks -- --selfcheck all >"$LOG_DIR/verify-selfcheck-$STAMP.log" 2>&1
    SC_EXIT=$?
    grep -E "^\[selfcheck|自检五项" "$LOG_DIR/verify-selfcheck-$STAMP.log" | tail -6
    [ $SC_EXIT -eq 0 ] && step_end OK || step_end FAIL
fi

# 7) NR-06 名称扫描（确定性检查：提交信息全历史正文 + 源码/文档正文；允许位置见 CR-07）
step_start "NR-06 名称扫描"
bash tools/name-scan.sh >"$LOG_DIR/verify-namescan-$STAMP.log" 2>&1
NS_EXIT=$?
if [ $NS_EXIT -eq 0 ]; then
    grep -E "零命中|扫描通过" "$LOG_DIR/verify-namescan-$STAMP.log" | tail -3
    step_end OK
else
    tail -20 "$LOG_DIR/verify-namescan-$STAMP.log"
    step_end FAIL
fi

# 8) 内核登记表校验（ADR-009 验证体系 V5）：文件头合法 + BL 编号可查 + 登记表与源码一致
step_start "内核登记校验（kernel-index）"
node tools/kernel-index.mjs --check >"$LOG_DIR/verify-kernel-index-$STAMP.log" 2>&1
KI_EXIT=$?
if [ $KI_EXIT -eq 0 ]; then
    grep -E "通过" "$LOG_DIR/verify-kernel-index-$STAMP.log" | tail -2
    step_end OK
else
    tail -20 "$LOG_DIR/verify-kernel-index-$STAMP.log"
    step_end FAIL
fi

# 9) 诊断代码门禁：生产源码不得无条件启动 Stopwatch（架构卫生，零分配目标）
step_start "诊断代码门禁（diagnostic-guard）"
node tools/diagnostic-guard.mjs >"$LOG_DIR/verify-diagnostic-$STAMP.log" 2>&1
DG_EXIT=$?
if [ $DG_EXIT -eq 0 ]; then
    grep -E "PASS" "$LOG_DIR/verify-diagnostic-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-diagnostic-$STAMP.log"
    step_end FAIL
fi

# 10) 公开 API 门禁：唯一标准签名，无旧重载、Obsolete 与兼容命名
step_start "公开 API 门禁（api-surface）"
node tools/api-surface.mjs --check >"$LOG_DIR/verify-api-surface-$STAMP.log" 2>&1
API_EXIT=$?
if [ $API_EXIT -eq 0 ]; then
    grep -E "PASS" "$LOG_DIR/verify-api-surface-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-api-surface-$STAMP.log"
    step_end FAIL
fi

# 11) 能力矩阵一致性（ADR-022）：docs/capability-matrix.md 必须与 CodecCapabilityTable 一致
step_start "能力矩阵一致性（capability-matrix）"
node tools/capability-matrix.mjs --check >"$LOG_DIR/verify-capability-$STAMP.log" 2>&1
CM_EXIT=$?
if [ $CM_EXIT -eq 0 ]; then
    grep -E "一致" "$LOG_DIR/verify-capability-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-capability-$STAMP.log"
    step_end FAIL
fi

# 12) 文件规模门禁（ADR-022 决策 4）：超过 400 行且未登记基线即红
step_start "文件规模门禁（file-size）"
node tools/file-size-check.mjs --check >"$LOG_DIR/verify-file-size-$STAMP.log" 2>&1
FS_EXIT=$?
if [ $FS_EXIT -eq 0 ]; then
    grep -E "通过" "$LOG_DIR/verify-file-size-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-file-size-$STAMP.log"
    step_end FAIL
fi

# 13) 命名门禁（ADR-022 决策 4）：文件名与顶层类型不匹配且未登记基线即红
step_start "命名门禁（naming）"
node tools/naming-check.mjs --check >"$LOG_DIR/verify-naming-$STAMP.log" 2>&1
NM_EXIT=$?
if [ $NM_EXIT -eq 0 ]; then
    grep -E "通过" "$LOG_DIR/verify-naming-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-naming-$STAMP.log"
    step_end FAIL
fi

# 14) 架构不变量（2026-12-02）：codec 入口签名、门面参数上限、请求字段只增不改、能力表覆盖
step_start "架构不变量（arch-invariants）"
node tools/arch-invariants.mjs --check >"$LOG_DIR/verify-arch-invariants-$STAMP.log" 2>&1
AI_EXIT=$?
if [ $AI_EXIT -eq 0 ]; then
    grep -E "通过" "$LOG_DIR/verify-arch-invariants-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-arch-invariants-$STAMP.log"
    step_end FAIL
fi

# 15) AOT 产物跑 bench 自检：2026-11-20 处置为不适用
# bench 工程依赖 BenchmarkDotNet 及其诊断器（System.Management / TraceEvent / Capstone），
# 这些包不满足 AOT 分析器要求（IL3000/IL2104/IL3053），无法 AOT 发布。
# AOT 产物的功能验证由第 4 步的探针工程承担：它已覆盖 9 格式（JPEG/PNG/GIF/BMP/TIFF/TGA/QOI/PBM/WebP）
# 的编码、解码、尺寸校验与无损往返一致性。

# 16) 跨平台构建（NFR-06）：产品代码必须能发布到 linux-arm64，且产物 PE Machine 为 ARM64。
# 关闭 PublishAot 只验证托管发布形态：跨 OS 的 AOT 原生编译不受支持（error: Cross-OS native compilation
# is not supported），ARM64 原生运行仍需对应硬件，见 docs/performance-plan.md 的验证边界。
step_start "跨平台构建（linux-arm64）"
ARM_LOG="$LOG_DIR/verify-arm64-$STAMP.log"
dotnet publish src/ImgCs/ImgCs.csproj -r linux-arm64 -c Release -p:PublishAot=false >"$ARM_LOG" 2>&1
ARM_EXIT=$?
ARM_DLL="src/ImgCs/bin/Release/net11.0/linux-arm64/publish/ImgCs.dll"
if [ $ARM_EXIT -eq 0 ] && [ -f "$ARM_DLL" ]; then
    ARM_MACHINE=$(node -e "
const fs=require('fs');
const b=fs.readFileSync(process.argv[1]);
const lfanew=b.readUInt32LE(0x3c);
process.stdout.write('0x'+b.readUInt16LE(lfanew+4).toString(16));
" "$ARM_DLL")
    if [ "$ARM_MACHINE" = "0xaa64" ]; then
        echo "产物 PE Machine=$ARM_MACHINE（ARM64）"
        step_end OK
    else
        echo "产物 PE Machine=$ARM_MACHINE，期望 0xaa64（ARM64）：PlatformTarget 可能回归"
        step_end FAIL
    fi
else
    tail -20 "$ARM_LOG"
    step_end FAIL
fi

# 17) 文档符号存在性（任务 O-11）：文档里的本库类型名必须在源码中有定义。
# 拦「文档声称存在、代码里没有」的漂移（先例：PooledBuffer、ImageLimits）。fail-closed。
step_start "文档符号存在性（doc-symbol-check）"
node tools/doc-symbol-check.mjs --check >"$LOG_DIR/verify-doc-symbol-$STAMP.log" 2>&1
DS_EXIT=$?
if [ $DS_EXIT -eq 0 ]; then
    grep -E "通过" "$LOG_DIR/verify-doc-symbol-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-doc-symbol-$STAMP.log"
    step_end FAIL
fi

# 18) 包面（任务 O-23）：dotnet pack 只能产出三个入口包，多一个或少一个都红。fail-closed。
step_start "包面（pack-check）"
node tools/pack-check.mjs --check >"$LOG_DIR/verify-pack-check-$STAMP.log" 2>&1
PC_EXIT=$?
if [ $PC_EXIT -eq 0 ]; then
    grep -E "包面通过" "$LOG_DIR/verify-pack-check-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-pack-check-$STAMP.log"
    step_end FAIL
fi

# 19) 变异回放（任务 O-24，T-V03 接入）：测试强度门禁。
# 清单覆盖尺寸上限、池记账、错误分类、调色板范围、熵解码符号、IDCT 输出、反滤波选择、条带边界。
# 任一变异体存活 = 对应判据未被测试锁定，fail-closed。
step_start "变异回放（mutation-replay）"
node tools/mutation-replay.mjs >"$LOG_DIR/verify-mutation-$STAMP.log" 2>&1
MU_EXIT=$?
if [ $MU_EXIT -eq 0 ]; then
    grep -E "^变异体" "$LOG_DIR/verify-mutation-$STAMP.log" | tail -1
    step_end OK
else
    grep -E "SURVIVED|恢复失败|基线测试" "$LOG_DIR/verify-mutation-$STAMP.log" | tail -10
    step_end FAIL
fi

# 20) 判定批有效性（T-V03）：最近两批入库判定批的结构完整性（fromStreams/quick/键集合/带宽塌陷）。
# 不比较耗时数值（跨批漂移下不构成判据）；不足两批时 SKIP 退出 0。
step_start "判定批有效性（compare-batches）"
node tools/compare-batches.mjs --check-latest >"$LOG_DIR/verify-batches-$STAMP.log" 2>&1
CB_EXIT=$?
if [ $CB_EXIT -eq 0 ]; then
    grep -E "批有效性" "$LOG_DIR/verify-batches-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-batches-$STAMP.log"
    step_end FAIL
fi

# 21) 错误模型一致性（ADR-024）：三套错误枚举通用概念同数值、同枚举数值不重复、旧名不复活。
step_start "错误模型一致性（error-model-check）"
node tools/error-model-check.mjs --check >"$LOG_DIR/verify-error-model-$STAMP.log" 2>&1
EM_EXIT=$?
if [ $EM_EXIT -eq 0 ]; then
    grep -E "门禁通过" "$LOG_DIR/verify-error-model-$STAMP.log" | tail -1
    step_end OK
else
    cat "$LOG_DIR/verify-error-model-$STAMP.log"
    step_end FAIL
fi

echo
echo "================ 汇总 ================"
for line in "${SUMMARY[@]}"; do echo "$line"; done
echo "--------------------------------------"
echo "失败 $FAILURES 步，跳过 $SKIPS 步，日志目录 $LOG_DIR（时间戳 $STAMP）"
[ $FAILURES -eq 0 ] || exit 1
exit 0
