#!/usr/bin/env bash
# 发布打包入口（docs/release-process.md 4.2）：干净检查、全量门禁、重建、打包、产物校验、哈希。
# 不做提交、不打 tag、不上传；这些动作按发布流程逐项授权。
# 用法：
#   bash tools/release.sh                    版本取 Directory.Build.props，全量门禁
#   bash tools/release.sh --version 0.2.0    显式指定目标版本（须与 props 一致）
#   bash tools/release.sh --skip-verify      仅干跑打包链路，产物不得用于发布
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT" || exit 1

VERSION=""
SKIP_VERIFY=0
while [ $# -gt 0 ]; do
    case "$1" in
        --version) VERSION="${2:-}"; shift 2 ;;
        --skip-verify) SKIP_VERIFY=1; shift ;;
        *) echo "未知参数：$1" >&2; exit 2 ;;
    esac
done

PROPS_VERSION="$(node -e "
const fs=require('fs');
const text=fs.readFileSync('Directory.Build.props','utf8');
const m=text.match(/<Version>([^<]+)<\/Version>/);
if(!m){process.exit(1)}
process.stdout.write(m[1]);
")" || { echo "无法从 Directory.Build.props 读取 Version" >&2; exit 1; }

if [ -z "$VERSION" ]; then
    VERSION="$PROPS_VERSION"
fi
if [ "$VERSION" != "$PROPS_VERSION" ]; then
    echo "版本不一致：参数 $VERSION，Directory.Build.props 为 $PROPS_VERSION。先改版本号再发布。" >&2
    exit 1
fi

OUT_DIR="artifacts/v$VERSION"
echo "目标版本：$VERSION"
echo "产物目录：$OUT_DIR"

# 1) 工作树必须干净
if [ -n "$(git status --porcelain)" ]; then
    echo "工作树不干净，先提交或还原：" >&2
    git status --short >&2
    exit 1
fi

# 2) tag 不得已存在
if git rev-parse -q --verify "refs/tags/v$VERSION" >/dev/null; then
    echo "tag v$VERSION 已存在；已发布版本只增不改，改版本号后重走流程。" >&2
    exit 1
fi

# 3) 全量门禁
if [ "$SKIP_VERIFY" -eq 0 ]; then
    echo
    echo "== 全量门禁（tools/verify.sh）=="
    if ! bash tools/verify.sh; then
        echo "verify.sh 未通过，停止发布。" >&2
        exit 1
    fi
else
    echo "警告：跳过 verify.sh，产物仅供干跑，不得用于发布。"
fi

# 4) 冻结清单与包面
echo
echo "== 冻结清单 =="
node tools/freeze-check.mjs --check || { echo "冻结清单不匹配；改过冻结文件需 --write 重生成并提交。" >&2; exit 1; }

echo
echo "== 包面门禁 =="
node tools/pack-check.mjs --check || { echo "包面不符（入口包或 dll 清单变化）。" >&2; exit 1; }

# 5) 产物目录只允许空目录或不存在，避免覆盖历史产物
if [ -d "$OUT_DIR" ] && [ -n "$(ls -A "$OUT_DIR" 2>/dev/null)" ]; then
    echo "$OUT_DIR 已存在且有内容；不覆盖。确认后手工移走旧产物。" >&2
    exit 1
fi
mkdir -p "$OUT_DIR"

# 6) 强制全量重建：obj 残留的旧 nuspec 会把 repository commit 写成旧提交
echo
echo "== 全量重建（--no-incremental）=="
dotnet build -c Release --no-incremental || { echo "重建失败。" >&2; exit 1; }

# 7) 打包
echo
echo "== 打包 =="
dotnet pack -c Release --no-build -o "$OUT_DIR" || { echo "dotnet pack 失败。" >&2; exit 1; }

# 8) 产物校验（版本、包内文件、repository commit）
echo
echo "== 产物校验 =="
node tools/package-verify.mjs --dir "$OUT_DIR" --version "$VERSION" || { echo "产物校验失败。" >&2; exit 1; }

# 9) 哈希
echo
echo "== 生成 SHA256SUMS =="
(
    cd "$OUT_DIR" || exit 1
    sha256sum ./*.nupkg >SHA256SUMS
    cat SHA256SUMS
) || { echo "哈希生成失败。" >&2; exit 1; }

echo
echo "================ 发布产物就绪 ================"
ls -1 "$OUT_DIR"
echo "----------------------------------------------"
echo "后续动作需逐项授权（docs/release-process.md 4.3-4.4）："
echo "  git tag -a v$VERSION -m \"v$VERSION\""
echo "  git push origin main --follow-tags"
echo "  dotnet nuget push $OUT_DIR/ImgCs.Abstractions.$VERSION.nupkg --source https://api.nuget.org/v3/index.json"
echo "  dotnet nuget push $OUT_DIR/ImgCs.Imaging.$VERSION.nupkg --source https://api.nuget.org/v3/index.json"
echo "  dotnet nuget push $OUT_DIR/ImgCs.$VERSION.nupkg --source https://api.nuget.org/v3/index.json"
echo "  gh release create v$VERSION --notes-file docs/releases/v$VERSION.md $OUT_DIR/*"
