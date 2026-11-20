#!/usr/bin/env bash
# 外部测试图片获取脚本（登记载体：docs/corpus-registry.md 第二节）
# 数据集许可均明确允许任意目的使用与再分发（GB82/GB82-SC 为 CC0-1.0，PngSuite 为 van Schaik 免费许可）
# 净室边界：codec-corpus 只稀疏 checkout 图片目录，不取任何源码目录（NR-01/CR-02）
set -euo pipefail
cd "$(dirname "$0")/.."

WORK="$TMP/imgcs-fetch-corpus-$$"
mkdir -p "$WORK"

echo "[1/3] GB82 + GB82-SC（codec-corpus 子集，CC0，入库 tests/testdata/png/<来源>）"
if [ -f tests/testdata/png/gb82/manifest.json ] && [ -f tests/testdata/png/gb82-sc/manifest.json ]; then
  echo "  已存在，跳过（重新获取请先删除 manifest.json）"
else
  git clone --depth 1 --filter=blob:none --sparse https://github.com/imazen/codec-corpus.git "$WORK/codec-corpus" >/dev/null 2>&1
  (cd "$WORK/codec-corpus" && git sparse-checkout set gb82 gb82-sc >/dev/null 2>&1)
  for set in gb82 gb82-sc; do
    mkdir -p "tests/testdata/png/$set"
    cp "$WORK/codec-corpus/$set"/*.png "tests/testdata/png/$set/"
    cp "$WORK/codec-corpus/$set/LICENSE" "tests/testdata/png/$set/LICENSE"
    {
      echo '{'
      echo "  \"dataset\": \"$set\","
      echo '  "source": "https://github.com/imazen/codec-corpus （稀疏 checkout，仅图片目录）",'
      echo '  "license": "CC0-1.0 Universal（原文见本目录 LICENSE）",'
      echo "  \"retrieved\": \"$(date +%Y-%m-%d)\","
      echo '  "files": ['
      first=1
      for f in "tests/testdata/png/$set"/*.png; do
        name=$(basename "$f")
        bytes=$(stat -c%s "$f")
        hash=$(sha256sum "$f" | cut -d' ' -f1)
        [ $first -eq 1 ] || echo ','
        first=0
        printf '    {"file": "%s", "bytes": %s, "sha256": "%s"}' "$name" "$bytes" "$hash"
      done
      echo ''
      echo '  ]'
      echo '}'
    } > "tests/testdata/png/$set/manifest.json"
    echo "  $set：$(ls tests/testdata/png/$set/*.png | wc -l) 张 + manifest.json"
  done
fi

echo "[2/3] PngSuite（van Schaik 许可，入库 tests/testdata）"
if [ -f tests/testdata/pngsuite/manifest.txt ]; then
  echo "  已存在，跳过（重新获取请先删除 tests/testdata/pngsuite）"
else
  curl -sL --max-time 120 -o "$WORK/PngSuite.zip" "http://www.schaik.com/pngsuite/PngSuite-2017jul19.zip"
  mkdir -p tests/testdata/pngsuite
  unzip -o -q "$WORK/PngSuite.zip" -d tests/testdata/pngsuite
  # 逐文件哈希清单（sha256sum -c 可直接核对）
  (cd tests/testdata/pngsuite && sha256sum *.png PngSuite.png > manifest.txt)
  echo "  PngSuite：$(ls tests/testdata/pngsuite/*.png | wc -l) 张 + manifest.txt"
fi

echo "[3/3] 校验"
(cd tests/testdata/pngsuite && sha256sum -c manifest.txt --quiet && echo "  PngSuite 哈希核对通过")
for set in gb82 gb82-sc; do
  count=$(ls "bench/corpus/external/$set"/*.png | wc -l)
  echo "  $set：$count 张（gb82 应为 25，gb82-sc 应为 10）"
done
echo "完成。登记表：docs/corpus-registry.md 第二节"
