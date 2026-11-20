# AOT 链接环境（2026-11-20 固化）：本机 VS 18 未注册到 vswhere，vcvars 脚本在新版 VS 中位置变更，
# 直接探测 MSVC 与 Windows SDK 目录并导出 PATH/INCLUDE/LIB。
# 实测要点：LIB 必须与 dotnet publish 在同一环境链（含 SDK 的 um/ucrt x64），否则 LNK1181。
# 用法：source tools/aot-probe/env.sh
WIN_PATH() { (cd "$1" 2>/dev/null && pwd -W 2>/dev/null); }

MSVC_BIN=""
while IFS= read -r candidate; do
    # 只接受确有 cl.exe 的目录（部分版本目录只含分析工具）；路径含空格，不能用 for 分词
    if [ -x "$candidate/cl.exe" ]; then
        MSVC_BIN="$candidate"
        break
    fi
done < <(ls -d "/c/Program Files/Microsoft Visual Studio"/*/Enterprise/VC/Tools/MSVC/*/bin/Hostx64/x64 2>/dev/null | sort -V -r)
SDK_VER="$(ls "/c/Program Files (x86)/Windows Kits/10/Lib" 2>/dev/null | sort -V | tail -1)"
SDK_LIB="$(WIN_PATH "/c/Program Files (x86)/Windows Kits/10/Lib/$SDK_VER")"
SDK_INC="$(WIN_PATH "/c/Program Files (x86)/Windows Kits/10/Include/$SDK_VER")"
MSVC_ROOT="$(WIN_PATH "${MSVC_BIN%/bin/Hostx64/x64}")"

if [ -z "$MSVC_BIN" ] || [ -z "$SDK_LIB" ]; then
    echo "aot env: 未找到 MSVC 或 Windows SDK（MSVC_BIN=$MSVC_BIN SDK_VER=$SDK_VER）" >&2
    return 1 2>/dev/null || exit 1
fi

export PATH="$MSVC_BIN:$PATH"
export INCLUDE="$(WIN_PATH "${MSVC_BIN%/bin/Hostx64/x64}/include");$SDK_INC\\ucrt;$SDK_INC\\um;$SDK_INC\\shared"
export LIB="$(WIN_PATH "${MSVC_BIN%/bin/Hostx64/x64}/lib/x64");$SDK_LIB\\ucrt\\x64;$SDK_LIB\\um\\x64"
export AOT_ENV_ARG="-p:IlcUseEnvironmentalTools=true"
echo "aot env: MSVC=$MSVC_ROOT SDK=$SDK_VER（已导出 PATH/INCLUDE/LIB/AOT_ENV_ARG）"
