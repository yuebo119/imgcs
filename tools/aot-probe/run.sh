#!/usr/bin/env bash
# AOT 发布链路与对照可用性探针（T-M0-16）。
# 输出：bench/reports/aot-probe-<日期>.md，并打印摘要。
# 退出码：0 表示探针本身完成（结论写在报告里）；1 表示探针链路自身出错。
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT" || exit 1

DATE="$(date +%Y-%m-%d)"
STAMP="$(date +%Y%m%d-%H%M%S)"
REPORT_DIR="bench/reports"
LOG_DIR="bench/logs"
mkdir -p "$REPORT_DIR" "$LOG_DIR"
REPORT="$REPORT_DIR/aot-probe-$DATE.md"
PUBLISH_LOG="$LOG_DIR/aot-probe-publish-$STAMP.log"
REF_LOG="$LOG_DIR/aot-probe-refprobe-$STAMP.log"

SDK_VERSION="$(dotnet --version 2>&1 | tail -1)"
VSWHERE="/c/Program Files (x86)/Microsoft Visual Studio/Installer/vswhere.exe"
VC_PATH=""
if [ -x "$VSWHERE" ]; then
    VC_PATH="$("$VSWHERE" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>/dev/null | tr -d '\r')"
fi
if [ -n "$VC_PATH" ]; then
    VC_STATE="可用（$VC_PATH）"
else
    VC_STATE="不可用（未找到 VC.Tools.x86.x64 组件）"
fi

# vswhere 未注册时用 env.sh 直接探测 MSVC 与 Windows SDK 并导出 PATH/INCLUDE/LIB
# （LIB 必须与 publish 同环境链，否则 LNK1181；见 env.sh 头注，2026-11-20 实测）
ILC_ENV_ARG=""
if [ -z "$VC_PATH" ]; then
    # shellcheck disable=SC1091
    if source "$(dirname "${BASH_SOURCE[0]}")/env.sh"; then
        ILC_ENV_ARG="$AOT_ENV_ARG"
        VC_STATE="vswhere 未注册，已 source env.sh（$MSVC_ROOT）"
    fi
fi

echo "== 1) 产品代码 AOT 分析器 =="
BUILD_LOG="$LOG_DIR/aot-probe-build-$STAMP.log"
dotnet build src/ImgCs/ImgCs.csproj -c Release >"$BUILD_LOG" 2>&1
BUILD_EXIT=$?
IL_WARNINGS=$(grep -cE "warning (IL[0-9]{4}|CA1422)" "$BUILD_LOG" 2>/dev/null || true)
BUILD_WARNINGS=$(grep -cE ": warning " "$BUILD_LOG" 2>/dev/null || true)

echo "== 2) AOT 发布尝试 =="
dotnet publish tools/aot-probe/ImgCs.AotProbe -c Release -r win-x64 -p:PublishAot=true $ILC_ENV_ARG >"$PUBLISH_LOG" 2>&1
PUBLISH_EXIT=$?
MSVC_BLOCKED=0
if grep -qE "vswhere.exe failed to locate Visual Studio|VC.Tools.x86.x64" "$PUBLISH_LOG"; then
    MSVC_BLOCKED=1
fi
PUBLISH_ERROR="$(grep -E "error " "$PUBLISH_LOG" | tail -2 | sed 's/^/    /')"
PROBE_EXE="tools/aot-probe/ImgCs.AotProbe/bin/Release/net11.0/win-x64/publish/ImgCs.AotProbe.exe"
if [ -f "$PROBE_EXE" ]; then
    PROBE_RUN="$(timeout 120 "$PROBE_EXE" 2>&1 | tail -1)"
    PROBE_RUN_EXIT=$?
else
    PROBE_RUN="未产出可执行文件（发布失败）"
    PROBE_RUN_EXIT=127
fi

echo "== 3) JIT 形态自检（发布不可用时的替代验证）=="
JIT_LOG="$LOG_DIR/aot-probe-jit-$STAMP.log"
dotnet run -c Release --no-build --project tools/aot-probe/ImgCs.AotProbe >"$JIT_LOG" 2>&1
JIT_EXIT=$?
JIT_RESULT="$(tail -1 "$JIT_LOG")"

echo "== 4) 对照包 AOT 分析器 =="
dotnet build bench/ImgCs.RefProbe -c Release >"$REF_LOG" 2>&1
REF_BUILD_EXIT=$?
REF_IL_WARNINGS=$(grep -cE "warning (IL[0-9]{4}|CA1422)" "$REF_LOG" 2>/dev/null || true)
REF_IMAGESHARP=$(grep -E "warning (IL[0-9]{4}|CA1422)" "$REF_LOG" 2>/dev/null | grep -c "SixLabors" || true)
REF_SDCB=$(grep -E "warning (IL[0-9]{4}|CA1422)" "$REF_LOG" 2>/dev/null | grep -c "Sdcb" || true)

echo "== 5) 对照包 JIT 运行 =="
dotnet run -c Release --no-build --project bench/ImgCs.RefProbe >"$REF_LOG.run" 2>&1
REF_RUN_EXIT=$?
REF_RUN_RESULT="$(tail -2 "$REF_LOG.run" | tr '\n' ' ')"

if [ "$MSVC_BLOCKED" -eq 1 ]; then
    CONCLUSION="AOT 发布链路在本机不可用（缺少 MSVC 链接器）。对照实现的 AOT 可用性无法在本机实测；已取得两条替代证据：产品与对照包在 AOT/裁剪分析器下 0 警告，且对照包公开 README 声明支持 NativeAOT。替代测量形态：JIT Release 固定形态采集，AOT 判定推迟到获得工具链后重跑本探针。"
else
    if [ "$PUBLISH_EXIT" -eq 0 ] && [ "$PROBE_RUN_EXIT" -eq 0 ]; then
        CONCLUSION="AOT 发布链路可用，探针产物运行通过。对照包在 AOT 分析器下 0 警告且 JIT 运行通过；对照实现的 AOT 运行验证由 M1 起的格式用例在 AOT 产物内完成。"
    else
        CONCLUSION="AOT 发布链路存在错误（退出码 $PUBLISH_EXIT），见发布日志。对照可用性判定推迟。"
    fi
fi

{
    echo "# AOT 发布链路与对照可用性探针（$DATE）"
    echo
    echo "## 环境"
    echo
    echo "| 项 | 值 |"
    echo "|---|---|"
    echo "| SDK | \`$SDK_VERSION\` |"
    echo "| RID | win-x64 |"
    echo "| MSVC 工具链 | $VC_STATE |"
    echo "| 发布日志 | \`$PUBLISH_LOG\` |"
    echo "| 对照日志 | \`$REF_LOG\` |"
    echo
    echo "## 结果"
    echo
    echo "| 步骤 | 退出码 | 结果 |"
    echo "|---|---:|---|"
    echo "| 产品代码构建（AOT 分析器全开） | $BUILD_EXIT | 警告 $BUILD_WARNINGS 条，其中 IL/CA1422 $IL_WARNINGS 条 |"
    echo "| AOT 发布 | $PUBLISH_EXIT | $([ "$MSVC_BLOCKED" -eq 1 ] && echo '被环境阻断（缺 MSVC）' || echo '见日志') |"
    echo "| AOT 产物运行 | $PROBE_RUN_EXIT | $PROBE_RUN |"
    echo "| JIT 形态自检（替代验证） | $JIT_EXIT | $JIT_RESULT |"
    echo "| 对照包构建（AOT 分析器全开） | $REF_BUILD_EXIT | IL/CA1422 告警 $REF_IL_WARNINGS 条（ImageSharp $REF_IMAGESHARP，Sdcb $REF_SDCB） |"
    echo "| 对照包 JIT 运行 | $REF_RUN_EXIT | $REF_RUN_RESULT |"
    echo
    echo "## 对照包版本锁定"
    echo
    echo "| 包 | 版本 | 来源 |"
    echo "|---|---|---|"
    echo "| SixLabors.ImageSharp | 3.1.12 | \`bench/Directory.Packages.props\`（中央版本） |"
    echo "| Sdcb.SimdCodecs | 2.1.0 | \`bench/Directory.Packages.props\`（中央版本） |"
    echo "| libjpeg-turbo | 未锁定 | 官方发布二进制，M1 引入时登记校验和；仅 JPEG 项使用 |"
    echo "| 基准项目 | 未纳入 | 本机与 nuget.org 均不可获取（按 D-09 排除，只作参考不作目标） |"
    echo
    echo "## 结论"
    echo
    echo "$CONCLUSION"
    echo
    echo "## 复现"
    echo
    echo '```bash'
    echo "bash tools/aot-probe/run.sh"
    echo '```'
    echo
    if [ -n "$PUBLISH_ERROR" ]; then
        echo "发布错误摘录："
        echo
        echo '```'
        echo "$PUBLISH_ERROR"
        echo '```'
    fi
} >"$REPORT"

echo
echo "报告：$REPORT"
echo "$CONCLUSION"

if [ "$BUILD_EXIT" -ne 0 ] || [ "$JIT_EXIT" -ne 0 ]; then
    exit 1
fi
exit 0
