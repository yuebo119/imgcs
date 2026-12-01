# ADR-016：解码像素布局、Imaging 滤镜与 TIFF 平铺编码/浮点

- 状态：已接受（2026-12-02，项目负责人按本轮任务显式授权，重新打开 DG-05 的以下具体能力）
- 决策人：项目负责人
- 关联：ADR-010（极致化目标、DG-05 条件能力）、ADR-013（Imaging 层）、ADR-014（EXR 浮点）、ADR-011（统一 API）、`requirements.md`
- 说明：本 ADR 只重新打开「8 位解码布局」「Imaging 逐像素滤镜最小集」「TIFF 平铺编码与浮点（专用 float API）」三项。ADR-013 §5 对滤镜与解码布局的「不做」条款，就这三项被本 ADR supersede；其余（动画、ICC、EXIF 字段级解析、16 位/预乘布局、内嵌 JPEG）维持不做。

## 背景

此前 ADR-010/013/014 把扩展 PixelFormat、滤镜、HDR/16 位等列为 DG-05 门后的条件能力，默认关闭。本次任务明确要求落地低风险、有普遍需求的部分：解码像素布局（8 位）、Imaging 采样器扩充与逐像素滤镜、TIFF 平铺编码与浮点。为保持决策可追溯，特立本 ADR 记录重开范围与边界。

## 决策

### 1. 范围

| 能力 | 纳入 | 明确不做 |
|---|---|---|
| 解码像素布局 | `PixelFormat`：Rgba32（默认）、Bgra32、Rgb24、Bgr24、Gray8 | RGBA64/Gray16/预乘 alpha、16 位布局 |
| Imaging 滤镜 | 逐像素最小集：Grayscale、Invert、Brightness、Contrast、Saturation、Gamma、Sepia | 卷积类（高斯模糊/USM）、合成类（贴图/遮罩/叠字）、对标第三方滤镜数量 |
| Imaging 采样器 | 追加 Bicubic（Catmull-Rom）、Lanczos2 | 其它核 |
| TIFF | 平铺**编码**（解码已实现）、浮点**解码/编码**（专用 float API） | 内嵌 JPEG（Compression 6/7 + JPEGTables）、BigTIFF、多页、浮点差分预测（Predictor=2） |

### 2. 解码布局语义

- `DecodeOptions.PixelFormat` 控制 `TryDecodeInto`/`TryDecode` 的输出布局，默认 Rgba32 且行为不变（零拷贝直写）。
- 非 Rgba32 布局：先按现有路径解到 RGBA8，再用 `PixelOps` 现有 SIMD 内核转换到目标布局，因此会多一次中间 RGBA 与一次转换拷贝（在 `DecodeAllocationTests` 为这些路径单独建基线，不改默认路径基线）。
- `ImageInfo` 仍报告源格式、尺寸、源位深与是否含 alpha；每像素字节数由 `PixelFormat` 推导。
- 容量校验按目标 bpp：`stride >= width*bpp`，且 `length >= stride*(height-1)+width*bpp`。

### 3. 浮点 TIFF

- 与 EXR 一致，走专用 float 入口（`TryDecodeTiffFloat`/`TryEncodeTiffFloat`，stride 与数据以 float 计），保留 HDR 值。
- 通用 RGBA8 `TryDecode`/`TryDecodeInto` 对浮点 TIFF 返回 `UnsupportedFeature`，不做 tone mapping。
- 解析新增 `SampleFormat(339)`；`BitsPerSample` 允许 8/16/32，32 且 SampleFormat=3（IEEEFP）走浮点分支。

### 4. TIFF 平铺编码

- `TiffEncodeOptions` 增 `Tiling` 与 `TileWidth`（默认 256，须为 16 的倍数）；平铺写出 tag 322/323/324/325，边缘 tile 补满、行主序，解码侧裁剪；`tileCount == 1` 时按 TIFF 规范把偏移/长度内联在 IFD 条目中。
- 复用既有平铺**解码**（`TiffDecoder`）；编码产物由本库平铺解码与条带解码逐字节对照，测试侧 `TiledTiffWriter` 仅用于解码侧构造对照流。
- `GetMaxEncodedSize(Tiff)` 为覆盖平铺最坏情形（两轴各补 255 像素）而上界放大，实际产物通常远小于该值。

### 5. 法律与合规

- 上述能力均为公开标准与公开算法：TIFF 浮点（TIFF 6.0/Adobe），Bicubic/Lanczos（公开数学），逐像素滤镜（公开图像处理），无新增专利风险。
- 净室约束不变：只读公开规范/论文，不读不抄对照实现源码；NR-06 名称纪律不变。

## 影响

- `requirements.md`：新增 FR-D-09（可配置输出布局）、FR-D-10（浮点 TIFF 专用入口）、FR-E-05（TIFF 平铺/浮点编码），FR-P-01/FR-P-06 增补采样器与滤镜；`format-scope.md` 更新 TIFF 解码与编码行。
- 非 Rgba32 解码的分配上界由 `DecodeAllocationTests.DecodeInto_NonRgba32_AllocationBoundedByIntermediateRgba` 机械承载（中间 RGBA 的 1.15 倍加常数）。
- AOT 探针补新 API 用例；`bash tools/verify.sh` 十步须全绿。

## 未决

- 16 位/预乘布局、内嵌 JPEG、卷积/合成滤镜仍为后续可选，需各自评估消费方与架构成本。
