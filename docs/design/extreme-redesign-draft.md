# imgcs 极致化技术设计草案（接口重设计与模块划分）

> 状态：草案 v0.1（2026-12-01）。本文是"冲市场最极致"改造的接口层设计，落在五条约束上：C1 并行、C2 native 压缩、C3 SIMD 分档、C4 能力广度（16 位/HDR/ICC/EXIF/动画）、C5 度量（测量系统，另文）。C5 不涉及运行时接口，本文只在落地顺序中提及。
> 硬承诺（保留不动）：Try 语义、`TryDecodeInto` 零拷贝直写、编码两段式、AOT-first、解码零分配、逐字节确定性、净室合规。
> 与现有 ADR 的关系：ADR-007（公开 API 契约）与 ADR-009（架构 v2）的结论被本文部分重设计，落地时需修订这两份 ADR 并同步 `PublicAPI.Unshipped.txt`。

---

## 0. 设计原则（按优先级）

| 序 | 原则 | 落地约束 |
|---|---|---|
| 1 | 热路径零分配、零接口分派 | 门面分派每图一次可留 switch；Kernels 内严禁接口/委托/闭包 |
| 2 | AOT-first | 分派用静态 switch 或 `static readonly` 探测；禁反射/dynamic/运行时代码生成 |
| 3 | 零拷贝与确定性 | 解码直写调用方缓冲；并行按条带分区 + 固定合并顺序 |
| 4 | 选项一次解析 | `DecodeOptions` 在门面入口解析为 `ref struct DecodeContext`，热路径读局部值 |
| 5 | 兼容承诺优先 | 新能力以重载/新类型叠加，不为"极致"破坏零拷贝与 Try 语义 |

---

## 1. 接口审计（现有 → 判定）

| 现有接口 | 现状问题 | 判定 | 目标形态 |
|---|---|---|---|
| `ImageCodec.TryDecodeInto(Span<byte> dst, int stride, …)` | 只能 RGBA8 输出，无并行/选项 | **重设计** | 保留此重载为主路径，增 `DecodeOptions`、增 16 位重载 |
| `ImageCodec.TryDecode(ReadOnlySpan<byte>, out byte[])` | 分配大数组，与零分配定位有张力 | **保留（标注）** | 保留为便利重载，文档标注"分配型，热路径用 TryDecodeInto" |
| `ImageCodec.TryDecode(Stream, out byte[])` | 同上 | **保留（标注）** | 同上 |
| `ImageCodec.TryReadInfo` | 无 options | **保留 + 扩参** | 加 `DecodeOptions?`（管 limits） |
| `ImageCodec.TryEncode(Span<byte> rgba, int w, int h, int stride, format, options, dst, out int, out err)` | 散参数 9 个 | **重设计** | 源聚合为 `in ImageView`，参数降到 6 个 |
| `ImageCodec.GetMaxEncodedSize` | 可用 | **保留** | 仅补默认参数 |
| `ImageCodec.GetDefaultOptions` / `IsDecodeSupported` / `IsEncodeSupported` / `DetectFormat` | 可用 | **保留** | 能力查询迁入 `Capabilities`，其余保留 |
| `ImageInfo` | 无像素格式/位深/帧/元数据 | **重设计** | 加 `Format`/`BitDepth`/`IsAnimated`/`FrameCount`/`HasIccProfile`/`HasExif` |
| `DecodeError` / `EncodeError` 枚举 | 可用 | **保留** | 增并行/压缩相关错误码 |
| `EncodeOptions` + 各 `XxxEncodeOptions` | 可用 | **增量** | 基类加 `Parallel`/`EnableNativeAcceleration` |
| 各 `XxxCodec` 静态入口 | 9 个格式各处一份 | **收敛为内部契约** | 实现 `ICodecBackend`，统一 `DecodeContext` |
| `BufferPool` / `ZlibCompressor` / `Crc32` / `PixelOps`（Core） | 单线程/BCL 绑定 | **重设计内部** | 池并发化、压缩策略化、CRC 硬件路径、像素类型流扩展 |

审计结论：**门面静态 switch 分派保留**。理由：门面每图调用一次，不在热循环；函数指针表能省的分支成本在此量级可忽略，属过度工程（违背代码经济性）。热路径优化只发生在 `Kernels/` 内。

---

## 2. 目标模块划分

```
src/
├── ImgCs.Abstractions/        公开契约：enum、options、info、limits、metadata、frame
├── ImgCs/                     门面：ImageCodec、FormatDetector、Capabilities、内部 CodecRegistry
├── ImgCs.Core/
│   ├── Pixels/                PixelOps、色彩转换、ICC 钩子
│   ├── Memory/                BufferPool（并发分段池）
│   ├── Compression/           IInflate/IDeflate 抽象 + Bcl/Native 策略 + 探测
│   ├── Hashing/               Crc32（表法 + 硬件 PCLMULQDQ）
│   ├── Entropy/               BitReader、Huffman
│   ├── Concurrency/  ★新增    PartitionScheduler、并行策略
│   ├── Simd/         ★新增    SimdCaps（启动探测 + 分档）
│   └── Diagnostics/           Diagnostics、DestinationGuard
├── ImgCs.Codecs.*/            9 格式 + ICodecBackend 实现 + Kernels/（扩展分档）
├── ImgCs.Metadata/   ★新增    ICC/EXIF/XMP 解析（可选模块，不污染主路径）
└── ImgCs.Animated/   ★新增    动画帧合成模型（可选模块）
```

依赖方向不变：`ImgCs → Codecs.* → Core → Abstractions`；`Metadata`/`Animated` 作为可选上层，被 `ImgCs` 引用。

---

## 3. 最优接口签名

### 3.1 ImgCs.Abstractions（公开契约）

```csharp
namespace ImgCs;

public enum PixelFormat : byte
{
    Rgba8  = 0,   // 默认主输出
    Rgba16 = 1,   // 16 位/HDR 直通
    Gray8  = 2,
    Gray16 = 3,
}

public enum ColorSpace : byte
{
    Unspecified = 0, Srgb, LinearSrgb, DisplayP3, AdobeRgb,
}

[Flags]
public enum MetadataOptions : byte
{
    None = 0, Icc = 1, Exif = 2, Xmp = 4, All = 7,
}

public readonly struct Parallelism : IEquatable<Parallelism>
{
    public byte Degree { get; }              // 0=Auto（按核数×尺寸），1=Single，N=Fixed
    private Parallelism(byte d) => Degree = d;
    public static Parallelism Auto   => new(0);
    public static Parallelism Single => new(1);
    public static Parallelism Fixed(byte degree) =>
        degree >= 1 ? new(degree) : throw new ArgumentOutOfRangeException(nameof(degree));
    public bool Equals(Parallelism o) => Degree == o.Degree;
    public override bool Equals(object? o) => o is Parallelism p && Equals(p);
    public override int GetHashCode() => Degree;
}

public readonly struct ImageInfo
{
    public int        Width        { get; init; }
    public int        Height       { get; init; }
    public PixelFormat Format      { get; init; }   // 原位深对应的像素格式
    public int        BitDepth     { get; init; }   // 1/2/4/8/16
    public bool       IsAnimated   { get; init; }
    public int        FrameCount   { get; init; }   // 静态图=1
    public bool       HasIccProfile{ get; init; }
    public bool       HasExif      { get; init; }
}

public sealed class ImageLimits
{
    public static ImageLimits Default { get; } = new();
    public long MaxPixels   { get; init; } = 268_435_456;   // 2^28，约 16K×16K
    public long MaxByteSize { get; init; } = 1L << 32;
}

public sealed class DecodeOptions
{
    public static DecodeOptions Default { get; } = new();
    public Parallelism    Parallel               { get; init; } = Parallelism.Auto;
    public PixelFormat    OutputFormat           { get; init; } = PixelFormat.Rgba8;
    public ColorSpace?    TargetColorSpace       { get; init; }   // 非 null 触发 ICC 转换
    public bool           EnableNativeAcceleration { get; init; } = true;
    public ImageLimits    Limits                 { get; init; } = ImageLimits.Default;
    public MetadataOptions Metadata              { get; init; } = MetadataOptions.None;
}

public readonly struct ImageMetadata
{
    public ReadOnlyMemory<byte> IccProfile { get; init; }
    public ReadOnlyMemory<byte> Exif       { get; init; }
    public ReadOnlyMemory<byte> Xmp        { get; init; }
    public bool IsEmpty => IccProfile.IsEmpty && Exif.IsEmpty && Xmp.IsEmpty;
}
```

```csharp
public abstract class EncodeOptions
{
    public Parallelism Parallel                 { get; init; } = Parallelism.Auto;
    public bool        EnableNativeAcceleration { get; init; } = true;
}
public sealed class JpegEncodeOptions : EncodeOptions
{
    public int             Quality     { get; init; } = 85;
    public JpegSubsampling Subsampling { get; init; } = JpegSubsampling.YCbCr420;
}
public enum JpegSubsampling : byte { Gray, YCbCr444, YCbCr422, YCbCr420 }
// Png/Gif/Bmp/Tiff/Webp/Qoi/Tga/Pbm 的 Options 同理，继承 EncodeOptions
```

```csharp
// 编码源聚合视图：ref struct，零分配，替代散参数 (rgba,w,h,stride)
public readonly ref struct ImageView
{
    public ImageView(ReadOnlySpan<byte> pixels, int width, int height, int stride, PixelFormat format)
    {
        Pixels = pixels; Width = width; Height = height; Stride = stride; Format = format;
        if (width < 0 || height < 0)            throw new ArgumentOutOfRangeException(nameof(width));
        if (stride < width * PixelOps.BytesPerPixel(format))
            throw new ArgumentOutOfRangeException(nameof(stride));
        if (pixels.Length < (long)stride * height)
            throw new ArgumentException("pixels too small for stride×height", nameof(pixels));
    }
    public ReadOnlySpan<byte> Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public PixelFormat Format { get; }
}
```

### 3.2 ImgCs 门面

```csharp
namespace ImgCs;

public static class ImageCodec
{
    // 识别
    public static ImageFormat DetectFormat(ReadOnlySpan<byte> data);

    // 读头（options 管 limits 与元数据探测）
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info,
                                   out DecodeError error, DecodeOptions? options = null);

    // 解码主路径：RGBA8 零拷贝直写
    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination,
        int destinationStride, out ImageInfo info, out DecodeError error, DecodeOptions? options = null);

    // 解码：RGBA16/HDR 零拷贝直写（C4）
    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<ushort> destination,
        int destinationStrideInPixels, out ImageInfo info, out DecodeError error, DecodeOptions? options = null);

    // 便利重载（分配型，非热路径）
    public static bool TryDecode(ReadOnlySpan<byte> data, out byte[] rgba,
        out ImageInfo info, out DecodeError error, DecodeOptions? options = null);
    public static bool TryDecode(Stream source, out byte[] rgba,
        out ImageInfo info, out DecodeError error, DecodeOptions? options = null);

    // 动画单帧解码（C4）
    public static bool TryDecodeFrameInto(ReadOnlySpan<byte> data, int frameIndex,
        Span<byte> destination, int destinationStride,
        out ImageInfo info, out DecodeError error, DecodeOptions? options = null);

    // 元数据读取（C4）
    public static bool TryReadMetadata(ReadOnlySpan<byte> data, out ImageMetadata metadata,
                                       out DecodeError error);

    // 编码两段式
    public static int  GetMaxEncodedSize(int width, int height, ImageFormat format, EncodeOptions? options = null);
    public static bool TryEncode(in ImageView source, ImageFormat format, EncodeOptions? options,
        Span<byte> destination, out int bytesWritten, out EncodeError error);

    public static EncodeOptions? GetDefaultOptions(ImageFormat format);
}

public static class Capabilities
{
    public static bool IsDecodeSupported(ImageFormat format);
    public static bool IsEncodeSupported(ImageFormat format);
    public static SimdTier ActiveSimdTier { get; }            // 启动探测结果
    public static bool NativeAccelerationAvailable { get; }  // C2：native 压缩可用性
}

public enum SimdTier : byte { Scalar, Vector128, Vector256, Vector512 }
```

签名变化要点：
- `TryEncode` 从 9 个散参数收敛为 `(in ImageView, format, options, dst, out bytesWritten, out error)`，源校验前移到 `ImageView` 构造，后端只信任视图。
- 新增 `TryDecodeInto(Span<ushort>)` 专供 16 位，避开泛型重载爆炸，AOT 友好。
- `Capabilities` 收拢能力查询，门面主体只留数据操作。

### 3.3 内部契约（不公开，AOT 友好）

```csharp
// 解码上下文：options 一次性解析，热路径读局部值，零分配
internal readonly ref struct DecodeContext
{
    public readonly Parallelism Parallel;
    public readonly PixelFormat OutputFormat;
    public readonly bool        UseNativeCompression;
    public readonly ImageLimits Limits;
    public static DecodeContext From(DecodeOptions? o) => new(o ?? DecodeOptions.Default);
}
```

```csharp
// 格式后端契约：门面每图调用一次接口分派，Kernels 内零分派
internal interface ICodecBackend
{
    ImageFormat Format { get; }
    bool TryReadInfo(ReadOnlySpan<byte> src, in DecodeContext ctx, out ImageInfo info, out DecodeError error);
    bool TryDecodeInto(ReadOnlySpan<byte> src, Span<byte> dst, int stride, in DecodeContext ctx, out ImageInfo info, out DecodeError error);
    bool TryDecodeInto16(ReadOnlySpan<byte> src, Span<ushort> dst, int stride, in DecodeContext ctx, out ImageInfo info, out DecodeError error);
    bool TryEncode(in ImageView src, EncodeOptions? opts, Span<byte> dst, out int written, out EncodeError error);
    int  GetMaxEncodedSize(int w, int h, EncodeOptions? opts);
    // TryDecodeFrameInto / TryReadMetadata 仅在支持的格式实现（默认抛 NotSupported 由门面拦截）
}
// CodecRegistry：static readonly ICodecBackend?[] 按 (int)ImageFormat 索引，门面 switch 仅兜底
```

```csharp
// 压缩策略（C2）：native 可用且启用时用 native，否则回退 BCL，均保 AOT 可发布
internal interface IInflate { int Inflate(ReadOnlySpan<byte> src, Span<byte> dst); }          // 返回写出字节数，-1=失败
internal interface IDeflate { int Deflate(ReadOnlySpan<byte> src, Span<byte> dst, DeflateLevel level); }
internal enum DeflateLevel : byte { Fastest, Optimal, NoCompression }

internal static class CompressionProvider
{
    public static IInflate InflateFor(in DecodeContext ctx);   // ctx.UseNativeCompression && NativeAvailable ? native : bcl
    public static IDeflate DeflateFor(in DecodeContext ctx);
    public static bool NativeAvailable { get; }                // 启动探测
}
// 不可压缩快路径（ADR-006 追加决策）：Deflate 内部先 Fastest 试压 4KB + 8×32KB 抽样，≥90% 切 NoCompression
```

```csharp
// SIMD 探测（C3）：启动一次性，热循环无分支
internal static class SimdCaps
{
    public static readonly SimdTier Tier;          // Scalar/128/256/512，按 CPU 全宽检测
    public static bool HasVector512 => Tier >= SimdTier.Vector512;
    private static SimdTier Detect() { /* IsSupported + 双泵排除：仅全宽 AVX-512 归一档 */ }
}
```

```csharp
// 并行分区（C1）：保确定性（固定合并顺序）；泛型 state 避免闭包分配
internal static class PartitionScheduler
{
    public const int MinPixelsForParallel = 256 * 256;   // 小图走单线程，避免调度开销
    public delegate void BandBody<T>(int y0, int y1, ref T state) where T : struct;

    public static void ForBands<T>(int height, int bandHeight, in Parallelism p, ref T state, BandBody<T> body)
        where T : struct
    {
        // p.Degree==1 或 height*width<阈值 → 串行 for 循环
        // 否则切 bands，用 Parallel.For(0, bands, …)，每 band 处理独立行块
        // 合并顺序固定（按 band 序号写回），保逐字节确定性（NFR-06）
    }
}
// C-08 规避：熵解码保持段内串行；并行只作用于互不依赖的行块（反滤波/上采样/色彩/DCT-IDCT 单块）
```

```csharp
// 并发分段池（C1）：≤1MB 仍可走 ArrayPool.Shared（已线程安全）；>1MB 自管分段池加 per-thread 缓存
internal static class BufferPool
{
    public static PooledBuffer Rent(int minSize);
    public static void Return(PooledBuffer buffer);   // 租借必归还，禁跨调用持有（沿用现有契约）
}
internal readonly struct PooledBuffer : IDisposable
{
    public byte[] Array  { get; }
    public int    Length { get; }          // 实际容量（可能 > 请求）
    public int    RequestedLength { get; } // 调用方请求长度，完整性判据用此而非 Length
    public Span<byte> Span => Array.AsSpan(0, RequestedLength);
    public void Dispose();
}
```

---

## 4. 关键设计决策与理由

| # | 决策 | 理由 |
|---|---|---|
| 1 | 门面保留静态 switch，不用函数指针表 | 门面每图一次，不在热循环；函数指针省的分支在此量级可忽略，属过度工程 |
| 2 | 16 位用独立 `Span<ushort>` 重载而非泛型 | 泛型特化会为每格式×每像素格式生成实现，AOT 体积与冷启动膨胀 |
| 3 | `ImageView`/`DecodeContext` 用 ref struct | 零分配视图，避免散参数与堆对象 |
| 4 | 并行按条带分区 + 固定合并顺序 | 保 NFR-06 逐字节确定性；规避 C-08 专利（熵串行、块独立） |
| 5 | 压缩策略化 + native 可选回退 | 解 NFR-08 的同时保 AOT 发布简单性与跨平台回退 |
| 6 | SIMD 启动探测一次、四档特化 | 热循环无分支；仅在全宽 AVX-512 硬件启用第四档（ADR-002 复活条件） |
| 7 | 元数据/动画/ICC 拆独立模块 | 不污染主解码热路径；按需引用，不做的项目零成本 |
| 8 | `PooledBuffer.RequestedLength` 与 `Length` 分离 | 防长度契约陷阱（池返回容量大于请求导致的完整性误判，见历史 GIF LZW/PNG 案例） |

---

## 5. 验收用例骨架

```csharp
// 1) 门面契约：枚举驱动 9 格式往返，扩到新重载
public sealed class FacadeContractTests
{
    [Theory, EnumData(typeof(ImageFormat))]                 // 每格式
    public void Roundtrip_rgba8(ImageFormat f) { /* encode→detect→readinfo→decode，逐字节 */ }

    [Theory, EnumData(typeof(ImageFormat))]
    public void Roundtrip_rgba16_where_supported(ImageFormat f) { /* 16 位往返精度 ≤1 LSB */ }

    [Theory, EnumData(typeof(ImageFormat))]
    public void ProductFitsDeclaredBound(ImageFormat f) { /* 产物 ≤ GetMaxEncodedSize，少一字节必失败 */ }
}

// 2) 并行确定性（C1）：同图并行产物逐字节等于串行
public sealed class ParallelDeterminismTests
{
    [Theory, InlineData(1), InlineData(2), InlineData(4), InlineData(8)]
    public void Parallel_decode_matches_serial(byte degree) { /* Parallelism.Fixed(degree) vs Single，逐字节 */ }

    [Fact] public void Small_image_stays_single_thread() { /* <阈值时调度器走串行，断言 */ }
}

// 3) SIMD 四档金标准（C3）：标量为基准，四档逐字节一致
public sealed class SimdTierConformanceTests
{
    [Fact] public void All_tiers_byte_identical_to_scalar() { /* 强制各档跑同一内核，比对输出 */ }
}

// 4) HDR / 16 位（C4）
public sealed class HdrRoundTripTests
{
    [Theory, InlineData((ushort)0), InlineData((ushort)1), InlineData((ushort)32767),
             InlineData((ushort)65535)]
    public void Rgba16_preserved(ushort v) { /* 16 位直通精度 */ }
}
// 5) ICC 色彩转换（C4）：已知 profile 对拍，输出与参考差 ≤1 LSB
public sealed class IccColorTests { [Fact] public void Srgb_to_linear_matches_reference() { } }
// 6) 元数据透传（C4）：EXIF/ICC 原始块逐字节保留
public sealed class MetadataPassThroughTests { [Fact] public void Exif_block_preserved() { } }
// 7) 动画帧（C4）：帧数、帧序、首帧等于静态解码结果
public sealed class AnimationFrameTests { [Fact] public void Frame_count_and_first_frame() { } }
// 8) native 压缩回退（C2）：强制 native 缺失，产物与 BCL 路径逐字节一致
public sealed class NativeCompressionFallbackTests { [Fact] public void Falls_back_to_bcl() { } }
// 9) 鲁棒性（保留）：截断/损坏/超大不崩溃、不越界、无界分配
public sealed class RobustnessTests { /* 每格式≥3 截断点、≥2 畸形样本 */ }
```

验收门禁映射：用例 1/9 保正确性与鲁棒性（requirements §5 第 1/2 条）；2 保确定性（NFR-06）；3 保 SIMD 正确（ADR-002 检查方式）；8 保 C2 回退；4–7 为 C4 新增能力的逐格用例。性能侧仍走 `perf-thresholds.md` + `ab-verify.mjs`（C5）。

---

## 6. 落地顺序与风险

| 阶段 | 内容 | 前置 | 风险 |
|---|---|---|---|
| P1 | 解 NFR-08：压缩策略化 + native 回退（C2） | 无 | native 打包/AOT 分发矩阵扩大；许可核对 |
| P2 | 度量强化（C5）：同轮对照 + 哨兵 | 无 | 恢复对照体系带回包引用与 CI 复杂度 |
| P3 | 并行（C1）：调度器 + 各 Codec 分块 | P1 完成（池并发） | **C-08 专利需法务确认**；确定性合并顺序；小图退化 |
| P4 | 能力扩展（C4）：16 位/HDR → 元数据 → ICC → 动画 | 视产品定 | 各为独立通路，工作量近再造；ICC 涉第三方 profile 许可 |
| P5 | SIMD 四档（C3）：全宽 AVX-512 + ARM64 | 目标硬件确认 | 非全宽硬件零收益，属条件性 |

两处需你裁决、无法由本文单方定案的点：
1. **并行专利边界**：C-08 只封死"多线程 Huffman + 并行 IDCT 组合"。本文方案（熵串行 + 块独立并行）是否落在安全区，需法务书面确认后才可进 P3。
2. **16 位/HDR 取舍**：是否引入会推翻"只输出 RGBA8"的前提，牵涉 `PixelOps.BytesPerPixel`、全部 Kernels 类型流、验收判据重建，属产品范围决策。
