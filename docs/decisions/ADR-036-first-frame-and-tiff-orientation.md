# ADR-036：TIFF Orientation 开放、首帧统一入口与多页头信息降级

- 状态：已接受（2026-12-17）
- 决策人：项目负责人（「按最优的方案处理，全部修复」授权）
- 关联：ADR-018（方向转正）、ADR-019（多页与帧枚举）、ADR-021（方向语义收口）、ADR-024（查询入口降级）、ADR-027（公开面冻结与单页入口）、ADR-032（动画信息与错误语义）、ADR-035（能力扩容）

## 背景

下游消费方升级到 0.4.0 后报告三类问题：

1. 多页 TIFF 走 `TryDecode` / `TryDecodeInto` / `TryReadInfo` 全部返回 `UnsupportedFeature`，通用「打开任意图片取首图」的链路（护栏、元数据、缩略图、AI/OCR）只能由每个调用方自写回退逻辑。
2. 动画 WebP 走 `TryDecode` 返回 `UnsupportedFeature`；调用方需要用只保留首帧的 `ICollection` 接 `TryEnumerateFrames`，而 `WebpFrameReader` 会把全部帧解码一遍才产出首帧。`ImageCodec.TryDecode` 的 XML 注释此前误写「动画 WebP 返回首帧」，与实现和 ADR-032 矛盾。
3. 带 Orientation 2..8 的 TIFF 在解析阶段即被拒绝，连尺寸与像素都读不到。消费方只能用内存副本把 IFD0 的 Orientation 归一为 1 后重试。

第 1、2 项的拒绝行为是既有裁决（ADR-027 §5 明确「单页入口不静默取第 0 页」；ADR-032 §3 明确动画容器像素入口返回 `UnsupportedFeature`），测试锁定，不推翻；缺的是显式统一的「首图/首帧」入口。第 3 项属过度校验：Orientation 是显示语义的元数据，按原存储方向解码本不需要拒绝。

## 决策

### 1. 放开 TIFF Orientation 2..8 解析

- `TiffParser` 删除 `plan.Orientation != 1` 拒绝；像素解码按原存储方向进行。
- `ImageInfo.Orientation` 继续由 `TiffMetadata.ReadOrientation` 报告（IFD0 tag 274，ExifIFD 兜底，1..8 值域过滤，按页读取）；非法值按 1 处理。
- `DecodeCapability.Orientation` 增补到 TIFF：`ApplyOrientation = true` 对 `TryDecode` / `TryDecodeInto` / `TryReadInfo` / `TryDecodeRegion` / `TryReadPageInfo` / `TryDecodePage` 生效，5..8 交换宽高；方向转正改为直接取 `ImageInfo.Orientation`，不再重复扫描格式块。
- 浮点入口 `TryDecodeFloat` / `TryDecodeFloatInto` 在本 ADR 落地时不做方向转正；2026-12-17 由 ADR-037 修订为同样应用 `ApplyOrientation`，并补 InfoOnly 提前返回。
- 同步 `docs/format-scope.md`（删除 TIFF Orientation 2-8 排除项）、`docs/requirements.md` FR-D-13、`DecodeOptions.ApplyOrientation` 注释与能力矩阵生成产物。

### 2. 新增首帧统一入口 `TryDecodeFirstFrame` / `TryDecodeFirstFrameInto`

```csharp
bool TryDecodeFirstFrame(ReadOnlySpan<byte> data, out byte[] rgba, out ImageInfo info,
                         out DecodeError error, in DecodeOptions options = default);
bool TryDecodeFirstFrameInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride,
                             out ImageInfo info, out DecodeError error, in DecodeOptions options = default);
```

语义：

| 输入 | 行为 |
|---|---|
| 静态图（含静态 WebP、GIF/APNG 的静态退化） | 与 `TryDecode` / `TryDecodeInto` 等价 |
| 多页 TIFF | 解码第 0 页（复用 `TryDecodePage` 路径） |
| GIF / APNG | 沿用既有首帧解码 |
| 动画 WebP | 只解析并合成首个 `ANMF` 到透明画布，不解码也不校验后续帧（`WebpFrameReader.TryDecodeFirstFrame`）；后续帧损坏不影响首帧 |
| 其余格式 | 与 `TryDecode` / `TryDecodeInto` 等价 |

- 选项语义与既有入口一致：`PixelFormat` 转换、`ApplyOrientation`、`CancellationToken`（返回 `Cancelled`）、`MaxInputBytes` / `MaxEdge` / `MaxPixels` / `MaxWorkingSetBytes`、目标容量不足返回 `DestinationTooSmall`。
- 动画 WebP 返回的 `ImageInfo` 与 `TryReadInfo` 的 VP8X 容器口径一致：画布尺寸、alpha 标志、方向、ICC 存在性、`FrameCount` 为容器声明的总帧数。
- 不改变 `TryDecode` / `TryDecodeInto` 对多页 TIFF 与动画 WebP 的 `UnsupportedFeature` 契约（ADR-027 §5、ADR-032），测试继续锁定。

### 3. `TryReadInfo` 对多页 TIFF 返回第 0 页头信息

- `TiffCodec.TryDecode` 仅在 `InfoOnly` 模式放宽 `requireSinglePage`：`TryReadInfo` 对多页 TIFF 返回第 0 页的宽高、位深、alpha、方向与 ICC 信息。
- `ImageInfo.FrameCount` 对 TIFF 保持 1；页数查询走 `TryReadPageCount` / `TryReadPageInfo`。像素入口 `TryDecode` / `TryDecodeInto` 继续拒绝多页。
- 依据与 ADR-032 §3 对动画 WebP 的 InfoOnly 修复同类：查询类入口不应与结构入口互相矛盾（ADR-024）。

### 4. 文档纠正

- `ImageCodec.TryDecode` 的 XML 注释改为实际行为：GIF / APNG 返回首帧，动画 WebP 返回 `UnsupportedFeature`；指向 `TryDecodeFirstFrame` 与 `TryEnumerateFrames`。
- `ResizeOptions.PremultiplyAlpha` 补充说明：默认 `false` 为非预乘直通；源数据非预乘（如按 Rgb24/RGBA 直接读入）应保持 `false`，开启会改变半透明像素 RGB。

### 5. 版本与基线

按 ADR-027 §4：新增两个公开方法属次版本增量，更新 `src/ImgCs/PublicAPI.Unshipped.txt`、`tools/api-surface-baseline.json`、`tools/arch-invariants-baseline.json`（门面方法集合）与 `tools/freeze-manifest.json`；不修改任何公开 struct 布局。

## 不在范围

- 单页/单帧入口静默取第 0 页或首帧（维持 ADR-027 §5）。
- 将 TIFF 页数计入 `ImageInfo.FrameCount` 或 `TryReadAnimationInfo`。
- 浮点入口的方向转正。
- 跨格式动画转换与多页 TIFF 帧枚举。

## 后果

- 下游可删除自写的多页 TIFF / 动画 WebP 首帧回退与 TIFF Orientation 字节副本改写逻辑，统一调用 `TryDecodeFirstFrame`。
- 带 Orientation 2..8 的 TIFF（经典与 BigTIFF）可正常读取、解码与转正；`ApplyOrientation` 语义在四格式间统一。
- 动画 WebP 首帧场景不再解码全部帧，内存与 CPU 与画布/首帧规模相关。

## 验证

1. `TiffOrientationTests`：Orientation 6 原始解码、`ApplyOrientation` 转正与尺寸交换、`TryDecodeInto` 一致、按页方向、非法值按 1、BigTIFF 方向。
2. `FirstFrameTests`：静态 PNG/WebP 与 `TryDecode` 逐字节一致；多页 TIFF 返回第 0 页（含 Rgb24 布局与 `TryDecode` 仍拒绝）；动画 WebP 首帧与 `TryEnumerateFrames` 首帧一致、后续帧损坏仍成功、取消/容量/错误语义；`TryReadInfo` 多页 TIFF 返回第 0 页尺寸且 `FrameCount = 1`。
3. `CapabilityTableTests.OptionScopes_MatchDocumentedMatrix`：Orientation 能力覆盖 TIFF。
4. `dotnet test` 全绿；`dotnet tools/scripts/verify.cs` 全步通过（AOT 探针覆盖 `TryDecodeFirstFrame` / `TryDecodeFirstFrameInto`）。
