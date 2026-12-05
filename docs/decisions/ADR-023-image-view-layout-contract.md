# ADR-023：像素视图统一与几何布局契约

- 状态：已接受（2026-12-05）
- 决策人：项目负责人（「按问题清单完整修复」授权，Q1/Q2/Q3 按建议裁决）
- 关联：ADR-007、ADR-011、ADR-017、ADR-021、ADR-022

## 背景

2026-12-05 API 审计查出几何入口的布局契约漏洞：`ImageOps` 的 8 个几何入口（Resize、Crop、Pad、Transform、Thumbnail、ResizeToMode、Rotate、Affine）与 Quantize 只收 `(span, width, height, stride)`，内部校验硬编码 4 字节/像素（`ImageOps.Helpers.cs` 的 `Ensure(..., 4)`）。ADR-017 决策 2 已裁决「几何只吃 RGBA8」，但没有裁决非 RGBA8 输入如何失败，实际行为是：

| 输入布局 | 旧行为 |
|---|---|
| Rgba32 | 正确 |
| Bgra32 | 通道顺序无关的操作正确；Pad 背景色按 RGBA 写，错位 |
| Rgba64 / Rgb48 | stride 检查通过，按 4 字节解释，静默产出错误像素 |
| Rgb24 / Bgr24 / Gray8 / Gray16 | stride 不足被拒，错误码 `InvalidArgument`（语义应为布局不支持） |

`TryDecode(PixelFormat = Rgba64)` 后直接 `Resize` 是自然组合，旧实现静默出错，违反 ADR-007 对「不静默产出像素」的原则。

同时，公开面 `(span, width, height, stride)` 四元组在 Imaging 的 28 个入口重复出现，几何与滤镜的布局参数位置不一致（滤镜在 `destinationStride` 之后，几何没有）。

## 决策

### 1. 新增公开 `ImageView`

`ImgCs.Imaging.ImageView` 是 `readonly ref struct`，承载 `Pixels`、`Width`、`Height`、`Stride`、`Format`，提供解构 `Deconstruct` 与两个构造函数（默认 RGBA8、显式布局）。

- 28 个 `ImageOps` 入口的源参数统一改为 `in ImageView image`。
- `GetRotateSize` / `GetAffineSize` 保持 `(int sourceWidth, int sourceHeight, ...)`：它们不读像素，收视图会迫使调用方构造无意义的数据。
- `Quantize` 的输出是 `QuantizeResult`，同样收视图。

### 2. 几何布局契约：接受 Rgba32 与 Bgra32

几何内核（Resampler、Rotator、AffineTransform、Transform）按 4 字节通道独立搬运与插值，没有通道语义，因此 Bgra32 与 Rgba32 同样正确。入口校验改为 `EnsureGeometry`：布局不是 Rgba32/Bgra32 时返回 `UnsupportedFeature`，不再静默按 4 字节解释。

Pad 的背景色是唯一有通道语义的点，按布局写字节序：Rgba32 写 R,G,B,A；Bgra32 写 B,G,R,A。

Quantize 的 Wu 量化器按 RGBA 顺序取三通道，Bgra32 会换色，入口只接受 Rgba32，其余返回 `UnsupportedFeature`。

### 3. 拒绝 16 位布局

`Rgba64`、`Rgb48`、`Gray16` 不满足 bpp=4，统一返回 `UnsupportedFeature`。16 位输出与图像处理的组合留待消费方出现后独立评估，不在本轮扩展。

### 4. 破坏性变更

不保留 `(span, width, height, stride)` 旧签名，不建转发垫片（ADR-011 决策 5 的同一原则）。调用点一次性迁移：测试、bench 探针、AOT 探针共 193 处。

## 后果

- 公开 API 面：新增 1 个类型（10 个成员），26 个 `ImageOps` 方法签名变化，`PublicAPI.Shipped.txt` 同步。
- 调用方从 4 个位置参数变为 1 个视图构造，布局信息成为必然输入，无法遗漏。
- 几何入口的参数个数从 9 至 11 降到 6 至 9，门面参数上限门禁（`arch-invariants.mjs`）压力下降。
- 滤镜与几何的布局形态统一：都从视图取 `Format`，不再有「一半收 format 一半不收」的不对称。

## 验证

1. `dotnet build ImgCs.slnx -c Release`：0 警告 0 错误。
2. 981 个既有测试全绿（签名迁移不改行为）。
3. 新增 `ImagingLayoutContractTests` 18 个用例：6 种非 4 字节布局在 Resize/Crop/Transform/Rotate 上返回 `UnsupportedFeature`；Quantize 拒绝 Bgra32；Bgra32 的 Crop 逐字节保持；Bgra32 的 Pad 背景字节序；Rgba32 回归。
4. 门禁 mutation probe：把 `EnsureGeometry` 的判断改为恒假后，18 个用例中 14 个失败（12 个拒绝用例加 2 个派生用例），证明测试能抓住放行；恢复后全绿。
5. `node tools/doc-symbol-check.mjs --check` 通过（README 示例同步为视图写法）。
