# ADR 索引

> 全量索引。架构相关 ADR 同时出现在 `docs/architecture.md` 第 13 节；两处冲突时以本文件为准。

## 已采纳

| 编号 | 决策 | 文件 |
|---|---|---|
| ADR-001 | 分层形态与依赖方向 | `ADR-001-project-structure.md` |
| ADR-002 | SIMD 分档：标量 + Vector256 + Vector128，不启用 AVX-512 | `ADR-002-simd-tier.md` |
| ADR-003 | 内存策略：两级池 + 条带化 + 零拷贝边界 | `ADR-003-memory-strategy.md` |
| ADR-004 | 测量形态：多实现对同一语料同轮采集（2026-11-19 对照体系退役，见 ADR-008） | `ADR-004-measurement.md` |
| ADR-005 | 有损变换用整数实现，确定性承诺跨平台逐字节 | `ADR-005-numeric-determinism.md` |
| ADR-006 | 首版用 BCL 压缩封装，inflate 段预登记结构下限 | `ADR-006-compression-bound.md` |
| ADR-007 | 公开 API 契约：静态门面、解码直写、编码两段式、选项继承、错误码集合 | `ADR-007-public-api.md` |
| ADR-008 | 对照体系退役：性能对比唯一基准为 `bench/baselines/` 外部基线表 | `ADR-008-baseline-only.md` |
| ADR-009 | 架构 v2：保留 switch 加枚举契约测试、Core 边界只做文档标注、API 只加 Stream 入口；新增内核登记与 `ab-verify` 一条命令 | `ADR-009-architecture-v2.md` |
| ADR-010 | 约束内的极致化目标：增量公开 API、先证据后改造、条件能力默认关闭 | `ADR-010-extreme-target.md` |
| ADR-011 | 统一标准 API：移除兼容层、强类型编码入口、内部请求/结果收敛 | `ADR-011-unified-api.md` |
| ADR-012 | ICO/CUR/ANI 图标容器接入：PNG 条目复用、DIB 条目独立轻量解码、多尺寸取最大、ANI 仅首帧 | `ADR-012-ico-cur-ani.md` |
| ADR-013 | 图像处理层 ImgCs.Imaging：独立上层程序集、Q16 定点两趟重采样、alpha 独立通道 | `ADR-013-imaging-layer.md` |
| ADR-014 | EXR 编解码：scanline RGBA half/float、NONE/RLE/ZIPS/ZIP、专用浮点 API | `ADR-014-exr.md` |
| ADR-015 | WebP 有损编码：最小关键帧 VP8 编码器（I16-only）spike；PSNR/耗时达标、体积未达，维持 D-07 | `ADR-015-webp-lossy-encode.md` |
| ADR-016 | 重开 DG-05 四项：8 位解码布局 PixelFormat、Imaging 最小滤镜集、TIFF 平铺编码与浮点专用 API、PNG 有损调色板 | `ADR-016-pixelformat-filters-tiff-ext.md` |
| ADR-017 | Imaging 通用化：新建 Primitives 层解耦 Core、滤镜支持 5 种像素布局、滤镜集扩到 17 项（含卷积与合成） | `ADR-017-imaging-generalization.md` |
| ADR-018 | 元数据透传（ICC/EXIF/XMP + Orientation）、16 位输出布局、Imaging 层 SIMD 化、按需区域解码与 JPEG DCT 缩放 | `ADR-018-metadata-highdepth-region-simd.md` |
| ADR-019 | 流式 I/O 入口、动画帧枚举（GIF/WebP/APNG）、JPEG 1/8 DCT 缩放、TIFF 多页 | `ADR-019-streaming-animation-scaledecode-multipage.md` |
| ADR-020 | JPEG 缩放补全（4:2:0 与 1/2、1/4 档，缩减 IDCT）、BigTIFF 解码 | `ADR-020-jpeg-scale-and-bigtiff.md` |
| ADR-021 | API 面收敛：浮点入口统一为 Float 后缀、删除 `TryEncodeStream`、方向语义只对 JPEG、区域坐标按输出坐标系 | `ADR-021-api-surface-consolidation.md` |
| ADR-022 | 架构 v3：能力表单一事实源、统一 `DecodeJob`、16 位静默降质消除、固定文件职责、SharedSource 单点实验（已全部落地，论证见 `docs/architecture-v3-argument.md`） | `ADR-022-architecture-v3.md` |
| ADR-023 | 像素视图统一与几何布局契约：28 个 `ImageOps` 入口收 `ImageView`、几何接受 Rgba32/Bgra32、Quantize 限 Rgba32、非 4 字节布局显式拒绝 | `ADR-023-image-view-layout-contract.md` |
| ADR-024 | 错误模型数值统一与能力缺失语义：三套枚举通用概念同数值、BufferTooSmall 并入 DestinationTooSmall、查询入口降级 | `ADR-024-error-model-and-capability-semantics.md` |
| ADR-025 | API 面修剪与命名收敛：删除 `ResizeMode.Pad`，改名 `PngCompression`→`PngCompressionLevel`、`RgbaByteCount`→`Rgba8ByteCount`，图标源校验共用 | `ADR-025-api-surface-pruning.md` |
| ADR-026 | WebP 有损编码产品化立项与判据单列：六语料体积中位 ≤1.30 / 最差 ≤1.40、PSNR ≤0.5 dB、耗时 ≤3×；2026-12-06 发布裁决提前公开；2026-12-07 系数概率更新与质量映射后 q75 主判据全过 | `ADR-026-webp-lossy-product.md` |
| ADR-027 | v1 架构终态、公开面冻结与 struct 演进规则：四层依赖、五项裁决、不做清单、布局基线化（字段增删走主版本） | `ADR-027-architecture-freeze.md` |
| ADR-028 | WebP 无损专利风险处置：保留实现、MIT 只授版权、源码分发、商业发行前另行确认 | `ADR-028-webp-lossless-patent-disposition.md` |
| ADR-029 | EXR tiled 解码：单 level、四种压缩复用、只解不编、多级 tiled 拒绝 | `ADR-029-exr-tiled-decode.md` |
| ADR-030 | GIF 动画编码：帧序列入口 `TryEncodeGifFrames`、整画布帧 + 局部调色板、disposal=2、不做帧差 | `ADR-030-gif-animation-encode.md` |
| ADR-031 | APNG 与动画 WebP 帧编码：整画布帧、复用静态编码器、单帧退化、容量上界（反转 ADR-030 §3 的范围） | `ADR-031-animation-frame-encode.md` |
| ADR-032 | 动画信息查询 `TryReadAnimationInfo` 与错误语义边界：GIF/APNG/WebP 的帧数与循环读取、ANMF 的 Info/Decode 分流 | `ADR-032-animation-info-and-error-semantics.md` |
| ADR-033 | CMYK/YCCK JPEG 解码：APP14 transform、乘性 CMYK 转换、ICC 只透传、4 分量错误边界 | `ADR-033-cmyk-jpeg-decode.md` |
| ADR-034 | JPEG 4:2:0 色度质量处置：与主流编码器同档的实测、45 dB 判据物理不可达、不引入最近邻 | `ADR-034-jpeg-chroma-quality-disposition.md` |
| ADR-036 | TIFF Orientation 开放、首帧统一入口 `TryDecodeFirstFrame` 与多页 `TryReadInfo` 降级 | `ADR-036-first-frame-and-tiff-orientation.md` |
| ADR-037 | 浮点 TIFF 方向、TIFF 16 位直出与流式 Identify `TryReadInfoStream` | `ADR-037-float-orientation-tiff16-stream-info.md` |
| ADR-JPEG-PROG | 渐进式 JPEG 的系数缓冲形态与上限（架构第 3 节例外登记） | `ADR-JPEG-PROG.md` |
| ADR-PNG-FILTER | PNG 编码滤波自适应策略（逐行绝对值和最小，单遍） | `ADR-PNG-FILTER.md` |
| ADR-GIF-QUANT | GIF 编码的 256 色中位切分量化（5-5-5 缓存映射） | `ADR-GIF-QUANT.md` |
| ADR-TGA-32-33 | TGA 类型 32/33 首版显式拒绝与复活条件 | `ADR-TGA-32-33.md` |

## 提案中

尚未生效、等待负责人裁决的决策。生效前其结论不构成现状描述，落地时移入「已采纳」。

| 编号 | 决策 | 文件 | 待裁决 |
|---|---|---|---|

## 待立项

文档中承诺「写进 ADR」但尚未落地的决策。每条带承诺出处与截止里程碑，逾期未立项视为范围缩水，须在当轮交付报告中说明。

| 编号 | 决策 | 承诺出处 | 截止 |
|---|---|---|---|
