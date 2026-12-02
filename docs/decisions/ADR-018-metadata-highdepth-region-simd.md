# ADR-018：元数据透传、16 位输出、Imaging SIMD 化与按需区域解码

- 状态：已接受（2026-12-02，项目负责人按本轮任务显式裁决）
- 决策人：项目负责人
- 关联：ADR-007（公开 API 契约）、ADR-010（DG-05 扩展 ImageInfo 未通过）、ADR-016（8 位 PixelFormat 裁决）、ADR-017（多布局滤镜）、ADR-003（内存策略）、ADR-013（Imaging 层）、`requirements.md` §2.1/§2.6/§6、`format-scope.md` §2

## 背景

2026-12-02 的能力差距分析（`docs/decisions/` 外的一次性审计，结论摘要见本文附录）发现：编解码内核的工程质量处于同类项目高位，但产品能力面存在七处空缺，其中五处属「可做但未做」，不涉及法律约束。

四处最关键的空缺：

1. **元数据全丢**。`requirements.md` §6 写「只透传 ICC 块与报告存在性」，但 `src/` 内 ICC 相关实现 **0 处**（`grep -rin icc src/` 为空）。PNG 解析器 `PngParser.cs:102` 的 `switch` 只处理 IHDR/PLTE/tRNS/IDAT/IEND，其余块一律落到隐式跳过；PNG 编码器只写这五个块（`PngEncoder.cs:139-163`）。JPEG 的 APPn 段走 `JpegParser.cs:131` 的 `TrySkipSegment` 直接跳过。EXIF Orientation 从未读取，手机照片方向错误。
2. **输出上限 8 位**。`PixelFormat` 枚举只有 Rgba32/Bgra32/Rgb24/Bgr24/Gray8。16 位 PNG/TIFF 与浮点 TIFF/EXR 的精度在输出时被压到 8 位（`ImageInfo.BitsPerChannel` 如实报告源位深，但输出无 16 位通路）。
3. **Imaging 层零 SIMD**。`src/ImgCs.Imaging/` 九个文件的 `Vector` 计数全部为 0（逐文件 grep 核实）。实测 1920×1080 单次：GaussianBlur 236 ms、UnsharpMask 207 ms、Hue 40 ms、Overlay 25 ms。而编解码层的 `PixelOps` 有 79 处向量运算，模式已经验证。
4. **区域解码是伪实现**。`ImageCodec.Region.cs:8` 注释自承「当前为整图解码后裁剪」，实现是先 `TryDecode` 整图再 memcpy。缩略图路径必须全解后 `ImageOps.Resize`，而行业标准做法是解码期只算需要部分。

## 决策

分四项裁决。四项互相独立，可分批落地；每项都给出「不做什么」的边界。

### 一、元数据：新增 `ImageMetadata` 与 `TryReadMetadata`

新增独立入口，**不扩展 `ImageInfo`**。

```csharp
public readonly struct ImageMetadata
{
    public bool HasIccProfile { get; }
    public bool HasExif { get; }
    public bool HasXmp { get; }
    public int Orientation { get; }              // EXIF Orientation，1..8；无 EXIF 时为 1
    public ReadOnlyMemory<byte> IccProfile { get; }
    public ReadOnlyMemory<byte> Exif { get; }
    public ReadOnlyMemory<byte> Xmp { get; }
    public bool IsEmpty { get; }
}

public static bool TryReadMetadata(
    ReadOnlyMemory<byte> data,
    out ImageMetadata metadata,
    out DecodeError error,
    in DecodeOptions options = default);
```

**为什么入口收 `ReadOnlyMemory<byte>` 而不是 `ReadOnlySpan<byte>`**：`ImageMetadata` 的成员要长期持有块内容，而 `ReadOnlySpan<byte>` 无法转换为 `ReadOnlyMemory<byte>`。若入口收 span，则每次调用都必须复制整块元数据（ICC profile 典型 3–500 KB），失去「零拷贝透传」的意义。收 `ReadOnlyMemory<byte>` 后 `byte[]` 实参可隐式转换，调用形态不变。

**一处不对称必须写明**：PNG 的 `iCCP` 块内容是 zlib 压缩的，解压结果必然是新分配的数组，无法引用输入；其余块（JPEG APP1/APP2、WebP ICCP/EXIF/XMP、TIFF tag、PNG eXIf/iTXt）直接切片引用输入。`ImageMetadata` 不区分这两种来源——调用方统一按「读取有效、生命周期至少到输入缓冲释放」使用即可。

**为什么不扩展 `ImageInfo`**：ADR-016 §2 与 ADR-010 DG-05 已裁决 `ImageInfo` 只报源格式/尺寸/源位深/是否含 alpha；2026-12-02 的 `ImageInfo` 通道字段裁决进一步确认「不加字段」。`ImageInfo` 是 `readonly struct` 值类型，塞入 `ReadOnlyMemory<byte>` 会让每次 `TryReadInfo` 都持有对输入缓冲的引用，与「头信息是纯标量快照」的既有语义冲突。新增独立入口不触碰既有契约，且元数据块体积可达数百 KB（ICC profile 典型 3-500 KB），本就该按需读取。

**块提取范围**：

| 格式 | 块 / 段 | 提取内容 |
|---|---|---|
| PNG | `iCCP` | zlib 解压后的 profile 字节（chunk 内是 profile 名 + 0 + 压缩流） |
| PNG | `eXIf` | 原始 TIFF 结构字节 |
| PNG | `iTXt` / `tEXt` / `zTXt` | 仅当 key 为 `XML:com.adobe.xmp` 时作为 XMP |
| JPEG | `APP2` | 仅当标识为 `ICC_PROFILE\0` 时；多段按序号拼接 |
| JPEG | `APP1` | 仅当标识为 `Exif\0\0` 时；去掉 6 字节标识后为 TIFF 结构 |
| JPEG | `APP1` | 仅当标识为 `http://ns.adobe.com/xap/1.0/\0` 时作为 XMP |
| TIFF | tag 34675 (ICC) / 34665 (ExifIFD) / 700 (XMP) | 原始字节 |
| WebP | `ICCP` / `EXIF` / `XMP ` 块 | 原始字节 |
| 其它格式 | — | 返回 `IsEmpty = true`，`error = None`（不是失败） |

**Orientation 解析**：只从 EXIF IFD0 的 tag 274 读取一个 `ushort`。这是最小字段级解析，不引入通用 TIFF 标签框架。ADR-016 与 ADR-017 把「EXIF 自动转正」列为不做的理由是「需字段级解析」——本条把该理由的代价限定为「读 2 字节」，因此重开。

**净室边界**：EXIF 2.32 与 ICC.1:2010 规范正文公开可读，符合 C-01。块名、标识串、tag 编号均来自规范正文，不来自任何实现源码。C-06 的法律禁令针对编码格式（JPEG XL 等），元数据容器不在其列。

### 二、16 位输出：扩展 `PixelFormat` 枚举

```csharp
public enum PixelFormat : byte
{
    Rgba32 = 0, Bgra32 = 1, Rgb24 = 2, Bgr24 = 3, Gray8 = 4,
    Rgba64 = 5,     // 每通道 16 位无符号，R,G,B,A 顺序，8 字节/像素
    Rgb48 = 6,      // 每通道 16 位无符号，R,G,B 顺序，6 字节/像素
    Gray16 = 7,     // 单通道 16 位无符号，2 字节/像素
}
```

**为什么扩展枚举而不是新增独立入口**：项目已有一个 16 位通路先例（`TryDecodeTiffFloat` / `TryDecodeExr` 的 float API），但那是 32 位浮点，与「16 位无符号整数」是不同精度域，不适合合并。若 16 位也走独立入口，则 `PixelFormat` 与 16 位入口并存，调用方要判断「这个格式该用哪个入口」，而 `PixelFormat` 已能表达布局意图。扩展枚举让调用形态保持单一：`new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }`。

**代价与处置**：ADR-016 §2 与 ADR-010 DG-05 的「PixelFormat 仅 8 位」由本条 supersede。每个解码器需要处理新布局——但**不是**每个解码器都新增解码路径，而是统一走「解码器产出 RGBA8 → 门面按目标布局转换」的既有路径（`ImageCodec.TryConvertInto`）。只有原生 16 位源（16 位 PNG/TIFF）走「直出 16 位」快路径以省一次降位，其余格式走通用转换。

**位深语义**：8 位源扩到 16 位时用 `v * 257`（等价 `v * 65535 / 255`，精确覆盖 0..65535 全范围）；16 位源降到 8 位沿用既有 `(v + 128) / 257`（FR-D-08）。

**明确不做**：不做 16 位**编码**入口（编码仍只吃 RGBA8）。理由：编码侧 16 位源稀少，且会显著扩大每个编码器的类型面；留待消费方出现后独立评估。

### 三、Imaging 层 SIMD 化

改造三处热循环，保持既有 API 与逐字节输出不变：

| 位置 | 现状 | 改造 |
|---|---|---|
| `Resampler.ResampleRow` | 每目标像素 4 通道各一个 `long` 累加器，内层按 tap 循环 | 按 tap 循环外层、通道向量内层；用 `Vector256<short>` 载入 4 通道×8 像素，`Multiply` 后累加到 `Vector256<int>` |
| `Resampler.ResampleColumn` | 同上，且每 tap 跨行取一个像素（步长 = stride） | 按 x 方向 8 像素一批；每 tap 一次 32 字节载入，乘加进 `Vector256<int>` 累加器 |
| `Convolution.BlurHorizontal/Vertical` | 每像素每通道内层按 tap 循环，标量 `int` 累加 | 半径 ≤ 3 时整核展开为常量权重乘加；通道 4 路并行（`Vector128<short>`，与 PNG 反滤波同形态） |
| `Compositing.Blend/ApplyMask` | 每像素逐通道标量混合 | 按 8 像素批，权重广播后整块混合 |

**为什么 ResampleRow 用 `Vector256<int>` 累加而非 `long`**：Q16 权重（0..65536）乘 8 位像素（0..255）最大 16,711,680，落在 int32 范围内；tap 数最多 16 时累加上限约 2.67 亿，仍在 int32 内（2,147,483,647）。现有标量实现用 `long` 是保守，向量化时降到 int32 不改变结果。**这一点必须由等价性测试锁定**，不能只靠推理。

**边界**：`ResamplerKind.Nearest` 不改造（纯索引映射，无算术可向量化）。几何操作（Rotate/Affine）不改造（逆映射 + 双线性插值的收益低于卷积类，且形态复杂）。

### 四、按需区域解码与 JPEG DCT 缩放

**4.1 区域解码**：`TryDecodeRegion` 从「整图解码后裁剪」改为「按格式能力分级」：

| 格式 | 策略 |
|---|---|
| JPEG | **按需**：MCU 行区间解码。计算覆盖目标矩形的 MCU 行范围，只解这些 MCU 行的熵流（熵流必须从扫描起点顺序消费，但 IDCT 与上采样只对目标 MCU 执行），只写出与目标矩形相交的像素 |
| PNG（非交错） | **半按需**：inflate 与反滤波仍须顺序过完整行，但只对目标行区间做反滤波与写出；跳过行只做「消费字节」不做反滤波 |
| PNG（Adam7） | 保持整图（7 pass 的几何关系使跳过收益不确定，先不优化） |
| 其它 | 保持整图（BMP/TGA/QOI/PBM 等直写格式本就接近 memcpy，裁剪已足够；TIFF 条带/平铺可按块跳过，作为后续项） |

**为什么 PNG 只做「半按需」**：反滤波有行间依赖（Up/Average/Paeth 依赖上一行），跳过中间行会导致后续行的反滤波结果错误。所以只能省「反滤波与写出」，不能省「inflate」。这与项目既有实测一致：PNG 反滤波是解码下限（`png-paeth-decode-floor` 记忆），而 inflate 在真实流里只占 0.58%。

**4.2 JPEG DCT 缩放**：本条**不在本轮实施**，降级为待立项。

原计划新增 `DecodeOptions.ScaleDenom`（1/2/4/8），1/8 只算 DC 系数。实施评估后放弃本轮落地，理由：

1. 缩放 IDCT 会改变分量平面尺寸，而上采样（`Upsample.Horizontal2`）、色彩转换（`ColorConvert.YCbCrToRgba`）与行写出（`JpegRowWriter`）三处都按原始 `frame.Width/Height` 硬编码坐标，需要同步改造整条尺寸链。
2. 1/2 与 1/4 需要 4×4 与 2×2 的缩减 IDCT 核族，不能复用现有 8×8 蝶形；1/8 的 DC-only 退化虽简单，但单独只做 1/8 会让 API 语义不完整（用户传 2 会失败）。
3. 项目的 `png-paeth-decode-floor` 与 `jpeg-fdct-loading-win` 记忆已确立「JPEG 解码下限由熵解码与 IDCT 共同决定」；缩放能省 IDCT，但熵解码仍须全解，收益上限低于直觉。

替代路径：缩略图场景当前用 `TryDecode` + `ImageOps.Resize`，功能正确，只是多一次全解。若后续确有高频缩略图需求，按本条立项时一并做完整四档与尺寸链改造。

`DecodeOptions.ScaleDenom` **不落地**：曾实现该属性后又删除。理由是一个「声明了但不生效」的选项会让调用方以为传 2 会得到半尺寸图，实际拿到原尺寸——这是静默错误。宁可 API 面没有，也不留空壳。原计划的 ADR 文本保留在上面的决策记录里，供后续立项时直接引用。

## 影响

- `requirements.md`：新增 FR-D-12（元数据读取）、FR-D-13（16 位输出布局）、FR-D-14（DCT 缩放解码）、FR-D-11 改写（区域解码从「整图后裁剪」改为分级策略）；§6「明确不做」删去「色彩管理（ICC 解释与转换）」中的「透传 ICC 块」部分，改为「不做 ICC 色彩空间转换，只透传原始 profile 字节」；删去「EXIF/XMP 解析」改为「不做通用字段解析，只读 Orientation 一个字段」。
- `format-scope.md`：§2.1 解码矩阵补 16 位输出与缩放列；§3 排除项删去「TIFF Orientation 2-8」中的「自动转正」限制说明（解码仍不解 Orientation 2-8，但可读取 Orientation 供调用方处理）。
- `architecture.md`：§2 数据流补元数据旁路；§13 ADR 索引加本 ADR。
- `task-plan.md`：新增 M13 里程碑与 T-M13-01~12；裁决记录补 D-16。
- `README.md`：新增「元数据」与「高位深与缩放解码」两节。
- `perf-thresholds.md`：Imaging 三项（Resize/GaussianBlur/Blend）从「观察」改为记录改造前后同批数字；区域解码与 DCT 缩放新增观察键，不进判定。
- 架构测试：新增 `Metadata_DoesNotChangeImageInfo`（断言 `ImageInfo` 字段集不变）。
- AOT 探针补 6 项：`TryReadMetadata`（PNG/JPEG/TIFF/WebP 各一）、`PixelFormat.Rgba64` 解码、`ScaleDenom = 8` 解码。
- `PublicAPI.Unshipped.txt` 追加 `ImageMetadata`、`TryReadMetadata`、`DecodeOptions.ScaleDenom`、三个新 `PixelFormat` 成员。

## 风险

| 风险 | 应对 |
|---|---|
| 元数据块体积大，`ReadOnlyMemory` 引用输入导致调用方无法释放输入 | 文档明确：`ImageMetadata` 的生命周期与输入 span 绑定；需要长期持有时调用方自行 `ToArray()`。不提供隐式拷贝 |
| ICC profile 解压（PNG `iCCP`）引入新的 zlib 调用 | 复用既有 `ZlibCompressor`，不新增依赖；解压上限 4 MB，超限返回 `InvalidData` 而非无界分配 |
| 16 位扩展让 `PixelFormatInfo` 与所有调用点都要更新 | `PixelFormatInfo` 是单一映射点（ADR-017 已收敛），改一处；编译期会暴露所有遗漏的 `switch` |
| Resampler int32 累加溢出 | 等价性测试用全白/全黑/随机 + 最大 tap 数（Lanczos3 = 6 tap）逐字节对拍；另加一条上界断言测试 |
| DCT 缩放产物与全解后缩放不一致 | **不承诺一致**。缩放 IDCT 与全解后降采样是不同的数学路径，逐像素必然有差异。判据改为「与全解后缩放相比 PSNR ≥ 36 dB」，沿用有损格式的重建精度思路 |
| 区域解码改动触及 JPEG 主解码循环 | 保持整图路径为默认，区域路径作为独立函数；整图路径不动，回归风险限定在新增分支 |

## 未决

- 16 位**编码**入口：留待消费方出现。
- TIFF 条带/平铺的按需区域解码：条带粒度天然可跳，但需要重排 `TiffCodec` 的读取顺序，作为后续项。
- Adam7 的区域解码：7 个 pass 的几何关系复杂，收益不确定。
- 动画（GIF/WebP/APNG）：独立数据模型，另立 ADR。
- AVIF 接入：C-06 未禁，但需法务确认 AV1 专利立场后立项。

## 附录：2026-12-02 能力差距审计结论摘要

审计基于源码实读（28,211 行 src + 11,430 行 tests）与一次实跑（723 项测试全绿），不采信文档自述。行业对照选取四个开源图像库与一个 2D 绘图库（代称见 `docs/compliance.md` 1.1 对照侧代称表）。

七处主要差距：无 AVIF/HEIC、仅 8 位输出、无 ICC、无 EXIF/XMP、Orientation 拒绝、无动画、无流式 I/O。本 ADR 覆盖其中第二、三、四、五项与部分第七项（区域解码）。剩余三项（AVIF、动画、流式 I/O）中，AVIF 需法务前置，动画需独立数据模型，流式 I/O 需评估 `Stream` 入口对 AOT 与零分配的影响，均留待独立立项。

## 检查方式

1. `dotnet build -c Release` 0 警告，PublicAPI 分析器通过。
2. `dotnet test` 全绿，新增用例覆盖：元数据四格式提取、Orientation 1..8 全值、16 位往返、Resampler SIMD 与标量逐字节等价、区域解码与整图裁剪逐字节一致、DCT 缩放 PSNR 判据。
3. `bash tools/verify.sh` 十步全绿。
4. AOT 探针含新增 6 项用例并通过。
5. Imaging 改造前后同批 A/B：Resize / GaussianBlur / Blend 三项须给出比值，且 RGBA8 路径不慢于改造前。
