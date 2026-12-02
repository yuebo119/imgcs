# ADR-017：Imaging 通用化（Primitives 层、多布局滤镜、滤镜扩集）

- 状态：已接受（2026-12-02，项目负责人按本轮任务显式裁决）
- 决策人：项目负责人
- 关联：ADR-001（分层）、ADR-003（内存）、ADR-009（Core 定位）、ADR-013（Imaging 层）、ADR-016（滤镜最小集）、`requirements.md` §2.6
- 说明：本 ADR 就三件事做出裁决：新建 `ImgCs.Primitives` 层以解耦 Imaging 对 Core 的依赖；滤镜支持多像素布局；滤镜集合从 7 项扩到 17 项。ADR-016 范围表中「卷积类（高斯模糊/USM）、合成类（贴图/遮罩/叠字）」两行就本节列出的具体项被本 ADR supersede，其余排除项（叠字、元数据、EXIF 自动转正）维持不做。

## 背景

ADR-016 落地了 7 项逐像素滤镜，范围表明确排除卷积类与合成类。本轮需求来自两个方向：

1. **能力覆盖**：Hugo 模板的 `images.*` 滤镜集共 23 项，其中纯像素操作约 18 项。imgcs 已覆盖 9 项（7 滤镜 + Pad + Quantize），缺口集中在色彩变换（Hue/ColorBalance/Colorize）、卷积（GaussianBlur/UnsharpMask）与合成（Overlay/Mask）。
2. **通用性**：`ImgCs.Imaging` 定位为上层可选模块，但引用它就必须带上 `ImgCs.Core` 的全部编解码代码。对「只想要图像处理」的消费者，这是无谓的体积负担。

同时暴露两个既有约束的代价：

- `Filters.cs` 七个函数统一硬编码 `p = x * 4`，只接受 RGBA8。解码层已支持 5 种 `PixelFormat`（FR-D-09），但滤镜吃不下 RGB24/Gray8 的输出。
- `GetBytesPerPixel` 落在门面 `ImageCodec`（`src/ImgCs/ImageCodec.cs:134`），Imaging 无法复用（会形成反向依赖）。

## 决策

### 1. 新建 `ImgCs.Primitives` 层

```
ImgCs → Codecs.* → Core → Primitives → Abstractions
                     ↓                      ↑
                  Imaging ──────────────────┘
```

- `ImgCs.Primitives` 是**平台无关的最小原语层**，只引用 `ImgCs.Abstractions`，全部类型 `internal`（与 Core 同模式，经 `InternalsVisibleTo` 对外）。
- 迁入两个类型：`BufferPool`（原 `Core/Memory/`）、`WuQuantizer` 连同 `QuantizeStatus`/`QuantizedImage`（原 `Core/Pixels/`）。
- 新增 `PixelFormatInfo`：`BytesPerPixel(PixelFormat)` 与通道偏移推导。门面 `ImageCodec.GetBytesPerPixel` 改为纯转发，公开签名与行为不变。
- 迁出后的 `ImgCs.Core` 仍保留 `PixelOps`、压缩封装、位流、校验和等编解码专用原语。

**为什么是新层而不是复制或下沉 Abstractions**：

| 方案 | 否决理由 |
|---|---|
| 在 Imaging 内复制一份 | `BufferPool` 237 行 + `WuQuantizer` 405 行，两份实现。量化器历史上修过 6 轮（桶坐标 +1、方差切分、容斥符号等），同步成本与分叉风险都不接受 |
| 下沉到 Abstractions | Abstractions 的语义是「公共契约」（格式枚举、错误码、选项结构），塞进内存池与量化实现会让它同时承担契约与实现，语义混杂 |
| 新建 Primitives | 语义单一（原语），依赖边只增一条，单一实现 |

**代价**：工程数从 15 增至 16；Core 与 Imaging 各多一条 `ProjectReference`。这是显式的架构成本，接受。

### 2. 多布局滤镜

- 滤镜的像素布局参数直接复用 `ImgCs.PixelFormat`（Rgba32/Bgra32/Rgb24/Bgr24/Gray8），不新建枚举。
- **理由**：五成员正是滤镜需要支持的集合；解码输出布局与滤镜输入布局用同一枚举，调用方解码后可直接喂滤镜，无需转换映射；`Imaging_ReferencesCoreAndAbstractionsOnly` 测试本就允许 Imaging 引用 Abstractions。
- 覆盖范围：**仅滤镜**（17 项）。几何操作（Resize/Crop/Pad/Transform/Rotate/Affine/Thumbnail/ResizeToMode）继续只吃 RGBA8——它们的重采样与逆映射内核按 4 通道累加硬编码，通用化的收益远低于成本。
- 签名形态：布局参数放在 `destinationStride` 之后、选项参数之前。

```csharp
public static bool Invert(
    ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int sourceStride,
    Span<byte> destination, int destinationStride,
    PixelFormat format,
    out ProcessingError error)
```

- **破坏性变更**：不保留旧 RGBA8 重载。7 个现有滤镜的 28 处调用点（测试 24 + AOT 探针 4）同步加 `PixelFormat.Rgba32`。理由是保留双形态会让 API 面翻倍，而滤镜是上层可选模块、调用方有限。

### 3. 布局语义

| 布局 | bpp | 通道偏移 (R,G,B,A) | 滤镜行为 |
|---|---:|---|---|
| Rgba32 | 4 | 0,1,2,3 | 全 17 项 |
| Bgra32 | 4 | 2,1,0,3 | 全 17 项 |
| Rgb24 | 3 | 0,1,2,-1 | 无 alpha 存储，alpha 相关操作（Opacity）返回 `UnsupportedFeature`；其余 16 项正常 |
| Bgr24 | 3 | 2,1,0,-1 | 同上 |
| Gray8 | 1 | 0,0,0,-1 | 色彩相关操作（Hue/ColorBalance/Colorize/Saturation/Sepia）返回 `UnsupportedFeature`；其余正常（单通道生效） |

- 容量校验按 bpp：`stride >= width * bpp`，且 `length >= stride * (height-1) + width * bpp`。
- 未知枚举值返回 `InvalidArgument`。

### 4. 滤镜集合扩到 17 项

| 档 | 项 | 说明 |
|---|---|---|
| 现有 | Grayscale、Invert、Sepia、Brightness、Contrast、Saturation、Gamma | ADR-016 已落地，本 ADR 只加多布局 |
| 一 | Hue、ColorBalance、Colorize、Opacity、Sigmoid | 逐像素，复用 `Filters.cs` 结构 |
| 二 | GaussianBlur、UnsharpMask | 可分离卷积，新建 `Convolution.cs` |
| 三 | Pixelate、Overlay、Mask | 组合类；Overlay 与 Mask 需第二图输入 |

**双输入形态**：`Overlay`/`Mask` 接受同尺寸的第二图，尺寸不一致返回 `InvalidArgument`，不做隐式缩放（隐式重采样会让调用方失去对采样器的控制）。

**明确不做**（ADR-016 原排除项中维持的部分）：叠字（`Text`）、元数据写入（`Meta`）、spec 包装（`Process`）、EXIF 自动转正（`AutoOrient`，需字段级解析，与 `format-scope.md` 拒绝 Orientation 2-8 冲突）。

### 5. 法律与合规

上述滤镜均为公开图像处理算法：HSV 色相旋转、三通道增益、S 曲线、可分离高斯卷积、反锐化掩模、块平均、四种混合模式、alpha/亮度遮罩。无新增专利风险。净室约束不变：只读公开资料，不读不抄对照实现源码；NR-06 名称纪律不变。

## 影响

- `requirements.md`：FR-P-06 扩写为 17 项并说明多布局；新增 FR-P-10（多布局滤镜）、FR-P-11（色彩变换滤镜）、FR-P-12（卷积滤镜）、FR-P-13（合成滤镜）。
- `architecture.md`：§2 分层图加 Primitives；§2.1 Core 定位表移除 `BufferPool`；§13 ADR 索引加本 ADR。
- `task-plan.md`：新增 M12 里程碑与 T-M12-01~08；裁决记录补 D-15。
- `README.md`：图像处理节滤镜表扩到 17 项并说明多布局。
- 架构测试：新增 `Primitives_ReferencesOnlyAbstractions`、`Primitives_IsInternalOnly`；`Imaging_ReferencesCoreAndAbstractionsOnly` 的引用数断言从 2 改为 3。
- AOT 探针补 10 项新滤镜与多布局用例；bench 新增 `ImagingFiltersProbe`。
- 滤镜不进 `perf-thresholds.md` 判定（沿用 ADR-013「处理层不设紧性能阈值」）；卷积两项须给出 bench 数字并记录。

## 风险

| 风险 | 应对 |
|---|---|
| 多布局让热循环变慢 | **已实测并处置**：通用布局路径让 RGBA8 慢 15% 以上（Grayscale 4.59→5.55 ms、Invert 3.08→3.58、Gamma 2.24→2.52，三批稳定复现），触发本条双形态条款。把 `Layout` 属性改字段后无改善，真实原因是逐像素的 `if (alphaOffset >= 0)` 分支与 `x * bpp` 运行时乘法。处置：每个滤镜两套实现，`XxxRgba32` 为偏移与 bpp 均为编译期常量的快路径，`XxxLayout` 为通用路径，`ImageOps` 入口按 `format == Rgba32` 分派一次。结果 RGBA8 回到并优于基线（快 0–6%），非默认布局走通用路径 |
| 拆层破坏既有构建 | 逐文件 `git mv` 保留历史；每步跑 build + 架构测试 + 全量测试 |
| 门面 `GetBytesPerPixel` 行为变化 | 改为纯转发，`DecodePixelFormatTests` 全过即证明等价 |

## 未决

- 16 位与预乘 alpha 布局仍为后续可选，需独立评估消费方。
- 合成类目前只支持同尺寸双输入；异尺寸（含定位与缩放策略）留待消费方出现后再定形态。
