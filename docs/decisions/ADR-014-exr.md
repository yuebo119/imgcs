# ADR-014：EXR 编解码接入

- 状态：已接受（2026-12-02，用户指令「支持 EXR 格式，实现编码解码」）
- 决策人：项目负责人
- 关联：ADR-010（DG-05）、ADR-011（统一 API）、ADR-005（数值确定性）、`requirements.md` §2.7
- 说明：本次只重开 EXR/HDR 浮点通路，不连带 ICC、动画、16 位布局或元数据。

## 背景

项目此前无 EXR 代码。EXR 是浮点 HDR 格式，公开规范可读；本机无 EXR 工具，但测试侧可用纯托管 EXR 黑盒 oracle（MIT）作互操作校验。DG-05 要求 HDR 单独产品裁决，本 ADR 记录该裁决。

## 决策

### 1. 支持范围

- 解码与编码：scanline、单部件、RGBA 通道、HALF/FLOAT、NONE/RLE/ZIPS/ZIP。
- 明确拒绝：multipart、deep、PIZ/PXR24/B44/B44A/DWAA/DWAB、子采样通道、随机行序。
- tiled：原决策拒绝；2026-12-06 由 ADR-029 修订为「解码支持单 level tiled，编码仍不做」，多级 tiled 继续拒绝。
- 数据窗口原点可为非零；行序支持 increasing/decreasing。

### 2. 像素 API

- 新增专用浮点入口，stride 以 float 计：
  - `TryDecodeExr` / `TryDecodeExrInto`
  - `TryEncodeExr`
- 通用 `TryDecode`/`TryDecodeInto` 对 EXR 返回 `UnsupportedFeature`，不做 tone mapping；`TryReadInfo` 可用。
- `ImageInfo.BitsPerChannel`：全 HALF 报 16，含 FLOAT/UINT 报 32；`HasAlpha` 表示 A 通道存在。
- `ExrEncodeOptions`：`PixelType` 默认 Half；`Compression` 默认 Zips。

> 上述三个 EXR 专用入口已由 ADR-021（2026-12-02）统一为 `TryDecodeFloat` / `TryDecodeFloatInto` / `TryEncodeFloat`，与 TIFF 浮点共用一套命名。解码按魔数分派，编码按选项类型分派。历史依据保留，不再作为实施要求。

### 3. 块格式

- 块内像素为**扫描线优先**：每行内按通道列表顺序、每个通道按 x 排列。
- ZIP 在 zlib 前做 even/odd 重排 + 差分预测，作用于整个块；RLE 使用 signed count（非负为重复、负数为字面量）。
- 压缩不划算时按规范存原始块（dataSize == rawSize）。

### 4. Oracle 与验证

- 测试侧引用纯托管 EXR oracle（MIT，仅进 tests/，不进 src/；包名与许可见 `THIRD-PARTY-NOTICES.md`）。
- 双向对拍：我方四种压缩产物由 oracle 解码；oracle 产物由我方解码；HALF/FLOAT 均覆盖。
- 若 oracle 不可用，降级为静态 fixture 并标「部分验证」。

### 5. 性能与容量

- EXR 不加入 31 键判定矩阵，只在 `perf-thresholds.md` 记观察行。
- 编码上界按 float 最坏情况 + 压缩膨胀估算；解码按 `DecodeOptions` 限界。

## 后果与风险

- 浮点 API 扩大公开面，但不改旧签名。
- 不支持 PIZ/B44/DWA 等压缩，遇到时显式 `UnsupportedFeature`。
- 无本机 EXR 工具；互操作由测试侧 oracle 保证。
- 不做 tone mapping，EXR 不进入通用 RGBA8 解码路径。

## 验证

```bash
dotnet test -c Release --filter Category=exr
dotnet test -c Release
bash tools/verify.sh
dotnet publish tools/aot-probe/ImgCs.AotProbe -c Release -r win-x64 -p:PublishAot=true
```
