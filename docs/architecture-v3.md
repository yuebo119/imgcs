# 架构 v3：能力驱动的统一编解码架构

> 状态：提案（2026-12-02）。对应 ADR-022。本文件与 `docs/architecture.md`（v2）并存，v2 在 v3 落地前仍是运行代码的事实描述。
> 论证：`docs/architecture-v3-argument.md` 逐条评估了本文件的七项决策，修正了三处结论（分层、16 位分两步、SharedSource 降为实验）。实施顺序见第 9 节的分层。
> 输入：`docs/requirements.md` v1.6、`docs/format-scope.md`、ADR-001 至 ADR-021、121 个源文件（31,619 行）、`tests/` 下 523 个测试方法（Fact 与 Theory 属性数）与 11 项架构测试的实测结构。

## 0. 摘要

v3 把三件散落的知识收敛为单一事实源。

| 收敛对象 | 现状 | v3 |
|---|---|---|
| 能力矩阵 | 公开 API、门面分派、codec 防御性检查三处分别表达 | `CodecCapabilityTable` 一处定义，门面/文档/测试从它派生 |
| 输出域 | byte span 与 float span 各走一套入口与校验 | `DecodeJob` 携带域，codec 按域分支，校验只在一处 |
| 文件职责 | 按功能追加顺序增长 | 七类固定职责，超过 400 行进入拆分队列 |

三条可判定的完成标准：

1. 样板位置从 3 处降到 1 处。当前接入一个能力要同时改门面入口、门面分派、codec 防御性检查；v3 后只需在能力表加一位，实现本体另计。实测单个能力落地改动 2 到 11 个 src 文件（中位数 5），其中真正属于样板的约 2 处，见论证稿 3.2。
2. 同一格式的同一解码语义只允许一个入口。当前 TIFF 有四个解码入口（`TryDecode`、`TryDecodePage`、`TryDecodeFloat`、`TryDecodeFloatInto`），EXR 的浮点走独立签名（`ExrCodec.TryDecode(…, Span<float>, …)`），PNG 的解码语义分布在 `PngCodec.TryDecode`、`PngDecoder.TryDecodeRows`（行窗口）、`PngFrameReader.TryEnumerate`（帧）三处。
3. 16 位源请求 16 位输出时不静默降质。当前经 8 位中转丢低 8 位且无任何提示。首版达成方式见论证稿 2.3：先显式拒绝（约 10 行），直写通路待消费方证据。

## 1. 现状诊断

### 1.1 入口面 42 个公开方法，7 个独立维度

`ImageCodec` 分 9 个分部文件，公开静态方法 42 个。它们沿以下维度组合，但没有任何一个类型描述这个组合空间：

| 维度 | 取值 |
|---|---|
| 格式 | 13 种（`ImageFormat` 另有 `Unknown`） |
| 操作 | 读头、整图解、编码、元数据、帧枚举、页读取 |
| 输出域 | `Span<byte>`、`Span<float>`、分配型 `byte[]`、分配型 `float[]` |
| 范围 | 整图、行窗口、矩形区域 |
| 布局 | 8 个 `PixelFormat` 值 |
| 形态变换 | EXIF Orientation、DCT 缩放 |
| 输入来源 | span、`Stream` |

分部文件与它承担的维度：

| 文件 | 行数 | 承担维度 |
|---|---:|---|
| `ImageCodec.cs` | 287 | 识别、读头、整图解、编码上限、布局转换 |
| `ImageCodec.Icon.cs` | 257 | 多帧图标编码 |
| `ImageCodec.Stream.cs` | 152 | Stream 输入 |
| `ImageCodec.Encode.cs` | 117 | 12 个强类型编码入口（覆盖 11 种格式，WebP 有损与无损各一个） |
| `ImageCodec.Float.cs` | 126 | 浮点输出域 |
| `ImageCodec.TiffPages.cs` | 123 | 多页（名字带格式） |
| `ImageCodec.Region.cs` | 113 | 矩形区域 |
| `ImageCodec.Animation.cs` | 80 | 帧枚举 |
| `ImageCodec.Metadata.cs` | 52 | 元数据块 |

### 1.2 同一校验在 3 到 6 处重复实现

| 校验 | 出现位置 |
|---|---|
| stride × height 容量（末行不计填充） | `ImageCodec.cs:66`、`ImageCodec.cs:219`、`ImageCodec.Region.cs:40`、`DecodeRequest.TryPrepare`、`DestinationGuard.Ensure`、`TiffCodec.TryDecodeFloatInto:109` |
| 输入字节上限 | `DecodeRequest.TryPrepare:71`、`ImageCodec.Stream.cs:70`、`:110`、`:125`、`ImageCodec.Animation.cs:35`、`TiffCodec.TryParseFloatPlan:137` |
| 布局有效性（bpp 非零） | `ImageCodec.cs:37`、`ImageCodec.cs:116`、`ImageCodec.Region.cs:33` |

重复的直接后果是行为漂移。`TryDecodeFloat` 路径检查 `MaxInputBytes`，`TryDecodeRegion` 路径在进入整图解码前不检查，只在 `TryReadInfo` 内部间接检查一次。新增一条入口时漏掉某一项，现有测试不会红。

### 1.3 能力矩阵有三个表达位置，且互不校验

以"浮点解码"为例：

| 位置 | 表达方式 |
|---|---|
| 公开 API | `TryDecodeFloat`、`TryDecodeFloatInto`、`TryEncodeFloat` 两个重载、`GetMaxEncodedSizeFloat` |
| 门面分派 | `ImageCodec.Float.cs` 内按 `ImageFormat.Tiff` 与 `ImageFormat.Exr` 分支 |
| codec 实现 | `TiffCodec.TryParseFloatPlan` 判 `file.IsFloat`；`ExrCodec.TryDecode` 用完全不同的签名 `(ReadOnlySpan<byte>, ExrHeader, Span<float>, int, out DecodeError)` |

其余能力的分布：

| 能力 | 公开 API | 门面分派 | codec 实现 |
|---|---|---|---|
| 多页 | `TryReadTiffPageCount`、`TryDecodeTiffPage` | `ImageCodec.TiffPages.cs` | `TiffCodec.TryDecodePage(in DecodeRequest, int pageIndex, bool requireSinglePage, out DecodeResult)` |
| 帧枚举 | `TryEnumerateFrames` | `ImageCodec.Animation.cs` 的 switch 加静态图回退 | `GifFrameReader.TryEnumerate`、`PngFrameReader.TryEnumerate`、`WebpFrameReader.TryEnumerate` 三份独立实现 |
| 区域 | `TryDecodeRegion` | `ImageCodec.Region.cs` 硬编码 PNG 与整宽条件 | `PngDecoder.TryDecodeRows(…, rowStart, rowEnd, …)` |
| 缩放 | `DecodeOptions.ScaleDenom` | 无任何检查，其它格式静默忽略 | `JpegScaledDecoder.TryDecode` 独立入口 |
| 布局 | `DecodeOptions.PixelFormat` | 门面中转，codec 零感知 | 无 |

`docs/format-scope.md` 第 2 节的两张矩阵是第四个独立表达，由人工维护。`format-scope.md` 第 5 节要求的"每格式一个 `XxxCapabilityTests`，逐格断言矩阵内可解可编"是第五个。五处之间没有机械绑定。

### 1.4 输出域分裂导致 float 路径自己实现一遍前半段

`DecodeRequest` 的目标字段是 `PixelDestination`，成员只有 `Span<byte>` 与 `int Stride`。`DecodeResult` 的分配字段是 `byte[]?`。浮点输出无法进入这个模型，因此：

- `TiffCodec.TryDecodeFloat` 自行 `new float[]`、自行校验 `options.IsValid`、自行算 `file.Width * 4` 的 stride。
- `TiffCodec.TryDecodeFloatInto` 自行校验 `strideFloats < file.Width * 4` 与 `destination.Length`。
- `ExrCodec` 的 float 入口与 TIFF 不同形，门面 `ImageCodec.Float.cs` 需要分别适配。

### 1.5 16 位输出丢失源精度

`PixelOps.RgbaToRgba64` 的唯一实现是 `(ushort)(row[x] * 257)`，源类型为 `ReadOnlySpan<byte>`。所有 codec 都只写 RGBA8 目标（`PixelDestination.Pixels` 为 `Span<byte>`，codec 内 `PixelFormat` 引用数为 0）。因此：

| 源 | 请求 `Rgba64` | 实际链路 | 精度 |
|---|---|---|---|
| 8 位 PNG | 正确 | 8 位解出 → `v × 257` | 无损 |
| 16 位 PNG | 期望保留 16 位 | 16 位解到 8 位 → `v × 257` | 丢低 8 位 |
| 16 位 TIFF | 期望保留 16 位 | 同上 | 丢低 8 位 |
| 16 位 PBM | 期望保留 16 位 | 同上 | 丢低 8 位 |

`HighDepthOutputTests` 的 10 个测试方法全部使用 8 位源，没有一条覆盖 16 位源保精度。`requirements.md` FR-D-09 的验收方式也只写了 8 位源升位，需求侧同样没有这个约束。

### 1.6 文件粒度：按追加顺序增长

| 文件 | 行数 | 承担的职责 |
|---|---:|---|
| `Webp/Vp8/Vp8Decoder.cs` | 2116 | 头解析、令牌解码、系数重建、环路滤波、写出 |
| `Webp/Vp8lDecoder.cs` | 1605 | 头、前缀码、四类变换、主循环、缓存 |
| `Gif/GifCodec.cs` | 1381 | 解码、编码、LZW、量化、诊断字段 |
| `Webp/Vp8lEncoder.cs` | 1255 | 预测、匹配、前缀码、写位 |
| `Jpeg/JpegProgressiveDecoder.cs` | 1155 | 扫描解析、系数缓冲、精修、重建 |
| `Imaging/ImageOps.cs` | 1086 | 几何、17 项滤镜包装、任意角度变换、量化 |
| `Jpeg/JpegEncoder.cs` | 861 | 采样、FDCT、量化、熵写 |
| `Tiff/TiffDecoder.cs` | 766 | 条带、平铺、浮点、预测 |
| `Imaging/Filters.cs` | 633 | 17 项滤镜 × 2 形态 = 34 个方法 |
| `Jpeg/Kernels/Upsample.cs` | 629 | 全部采样率组合 |

对照组是 `ImgCs.Codecs.Png`：Parser 196、Decoder 513、Encoder 427、FrameReader 403、Metadata 175、Kernels 2 个文件。同一格式的职责被切成六个文件，每个文件有单一入口。这说明目标形态在本仓库已有先例，不是外部范式。

按 400 行阈值实测，`src/` 下共 23 个文件超限（121 个文件的 19%），上表列的是其中超过 600 行的前 10 个。完整清单与逐文件行数由 `tools/file-size-check.mjs` 输出，并存档在 `tools/file-size-baseline.txt`。

`GifCodec.cs` 的混合职责曾在 ADR-009 决策 4 中经负责人裁决"只改文档不重排"，理由是当时 GIF 未进入优化轮。v3 把它重新列为待拆分项，触发条件是 GIF 编码进入优化轮或本文件再次超过 1500 行。

### 1.7 程序集边界是性能约束，不是组织偏好

`architecture.md` 第 2.1 节记录了 `JpegHuffmanTable`（281 行）与 `EntropyBitReader`（223 行）留在 Core 的原因：迁回 Jpeg 程序集后，背靠背四批 A/B 显示渐进式解码慢 1 到 2 ms，迁移已回滚（BL-42）。

根因在 JIT 行为：跨程序集调用不内联，实测记录见项目记忆 `cross-assembly-inline-jit-limit`。该条记录同时给出反例：熵多符号批量在跨程序集下实测 1.10 到 1.11×，未达门槛（BL-40）。

这条事实对架构设计的含义是：程序集边界决定哪些调用成本可以被消除。把它当成"代码放置的偏好"会在优化时反复撞墙。v3 把它升级为显式规则（见 2.4），并给 BL-42 的复活条件（AOT 形态重测）。

### 1.8 功能设计的六处不一致

| 项 | 表现 | 影响 |
|---|---|---|
| 16 位源精度 | 见 1.5 | 数据静默降质 |
| `ScaleDenom` 适用域 | 只对 JPEG 生效，其它格式静默忽略 | 调用方无法从 API 得知 |
| `ApplyOrientation` 适用域 | 只对 JPEG 生效；TIFF 的 2..8 在解析期拒绝 | 两个格式的用户预期不同 |
| 区域快路径条件 | 仅 PNG 且 `region.X == 0` 且整宽 | 同一 API 的性能差一个量级，调用方不可预判 |
| 帧枚举失败语义 | 返回 `false` 时 `frames` 可能已部分填充 | 无回滚契约，调用方无法安全重试 |
| 帧枚举内存 | 每帧整画布，`O(帧数 × 画布)` | 长动画不可用 |

## 2. 设计原则（v3）

按约束强度排序，冲突时上位覆盖下位。

| 序 | 原则 | 落地形式 |
|---|---|---|
| 1 | 能力单一事实源 | 能力位只在 `CodecCapabilityTable` 定义；文档矩阵与测试由 `tools/capability-matrix.mjs` 生成 |
| 2 | 一次解析，一次校验 | 选项解析在 `DecodeContext.From`，输入与目标校验在 `DecodeJob.TryPrepare`，两者之外不出现第二份 |
| 3 | 输出域属于请求 | `OutputSink` 携带域，codec 按域分支；调用方按重载区分，不靠方法名后缀承担语义 |
| 4 | 热路径与使用者同程序集 | 出现在每符号或每像素循环里的类型必须编入使用者程序集；跨程序集只放入口级类型 |
| 5 | 文件职责固定 | Parser / Decoder / Encoder / FrameReader / Metadata / Plan / Kernels 七类；单文件 400 行上限 |
| 6 | 妥协带证据与门禁 | 有实测反对的改造不做，登记原因与复活条件；不因"理论上更对"而推翻实测 |

原则 3 与原则 6 有张力：ADR-021 刚刚把浮点入口统一为 `Float` 后缀，原则 3 会倾向于改成 `Span<float>` 重载。v3 的处理是保留后缀（尊重 ADR-021 的裁决），但把"域"作为能力位与 Job 字段显式建模，让后缀只承担"这是专用能力"的标记，不再承担实现上的分叉。

## 3. 目标分层

```
src/
├── ImgCs.Abstractions/      公开契约：枚举、选项、结果、能力描述（公开只读视图）
├── ImgCs.Primitives/        最小原语：池、布局推导、量化、方向重排（internal）
├── ImgCs.Core/              入口级共享原语：守卫、选项解析、SIMD 探测、压缩封装、诊断门
├── SharedSource/            ★ 源码共享（不产出程序集）
│   ├── Entropy/             BitReader、Huffman 基元
│   ├── Hashing/             Crc32
│   └── Pixels/              PixelOps 热段
├── ImgCs.Codecs.Bmp|Exr|Gif|Icon|Jpeg|Pbm|Png|Qoi|Tga|Tiff|Webp/
├── ImgCs.Imaging/           图像处理：几何、重采样、滤镜、合成、量化
└── ImgCs/                   门面：识别、能力查表、流水线、后处理
```

依赖方向：`ImgCs → Codecs.* → Core → Primitives → Abstractions`。`ImgCs.Imaging → Primitives + Abstractions`。同层 Codecs 零引用。

### 3.1 SharedSource 的机制与边界

`SharedSource/` 不产出程序集，由目标项目用 `<Compile Include>` 链接进来：

```xml
<!-- Directory.Build.props 中提供变量与默认关闭 -->
<PropertyGroup>
  <SharedSourceRoot>$(MSBuildThisFileDirectory)src/SharedSource</SharedSourceRoot>
</PropertyGroup>

<!-- 目标项目 opt-in -->
<ItemGroup>
  <Compile Include="$(SharedSourceRoot)/Entropy/*.cs" Link="Shared/Entropy/%(Filename)%(Extension)" />
</ItemGroup>
```

准入条件（三条同时成立才允许进 SharedSource）：

1. 该类型出现在每符号或每像素的循环里，跨程序集调用成本已被实测证明显著。
2. 该类型的语义不属于某一个格式（`BitReader`、`Crc32`、`PixelOps` 满足；`JpegHuffmanTable` 不满足，它只服务 JPEG）。
3. 链接进目标程序集后，`ab-verify` 显示方向为正或噪声带内不倒退。

第三条是对 BL-42 的直接回应。BL-42 的结论是"移动类型可能因代码布局变慢"，所以 SharedSource 是按需启用的机制，不是默认全量搬移。每个启用点必须带 `ab-verify` 记录与回退方案。

首批候选（按预期收益排序，均需单独取证）：

| 候选 | 当前状态 | 预期形态 |
|---|---|---|
| `EntropyBitReader` | Core，仅 Jpeg 引用 | 链接进 Jpeg 程序集，删除 Core 副本；BL-42 复活条件为"AOT 形态重测"，本项在 AOT 形态下先测 |
| `JpegHuffmanTable` | Core，仅 Jpeg 引用 | 同上；若 AOT 形态下仍无收益，保留在 Core 并登记为已证伪 |
| `Crc32` | Core，仅 Png 引用 | Png 的 inflate 后校验在每块循环里，链接进 Png 程序集 |
| `PixelOps` 热段 | Core，8 个 Codec 引用 | 只对"每像素"段（RGBA→BGRA、灰度、升位）链接，冷段留在 Core |

## 4. 核心模型

### 4.1 CodecCapabilityTable

```csharp
namespace ImgCs.Core.Capabilities;

[Flags]
internal enum DecodeCapability : ushort
{
    None        = 0,
    Info        = 1 << 0,   // TryReadInfo
    Rgba8       = 1 << 1,   // 整图 8 位输出
    Window      = 1 << 2,   // 行窗口快路径（区域解码不全图展开）
    Depth16     = 1 << 3,   // 直接产出 16 位，不经 8 位中转（后续能力，本轮无格式声明）
    Float32     = 1 << 4,   // 浮点专用输出域
    Frames      = 1 << 5,   // 帧枚举
    Pages       = 1 << 6,   // 多页
    Metadata    = 1 << 7,   // 元数据块
    Orientation = 1 << 8,   // EXIF 方向重排
    Scale       = 1 << 9,   // DCT 缩放
}

[Flags]
internal enum EncodeCapability : ushort
{
    None     = 0,
    Rgba8    = 1 << 0,
    Float32  = 1 << 1,
    Frames   = 1 << 2,      // 多尺寸图标
    Tiles    = 1 << 3,      // 平铺编码
    Lossy    = 1 << 4,
}

internal readonly struct CodecEntry
{
    public readonly ImageFormat Format;
    public readonly DecodeCapability Decode;
    public readonly EncodeCapability Encode;
    public readonly byte MaxSourceBits;   // 1、2、4、8、16、32
    public readonly DecodeCapability OptionScopes;  // 该格式会让哪些形态选项产生效果
}
```

表形态：`ReadOnlySpan<CodecEntry>`，13 行，按 `(int)ImageFormat` 顺序排列，查表为数组索引。

`OptionScopes` 解决 1.8 的选项适用域问题。门面在解析选项时，若请求了某形态选项而该格式不在 `OptionScopes` 里，按以下规则处理：

| 选项类别 | 字段 | 不适用时行为 |
|---|---|---|
| 约束类 | `MaxEdge`、`MaxPixels`、`MaxInputBytes` | 必须生效，所有入口一致 |
| 形态类 | `PixelFormat`、`ApplyOrientation`、`ScaleDenom` | 不生效，但不算错误；`ImageInfo` 报告实际输出形态 |

这条规则要写进 `DecodeOptions` 的文档与能力表测试。当前 `ScaleDenom` 静默忽略、`ApplyOrientation` 静默不做，属于"规则存在但未声明"，v3 把它显式化。

派生工具：

| 命令 | 作用 |
|---|---|
| `node tools/capability-matrix.mjs` | 从表生成 `docs/format-scope.md` 第 2 节两张矩阵 |
| `node tools/capability-matrix.mjs --check` | 表与文档双向一致，不一致 exit 1 |
| `node tools/capability-matrix.mjs --coverage` | 表与 `CapabilityTests` 用例的覆盖矩阵，缺格报红 |

### 4.2 DecodeJob：唯一的解码请求

```csharp
namespace ImgCs.Core;

internal enum OutputDomain : byte { Bytes8, Bytes16, Float32 }

internal readonly ref struct OutputSink
{
    public readonly OutputDomain Domain;
    public readonly Span<byte> Bytes;        // Bytes8 / Bytes16
    public readonly Span<float> Floats;      // Float32
    public readonly int StrideBytes;         // Bytes8 / Bytes16；Float32 时为 strideFloats * 4
    public readonly int StrideFloats;        // Float32
}

internal enum ScopeKind : byte { Whole, RowWindow, Region, Frame, Page }

internal readonly ref struct JobScope
{
    public readonly ScopeKind Kind;
    public readonly int RowStart;
    public readonly int RowEnd;
    public readonly PixelRegion Region;
    public readonly int FrameIndex;
    public readonly int PageIndex;
}

internal readonly ref struct DecodeJob
{
    public readonly ReadOnlySpan<byte> Input;
    public readonly DecodeContext Context;
    public readonly OutputSink Sink;
    public readonly JobScope Scope;
}
```

`DecodeResult` 的分配字段改为零装箱的联合：

```csharp
internal readonly struct AllocatedPixels
{
    public readonly byte[]? Bytes;
    public readonly float[]? Floats;
    public bool IsEmpty => Bytes is null && Floats is null;
}

internal readonly struct DecodeResult
{
    public readonly ImageInfo Info;
    public readonly DecodeError Error;
    public readonly AllocatedPixels Allocated;
}
```

`DecodeJob.TryPrepare` 是唯一的校验与分配点，承担现在散在六处的职责：

```csharp
internal readonly ref struct DecodeJob
{
    public bool TryPrepare(ImageInfo info, out OutputSink sink, out AllocatedPixels allocated, out DecodeError error)
    {
        // 1. MaxInputBytes / MaxEdge / MaxPixels（约束类，所有域一致）
        // 2. 请求的输出域与能力表是否允许（Bytes16 可降为 Bytes8 再升位；Float32 不可降级）
        // 3. RowWindow / Region 的目标行数（窗口高度，不是整图高度）
        // 4. 目标容量（DestinationGuard 单一实现）
        // 5. 分配型：按域分配 byte[] 或 float[]
    }
}
```

输出域降级链：请求 `Bytes16` 时按源位深分两类处理。

| 源位深 | 行为 | 依据 |
|---|---|---|
| 8 | 走"解 8 位再升位"（`v * 257`），无损 | FR-D-09 现有承诺，测试已覆盖 |
| 大于 8 | 返回 `UnsupportedFeature` | 论证稿 2.3 的 A2 方案，消除静默降质 |

`Depth16` 直写能力（格式直接写 16 位目标）作为后续能力项，复活条件是出现需要 16 位直出的消费方。本轮不引入该能力位。

### 4.3 门面流水线

```csharp
namespace ImgCs;

internal static class DecodePipeline
{
    public static bool Run(
        ReadOnlySpan<byte> input,
        in OutputSink sink,
        in DecodeOptions options,
        in JobScope scope,
        out DecodeOutcome outcome);
}

internal readonly struct DecodeOutcome
{
    public readonly ImageInfo Info;
    public readonly DecodeError Error;
    public readonly AllocatedPixels Allocated;
}
```

`Run` 的固定五步：

```
1  Detect      FormatDetector.Detect(input)                      无分配
2  Check       CodecCapabilityTable.Check(format, request)       不支持则直接返回
3  Resolve     DecodeContext.From(options, capability)           选项值快照
4  Dispatch    CodecDispatch.TryDecode(job)                      每图一次 switch
5  Post        FacadePost.Apply(job, outcome)                    布局转换、方向、裁剪
```

`CodecDispatch` 保留静态 switch（ADR-009 的裁决，理由见 `docs/design/extreme-redesign-plan.md` 3.2：门面每图一次，函数指针表省的分支在此量级可忽略）。v3 唯一改动是把 EXR 的 `InfoOnly` 特例与图标的三格式共用分支移进能力表判断，switch 内不再有格式特例。

`FacadePost` 承担三件事，全部只在一处实现：

| 职责 | 现状位置 | v3 位置 |
|---|---|---|
| 布局转换（8 种 `PixelFormat`） | `ImageCodec.cs:210` `TryConvertInto` | `FacadePost.ConvertLayout` |
| EXIF 方向重排 | `ImageCodec.cs:93` `TryApplyOrientation` | `FacadePost.ApplyOrientation` |
| 区域裁剪（非快路径） | `ImageCodec.Region.cs:84` | `FacadePost.CropRegion` |

### 4.4 codec 的七个固定位置

每个格式项目按需实现以下位置，文件名固定，不按格式变体扩展：

| 位置 | 职责 | 必须实现 |
|---|---|---|
| `XxxCodec.cs` | 三个入口：`TryDecode(in DecodeJob, out DecodeResult)`、`TryEncode(in EncodeRequest<T>, out EncodeResult)`、`GetMaxEncodedSize(int, int)` | 是 |
| `XxxParser.cs` | 结构与头解析，产出栈上 `XxxPlan` | 是 |
| `XxxDecoder.cs` | 解码主流程编排，调 `Kernels/` | 解码格式 |
| `XxxEncoder.cs` | 编码主流程编排，调 `Kernels/` | 编码格式 |
| `XxxFrameReader.cs` | 帧枚举与合成 | 多帧格式 |
| `XxxMetadata.cs` | 元数据块提取 | 有元数据的格式 |
| `XxxPlan.cs` | 复杂容器计划（栈上，引用输入切片） | 复杂容器 |
| `Kernels/` | 一算法一文件，文件头 `kernel:` 与 `falsified:` | 有热内核的格式 |

`XxxCodec.cs` 的 `TryDecode` 内部固定五步，不允许跳过：

```csharp
public static bool TryDecode(in DecodeJob job, out DecodeResult result)
{
    // 1. Parser.TryParse → XxxPlan
    // 2. 构造 ImageInfo
    // 3. job.TryPrepare(info, out sink, out allocated, out error)
    // 4. Scope 分派（Whole / RowWindow / Frame / Page），不支持的 scope 在此断言
    // 5. XxxDecoder.Decode(plan, job, sink)
}
```

这条结构让"能力声明"与"代码路径"一一对应：能力表声明了什么 scope，`TryDecode` 里就有对应分支。

### 4.5 Imaging 层的模型

现状问题：`ImageOps` 是 17 个滤镜包装加 5 个几何加 3 个变换的桶文件（1086 行）；`Filters` 里每个滤镜有 `XxxRgba32` 与 `Xxx(…, in Layout)` 两份实现（34 个方法，633 行）。

双形态本身是有实测依据的选择（通用布局路径让 RGBA8 慢 15% 到 24%，见项目记忆 `imaging-generalization-2026-12-02`），v3 保留双形态，改组织方式：

```
src/ImgCs.Imaging/
├── ImagingTypes.cs            全部选项与枚举（只有类型定义，无逻辑）
├── ImagingPipeline.cs         ★ 统一前置校验 + Layout 解析 + 滤镜分派
├── Filters/
│   ├── PixelFilters.cs        12 项逐像素（含 Rgba32 快路径与通用布局路径）
│   ├── ConvolutionFilters.cs  2 项（GaussianBlur、UnsharpMask）
│   └── CompositeFilters.cs    3 项（Pixelate、Overlay、Mask）
├── Geometry/
│   ├── ResizeOps.cs           Resize、ResizeToMode、Thumbnail
│   ├── GeometryOps.cs         Crop、Pad、Transform（旋转翻转）
│   ├── RotateOps.cs           任意角度旋转
│   └── AffineOps.cs           仿射
├── Resampler.cs               Q16 两趟重采样（不变）
├── Convolution.cs             卷积核（不变）
└── Quantize / WuQuantizer     经 Primitives
```

`ImagingPipeline` 消除 17 份重复的公开包装：

```csharp
internal static class ImagingPipeline
{
    // 所有逐像素滤镜共用：容量校验 + Layout 解析 + 分派
    internal static bool RunPixelFilter(PixelFilterOp op, int param0, int param1, double param2,
        ReadOnlySpan<byte> source, int sourceStride,
        Span<byte> destination, int destinationStride,
        int width, int height, PixelFormat format, out ProcessingError error);
}
```

公开 API 保持 `ImageOps` 类名与现有强类型方法（`ImageOps.Brightness(in BrightnessOptions, …)`），内部改为一行转发。这样 `PublicAPI.Unshipped.txt` 不变，调用方无感，而 17 份校验模板收敛为一份。

## 5. 调用链

### 5.1 读头

```
ImageCodec.TryReadInfo(data, out info, out error, in options)
└ DecodePipeline.Run(data, sink: default, options, scope: Whole + InfoOnly)
  ├ FormatDetector.Detect
  ├ CapabilityTable.Check(format, Info)        不支持 → UnsupportedFeature
  ├ DecodeContext.From(options, capability)
  ├ CodecDispatch.TryDecode(job)
  │ └ XxxCodec.TryDecode
  │   ├ XxxParser.TryParse → Plan
  │   ├ job.TryPrepare(info, …)                 校验 limits，不分配
  │   └ return DecodeResult(info, None, empty)
  └ 无后处理
```

### 5.2 整图解码（RGBA8 直写，零分配路径）

```
ImageCodec.TryDecodeInto(data, dst, stride, out info, out error, in options)
└ DecodePipeline.Run(data, sink: {Bytes8, dst, stride}, options, Whole)
  ├ Detect → Check(Rgba8) → Resolve → Dispatch
  │ └ XxxCodec.TryDecode
  │   ├ Parser → Plan
  │   ├ job.TryPrepare → sink 指向调用方缓冲，allocated 为空
  │   └ XxxDecoder.Decode(plan, job, sink)      直写，Kernels 零分派
  └ FacadePost：PixelFormat == Rgba32 且无 Orientation → 跳过，返回
```

### 5.3 非 RGBA8 布局

```
公开入口同上，sink 仍为 Bytes8（目标缓冲按目标 bpp）
└ Pipeline.Run
  ├ Check(Rgba8)                                  能力表按 Rgba8 放行
  ├ Dispatch → codec 解到中转缓冲（allocated）
  └ FacadePost.ConvertLayout(outcome.Allocated.Bytes, info, sink)
```

中转是当前设计的既定代价：codec 零感知布局，换取 codec 内部无分支。v3 保留这个取舍，并在 `architecture.md` 与 `format-scope.md` 明确写出（现在只在 ADR-016 有记录）。

### 5.4 16 位输出

```
sink: {Bytes16, dst, stride}, options.PixelFormat ∈ {Rgba64, Rgb48, Gray16}
└ Pipeline.Run
  ├ Check 按源位深分两路：
  │   源位深 == 8 → 解 Rgba8 + FacadePost.ConvertLayout 升位（v * 257）
  │   源位深 > 8  → 返回 UnsupportedFeature（A2，论证稿 2.3）
  └ FacadePost.ConvertLayout 只对第一路生效
```

`Depth16` 直写能力（codec 直接写 `Span<ushort>`）不在本轮范围。复活条件是出现需要 16 位直出的消费方，或 `Imaging` 层增加 16 位布局支持。

### 5.5 浮点解码

```
ImageCodec.TryDecodeFloat(data, out float[] rgba, …) / TryDecodeFloatInto(data, Span<float>, …)
└ Pipeline.Run(data, sink: {Float32, floats, strideFloats}, options, Whole)
  ├ Check(Float32)                                只有 TIFF 与 EXR 通过
  └ Dispatch → XxxCodec.TryDecode（同一个入口）
     ├ job.TryPrepare 按 Domain 分配 float[] 或校验 float 目标
     └ XxxDecoder.DecodeFloat(plan, job, sink.Floats, sink.StrideFloats)
```

关键变化：`TiffCodec.TryDecodeFloat`、`TiffCodec.TryDecodeFloatInto`、`TiffCodec.TryParseFloatPlan`、`ExrCodec` 的独立签名全部删除，float 成为一种输出域而不是一套平行入口。ADR-021 的 `Float` 后缀保留在公开 API 层。

### 5.6 区域解码

```
ImageCodec.TryDecodeRegion(data, in region, dst, stride, …)
└ Pipeline.Run(data, sink, options, scope: Region)
  ├ Check(Window) 的能力决定策略，不再由门面写格式名
  │   格式有 Window 且 region.X == 0 且整宽 → scope = RowWindow(rowStart, rowEnd)
  │   否则                                  → scope = Whole + FacadePost.CropRegion
  ├ Dispatch（RowWindow 时 codec 走行窗口分支）
  └ FacadePost.CropRegion 只对 Whole 路径生效
```

策略判定从 `ImageCodec.Region.cs:59` 的硬编码移入能力表，条件是能力位加两个几何条件，不含格式名。

### 5.7 帧枚举

```
ImageCodec.TryEnumerateFrames(Memory<byte>, ICollection<AnimationFrame>, …)
└ Pipeline.RunFrames(data, frames, options)
  ├ Check(Frames)
  │   支持 → XxxFrameReader.TryEnumerate
  │   不支持 → 单帧回退（走 5.2 后包一帧）
  └ 失败时回滚已写入的帧数（修 1.8 的第五项）
```

回滚契约写进 `AnimationFrame` 的文档：`TryEnumerateFrames` 失败时 `frames.Count` 恢复为调用前的值。实现方式是在入口记录 `initialCount`，失败路径 `RemoveRange` 到该值。`ICollection<T>` 不提供 `RemoveRange`，改用 `IFrameSink` 接口（见 7.3）。

### 5.8 多页

```
ImageCodec.TryReadPageCount(data, out int count, out error, in options)
ImageCodec.TryDecodePage(data, int pageIndex, dst, stride, …)
└ Pipeline.Run(…, scope: Page(pageIndex))
  ├ Check(Pages)    单页格式的 pageIndex > 0 返回 InvalidData
  └ Dispatch → XxxCodec.TryDecode（同一个入口，Scope.Kind == Page）
```

`TiffCodec.TryDecodePage(in DecodeRequest, int, bool, out DecodeResult)` 的 `requireSinglePage` 参数删除，改由 `JobScope.PageIndex` 与能力表表达。这是 API 变更，列入 7.4 的待裁决项。

### 5.9 编码

```
ImageCodec.TryEncodeJpeg(ReadOnlySpan<byte> rgba, int w, int h, int srcStride, in JpegEncodeOptions, Span<byte> dst, …)
└ EncodePipeline.Run(source, format, options, dst)
  ├ SourceGuard.Ensure                              唯一实现
  ├ CapabilityTable.CheckEncode(format, domain)     浮点/平铺等能力位
  ├ CodecDispatch.TryEncode(job)
  │ └ XxxCodec.TryEncode(in EncodeRequest<TConfig>)
  │   ├ Normalize（RGBA8 → 目标色彩/采样）
  │   ├ Transform（Kernels）
  │   └ EntropyWrite（两段式：容量不足返回所需大小）
  └ 返回 EncodeOutcome
```

编码侧现状已经收敛得较好（`EncodeRequest<TConfig>` 统一，12 个强类型入口只是参数映射）。v3 的改动集中在两点：能力表覆盖浮点与平铺；`EncodeRequest.TryPrepare` 与解码共用同一套尺寸上限判断（现在它硬编码 `DecodeOptions.Default.IsValid`）。

## 6. 类与文件映射

### 6.1 ImgCs（门面）

| 现状文件 | 行数 | 目标文件 | 处理 |
|---|---:|---|---|
| `ImageCodec.cs` | 287 | `ImageCodec.Decode.cs` | 拆分：识别、读头、整图解码各归位；分派与校验移入 `DecodePipeline` |
| `ImageCodec.Encode.cs` | 117 | `ImageCodec.Encode.cs` | 保留，12 个入口各压缩到 5 行参数映射 |
| `ImageCodec.Region.cs` | 113 | `ImageCodec.Region.cs` | 保留签名，策略判定移入能力表 |
| `ImageCodec.Stream.cs` | 152 | `ImageCodec.Stream.cs` | 读取逻辑移到 `Codecs.InputBuffer`，门面只做转发 |
| `ImageCodec.Animation.cs` | 80 | `ImageCodec.Frames.cs` | 保留，单帧回退与回滚移入 pipeline |
| `ImageCodec.Float.cs` | 126 | 删除 | float 成为输出域，入口并入 `ImageCodec.Decode.cs` |
| `ImageCodec.TiffPages.cs` | 123 | `ImageCodec.Pages.cs` | 去格式名，签名改为 `TryReadPageCount` / `TryDecodePage` |
| `ImageCodec.Icon.cs` | 257 | `ImageCodec.Icon.cs` | 保留，多帧校验移入能力表与 `IconFrame` 校验器 |
| `ImageCodec.Metadata.cs` | 52 | `ImageCodec.Metadata.cs` | 保留 |
| `FormatDetector.cs` | 135 | `FormatDetector.cs` | 保留 |

新增：

| 新增文件 | 职责 | 目标行数 |
|---|---|---:|
| `CodecDispatch.cs` | 13 个 case 的静态分派，无格式特例 | 60 |
| `FacadePost.cs` | 布局转换、方向重排、区域裁剪 | 180 |
| `CodecCapabilityView.cs` | 公开能力查询（`SupportsDecode`/`SupportsEncode`）的适配 | 40 |

### 6.2 ImgCs.Core

| 现状文件 | 行数 | 目标 | 处理 |
|---|---:|---|---|
| `DecodeRequest.cs` | 123 | 拆为 `DecodeJob.cs`（Job/Scope/Sink）与 `DecodeContext.cs`（选项快照） | 重写 |
| `EncodeRequest.cs` | 43 | 保留，`TryPrepare` 改用 `Limits` 统一判断 | 小改 |
| `SourceGuard.cs` / `DestinationGuard.cs` | 24 / 25 | 合并为 `Guards.cs` | 合并 |
| `Diagnostics.cs` | 18 | 保留 | 不变 |
| `Simd/SimdCaps.cs` | 17 | 保留 | 不变 |
| `Compression/CompressionOperation.cs` | 23 | 保留 | 不变 |
| `ZlibCompressor.cs` | 132 | 保留（入口级类型，不在热循环） | 不变 |
| `Crc32.cs` | 244 | 移入 `SharedSource/Hashing/`，由 Png 与 Core 共同链接 | 移动 |
| `EntropyBitReader.cs` | 223 | 移入 `SharedSource/Entropy/`，由 Jpeg 链接 | 移动 |
| `Huffman/JpegHuffmanTable.cs` | 281 | 同上 | 移动 |
| `Pixels/PixelOps.cs` | 637 | 按"每像素段"与"冷段"拆两个文件，前者进 `SharedSource/Pixels/` | 拆分 |

新增：

| 新增文件 | 职责 | 目标行数 |
|---|---|---:|
| `Capabilities/CodecCapabilityTable.cs` | 13 行表与查表 | 120 |
| `Capabilities/CodecEntry.cs` | 条目结构 | 30 |
| `InputBuffer.cs` | Stream 读满逻辑（从门面移入） | 110 |
| `DecodePipeline.cs` | 五步流水线 | 150 |
| `EncodePipeline.cs` | 编码流水线 | 90 |

### 6.3 ImgCs.Abstractions

| 现状文件 | 处理 |
|---|---|
| `DecodeOptions.cs` | 补文档：约束类与形态类的适用规则；`ScaleDenom` 注明"仅 `Scale` 能力格式生效" |
| `ImageInfo.cs` | 增加 `OutputBitsPerChannel`？不加。改在 `DecodeOutcome` 的文档里说明实际输出精度。理由见项目记忆 `imageinfo-channel-surface-verdict` |
| `AnimationFrame.cs` | 保留，补失败回滚契约文档 |
| 其余 | 不变 |

### 6.4 各 Codec 的拆分

执行状态见 `docs/design/seven-duties-refactor-2026-12-02.md` 第 2 节。类型边界拆分已完成（零风险），主类 partial 分片待逐区实施。

| 项目 | 现状 | 目标文件 | 触发条件 |
|---|---|---|---|
| Png | Parser/Decoder/Encoder/FrameReader/Metadata/Kernels 六文件 | 保持；新增 `PngDepth16.cs` 承载 16 位直写 | Depth16 能力落地 |
| Jpeg | 16 文件；入口、ZigZag、ComponentPlane、BitWriter 已按类型拆出；最长 1156（progressive） | `JpegProgressiveDecoder` 按扫描、系数、精修、重建四区 partial 分片 | 下次触碰 progressive |
| Gif | 2 文件，最长 1382 | `GifParser` / `GifLzw` / `GifDecoder` / `GifEncoder` / `GifQuantizer` / `GifFrameReader` | GIF 编码进入优化轮 |
| Webp | 14 文件；Vp8BoolDecoder、Vp8lBitReader、Vp8lHuffman 已拆出；最长 1936 | `Vp8Decoder` 按头与主流程、系数、重建三区；`Vp8lDecoder` 按变换、主循环、缓存三区；`Vp8lEncoder` 按预测匹配、前缀码、写位三区 | VP8 或 VP8L 进入优化轮 |
| Tiff | 7 文件，最长 766 | `TiffDecoder` 拆为 `TiffStripDecoder` / `TiffTileDecoder` / `TiffFloatDecoder` | 下次触碰 TIFF |
| Bmp/Tga/Pbm/Qoi | 单文件 379 到 593 | 保持单文件，超过 600 行时按 Parser/Decoder/Encoder 拆 | 规模触发 |
| Icon | 5 文件 | 保持 | 不变 |
| Exr | 6 文件 | `ExrDecoder` 与 `ExrEncoder` 内部按压缩格式分 Kernels | 不变 |

拆分必须配 `ab-verify` 验证。BL-42 已经证明代码布局变化可以让性能倒退 1 到 2 ms，拆文件会改变方法布局与内联候选集。每条拆分项在实施前跑 `ab-verify --kernel <相关内核>`，倒退超过噪声带则回退并登记。

### 6.5 ImgCs.Imaging

| 现状文件 | 行数 | 目标 |
|---|---:|---|
| `ImageOps.cs` | 1086 | 拆为 `ImageOps.cs`（公开门面，约 400 行）+ `ImagingPipeline.cs`（校验与分派，约 200 行） |
| `Filters.cs` | 633 | 拆为 `Filters/PixelFilters.cs`、`Filters/ConvolutionFilters.cs`、`Filters/CompositeFilters.cs` |
| `ImagingTypes.cs` | 409 | 保持（纯类型定义） |
| `Resampler.cs` | 367 | 保持 |
| `Convolution.cs` | 284 | 保持 |
| `AffineTransform.cs` | 202 | 移到 `Geometry/AffineOps.cs` |
| `Compositing.cs` | 188 | 移到 `Filters/CompositeFilters.cs` |
| `Rotator.cs` | 155 | 移到 `Geometry/RotateOps.cs` |
| `QuantizeTypes.cs` | 44 | 保持 |

## 7. 公开 API 目标面

### 7.1 保留

| API | 理由 |
|---|---|
| `DetectFormat` | 无争议 |
| `TryReadInfo` | 无争议 |
| `TryDecodeInto(ReadOnlySpan<byte>, Span<byte>, …)` | 零拷贝主路径（NFR-02） |
| `TryDecode(…, out byte[])` | 便利重载 |
| `TryEncode<格式>` × 12 | ADR-011 的编译期类型安全选择 |
| `GetMaxEncodedSize` | 两段式编码的一半 |
| `TryDecodeStream` | ADR-019 |
| `TryReadMetadata` | ADR-018 |
| `TryDecodeFloat` / `TryDecodeFloatInto` / `TryEncodeFloat` | ADR-021 刚裁决的后缀，保留 |

### 7.2 收窄

| API | 现状问题 | 目标 |
|---|---|---|
| `TryReadTiffPageCount` | 格式名进 API | `TryReadPageCount`（单页格式返回 1） |
| `TryDecodeTiffPage` | 格式名进 API | `TryDecodePage`（`Pages` 能力位判定） |
| `GetMaxEncodedSizeFloat` | 与 byte 版并列 | 保留，但由能力表 `Float32` 判定支持性 |

### 7.3 重构

| API | 现状问题 | 目标 |
|---|---|---|
| `TryEnumerateFrames(ReadOnlyMemory<byte>, ICollection<AnimationFrame>, …)` | 失败时集合状态不确定；`Memory` 与其它 API 的 `Span` 形态不一致；每帧整画布内存 | 改为 `TryEnumerateFrames(ReadOnlySpan<byte>, IFrameSink, …)`，`IFrameSink` 由调用方实现，逐帧推送；失败时 sink 收到 `Reset` 通知；新增 `TryDecodeFrameInto(index, dst, stride, …)` 拉模式，零分配 |

`IFrameSink` 定义（`ImgCs.Abstractions`）：

```csharp
public interface IFrameSink
{
    bool OnFrame(in AnimationFrame frame);   // 返回 false 中止枚举并整体失败
    void OnReset();                          // 失败回滚，实现方丢弃已收到的帧
}
```

这解决 1.8 的第五、六项。`ICollection` 形态保留为重载（内部包一个 `CollectionFrameSink`），旧调用方不破。

### 7.4 需裁决的 API 变更

| 变更 | 影响 | 备选 |
|---|---|---|
| `TryDecodeTiffPage` → `TryDecodePage` | 破坏性改名 | 保留旧名并加 `[Obsolete]` 一版 |
| `TryReadTiffPageCount` → `TryReadPageCount` | 同上 | 同上 |
| `TryEnumerateFrames` 新增 `IFrameSink` 重载 | 增量，不破坏 | 无 |
| `DecodeOptions` 增加 `RegionStrategy` 枚举（Auto/RowWindow/FullDecode） | 增量 | 不暴露，只靠能力表内部判定 |

按项目规则"初始版本不要兼容面"（记忆 `no-compat-api-surface`），建议直接改名，不留转发。这需要用户裁决。

## 8. 机械门禁

状态列区分"现有"与"本提案新建"。新建项在甲-3 与乙-3 交付，落地前文档里的引用不构成现状。

| 门禁 | 载体 | 状态 | 拦什么 |
|---|---|---|---|
| 能力表与文档一致 | `tools/capability-matrix.mjs --check` | 新建（甲-3） | `format-scope.md` 矩阵与代码表漂移 |
| 能力表与测试覆盖 | `tools/capability-matrix.mjs --coverage` | 新建（甲-3） | 声明了能力却没有对应用例 |
| 文件规模 | `tools/file-size-check.mjs` | 现有（乙-3） | `src/**/*.cs` 超过 400 行且未登记基线，或超过基线记录的行数 |
| 命名与职责 | `tools/naming-check.mjs` | 现有（乙-3） | 文件名基名与顶层类型不匹配且未登记基线；聚合文件后缀（Types/Options/Enums/Constants）除外 |
| 诊断字段 | `tools/diagnostic-guard.mjs` | 现有 | 无条件计时与无门控诊断字段 |
| 依赖方向 | `tests/ImgCs.ArchitectureTests/DependencyDirectionTests.cs` | 现有 7 条，新增 1 条 | 层次倒置；新增"SharedSource 不得被 Codec 反向引用" |
| 内核登记 | `tools/kernel-index.mjs --check` | 现有 | 内核无 `kernel:`/`falsified:` 头 |
| 公开 API 面 | `PublicAPI.Unshipped.txt` | 现有 | 未声明的新增或删除 |

`file-size-check` 的存量处理：给现有 10 个超限文件加 `// size-exempt: <触发条件>`，触发条件写成可判定的（例如 `// size-exempt: GIF 编码进入优化轮时拆分为 6 文件`），门禁只对新增或无豁免的文件报红。

## 9. 迁移路径

顺序按论证稿第 1.3 节的分层，不按原 P0 至 P7 一条链。分层的依据是"是否解决当前已存在的问题"：组甲的五项对应现有缺陷，组乙两项只影响未来改动成本。

每组内独立可交付，验收不过不进下一项。全部项保持 `verify.sh` 全绿与性能不回退。

### 9.1 组甲：解决当前问题

| 序 | 内容 | 交付物 | 验收 | 风险 |
|---|---|---|---|---|
| 甲-1 | 16 位静默降质消除 | 门面一处判断：源位深大于 8 且请求 16 位布局时返回 `UnsupportedFeature`；`requirements.md` FR-D-09 与 `format-scope.md` 补边界 | 两个测试（16 位源请求 `Rgba64` 返回不支持；8 位源升位不变）；`HighDepthOutputTests` 不退化 | 低 |
| 甲-2 | 校验收敛 | `DecodeJob.TryPrepare` 成为唯一校验与分配点；删除门面与 codec 内的六处同族实现 | 全量测试绿；产物逐字节一致；`grep` 校验位置计数从 6 降到 1 | 低 |
| 甲-3 | 能力表与文档派生 | `CodecCapabilityTable`、`tools/capability-matrix.mjs`、`format-scope.md` 由表生成 | 表与文档双向一致；`CapabilityTests` 表驱动化后结论与手写用例一致 | 低 |
| 甲-4 | 统一 `DecodeJob` | `OutputSink`、`JobScope`；float 入口改为 job 驱动 | `TiffCodec.TryParseFloatPlan` 删除；float 路径的 limits 测试与 byte 路径同源；产物逐字节不变 | 中：9 个 codec 入口同时改，按格式分批 |
| 甲-5 | 门面 Pipeline | `DecodePipeline`、`FacadePost`；`ImageCodec.Float.cs` 删除；区域策略入表 | 42 个公开方法全绿；区域快路径行为不变 | 中：所有解码路径过新流水线 |

甲-4 的分批顺序按风险从低到高：Bmp、Tga、Qoi、Pbm（单文件无额外能力），Png、Gif（有 Frame 或 Window），Tiff（Page 与 Float），Jpeg（Scale 与 Orientation），Webp（双流），Exr、Icon（独立入口）。每批一个提交，每批跑全量测试与产物对拍。

### 9.2 组乙：只影响未来改动成本

| 序 | 内容 | 交付物 | 验收 | 风险 |
|---|---|---|---|---|
| 乙-1 | SharedSource 单点实验 | `Crc32` 链接进 Png 程序集，Core 保留原副本 | `ab-verify --kernel png-decode` 比值低于噪声带下沿；不可判定记为未通过 | 高：BL-42 是反向证据 |
| 乙-2 | 文件拆分 | JPEG-PROG、GIF、VP8、VP8L、ImageOps、Filters，按触发条件执行 | 每项 `ab-verify` 在噪声带内或为正 | 高：与 BL-42 同族，布局敏感 |
| 乙-3 | 测试重组与门禁 | 测试目录按能力组织；新增 `file-size-check`、`naming-check` 与其基线 | `verify.sh` 全绿；门禁用已知坏输入验证能红 | 低 |

乙-1 必须先于乙-2：它决定后续拆分的性能判定基准是否存在。若乙-1 不通过，乙-2 按现状基准验证，SharedSource 机制登记为未启用。

### 9.3 与论证稿的对应

| 论证稿结论 | 本节的落地 |
|---|---|
| 1.3 分层 | 9.1 与 9.2 分组 |
| 2.3 十六位分两步 | 甲-1 只做显式拒绝；直写通路未列入 |
| 2.5 SharedSource 降为实验 | 乙-1 单点实验 |
| 3.2 能力表收益口径修正 | 摘要第 1 条改为样板位置口径 |

## 10. 取舍与风险

### 10.1 明确不做的

| 项 | 理由 |
|---|---|
| 并行解码 | C-13 单线程口径，且 C-08 专利边界需法务确认。`docs/design/extreme-redesign-plan.md` 的 P4 仍处 GATED |
| native 压缩 | NFR-08 无外部运行时依赖；BCL zlib 已满足 ADR-006 |
| `ICodecBackend` 接口化 | 接口分派在 AOT 下仍是虚调用；门面每图一次 switch 的成本可忽略（ADR-009 已裁决） |
| 泛型化输出域 | `Span<T>` 泛型会让每个 codec 泛型特化一份，AOT 体积膨胀；用 enum 域加三个 Span 字段的联合，代码量线性 |
| 删除 `Float` 后缀 | ADR-021 刚裁决，且后缀承载"专用能力"语义，与 `Span<float>` 重载相比更不易误用 |
| 诊断字段改成 ref struct 传递 | 会让所有 codec 方法签名多一个参数，且 `DiagnosticGuard` 已能机械拦截无门控用法。代价大于收益 |
| 16 位直写通路（`Depth16`） | 三条新通路各自有边界，收益依赖消费方是否真实存在。本轮只消除静默降质（论证稿 2.3） |
| 四候选程序集边界改造 | 机制未验证，BL-42 是反向证据。只做 `Crc32` 单点实验（论证稿 2.5） |

### 10.2 主要风险

| 风险 | 概率 | 影响 | 缓解 |
|---|---|---|---|
| 甲-5 一次性替换所有解码路径 | 中 | 高 | 按格式分批切换，每批跑全量测试与产物对拍 |
| 文件拆分导致性能倒退（BL-42 同族） | 高 | 中 | 每项 `ab-verify`，倒退超过噪声带回退 |
| 16 位显式拒绝误伤合法调用方 | 低 | 中 | 拒绝条件限定为"源位深大于 8 且请求 16 位布局"，8 位源升位路径与浮点路径不受影响 |
| 能力表与实现漂移 | 中 | 中 | `--check` 与 `--coverage` 双门禁 |
| 公开 API 改名破坏下游 | 低（无外部用户） | 低 | 按 `no-compat-api-surface` 直接改 |
| P3 阶段一次性替换所有解码路径 | 中 | 高 | 按格式分批切换，每批跑全量测试与产物对拍 |

### 10.3 与既有裁决的关系

| 裁决 | v3 的处理 |
|---|---|
| ADR-001 分层形态 | 保留，新增 SharedSource 作为"源码级共享"的补充机制，不改变程序集依赖方向 |
| ADR-002 SIMD 分档 | 保留 |
| ADR-003 内存策略 | 保留，池的接口不变 |
| ADR-007 公开 API 契约 | 部分修订：编码两侧统一 Job，但静态门面与 Try 语义不变 |
| ADR-009 架构 v2 | 部分取代：switch 分派保留（决策 1），Core 边界从"文档标注"升级为能力表加 SharedSource（决策 2 的补充），内核登记与 ab-verify 保留 |
| ADR-011 统一标准 API | 延续：Float 后缀保留，请求/结果类型进一步收敛为 Job/Outcome |
| ADR-016/017/018/019/020 | 能力位化：各 ADR 引入的能力成为 `CodecCapabilityTable` 的一位，ADR 本身不废止 |
| ADR-021 API 面收敛 | 保留其结论，`TryDecodeTiffPage` 的去格式名属于同一收敛方向的延伸 |

## 11. 需要用户裁决的三项

建议列来自论证稿第 6 节，与原提案相比有两处降级。

| # | 议题 | 选项 | 建议 |
|---|---|---|---|
| 1 | 公开 API 改名（`TryDecodeTiffPage` → `TryDecodePage`，`TryReadTiffPageCount` → `TryReadPageCount`） | A 直接改，不留转发；B 保留旧名加 `[Obsolete]` 一版 | A。符合 `no-compat-api-surface` 的既有裁决，且无外部用户 |
| 2 | 16 位精度缺口怎么修 | A 只做显式拒绝（约 10 行加文档）；B 显式拒绝加三条直写通路；C 只登记缺口 | A。论证稿 2.3：A 消除静默降质且成本低一个数量级；B 需要消费方证据；C 保留静默错误 |
| 3 | 程序集边界是否本轮处理 | A 只做 `Crc32` 单点实验；B 四候选逐个取证；C 跳过 | A。论证稿 2.5：现有证据只有一个反向案例，机制未验证前不批量 |

## 12. 交付核对清单

编号指第 9 节的项。

| 项 | 判定 |
|---|---|
| 能力矩阵单一事实源 | `CodecCapabilityTable` 是唯一来源，`format-scope.md` 与 `CapabilityTests` 由工具派生（甲-3） |
| 校验唯一实现 | `grep -c "destination.Length <" src/` 在甲-2 后为 1 |
| 输出域统一 | `grep -c "TryParseFloatPlan" src/` 在甲-4 后为 0 |
| 16 位不再静默降质 | 16 位源请求 16 位布局返回 `UnsupportedFeature` 的用例存在且通过；8 位源升位用例保持通过（甲-1） |
| 文件规模 | `node tools/file-size-check.mjs` 对新增文件零红（乙-3） |
| 调用链一致 | 每个能力的调用链与第 5 节一致，无格式名特例 |
