# ADR-019：流式 I/O、动画帧枚举、JPEG DCT 缩放 1/8、TIFF 多页

- 状态：已接受（2026-12-02，项目负责人按本轮任务显式裁决）
- 决策人：项目负责人
- 关联：ADR-007（公开 API 契约，Stream 入口曾列为放弃项）、ADR-009（「API 只加 Stream 入口」）、ADR-018（元数据与 16 位输出）、`requirements.md` §2.1/§6、`format-scope.md` §2/§3

## 背景

2026-12-02 的能力差距分析在 ADR-018 落地后重评，把剩余缺口按「风险能否被代码结构隔离」排序。四项被判为可做：流式 I/O、动画帧枚举、JPEG DCT 缩放 1/8、TIFF 多页。

四项共同点：都能用「新增独立入口，不动既有 API 与默认路径」隔离风险。这是本 ADR 的核心取舍依据。

## 决策

### 一、流式 I/O：新增 `TryDecodeStream` / `TryEncodeStream`

```csharp
public static bool TryDecodeStream(
    Stream source,
    out byte[] pixels,
    out ImageInfo info,
    out DecodeError error,
    in DecodeOptions options = default);

public static bool TryEncodeStream(
    ReadOnlySpan<byte> rgba,
    int width,
    int height,
    int sourceStride,
    ImageFormat format,
    Stream destination,
    out int bytesWritten,
    out EncodeError error);
```

**实现形态**：先读满整份输入到池缓冲，再走既有 span 路径。不做真流式解码。

**为什么不真流式**：真流式解码要求每个格式的解析器都能在「数据尚未到齐」时挂起并恢复。现有九个格式的解析器全部按 `ReadOnlySpan<byte>` 整份可见设计，改造成本等于重写全部解析器。而收益主要是「大图不必整份入内存」，这一条用「读满后解码」也能缓解（输入缓冲可复用、可限制上限），只是省不掉输入本身的内存。

**与既有契约的关系**：
- ADR-007 决策二把 `Stream` 入口列为「放弃的选项」，理由是「AOT 下虚调用、无法先算容量」。本条不推翻该裁决的**技术判断**，而是把它限定为「不放进既有 span 入口」：`TryDecodeInto` / `TryDecode` 仍然只收 span，零分配承诺（NFR-02 的 <1KB 判据）只对它们成立。
- ADR-009 曾写「API 只加 Stream 入口」，方向与本条一致。

**口径边界（必须写明）**：
- `TryDecodeStream` 不保证零分配，内部必有读满缓冲。
- 输入长度受 `DecodeOptions.MaxInputBytes` 约束；超限返回 `DimensionTooLarge`，不无界读。
- `Stream` 不可 seek 时按顺序读到 EOF；可 seek 时按 `Length` 预分配。
- 编码侧 `TryEncodeStream` 先算上界再写，与 span 入口同一条容量计算路径。

> **后续修订（ADR-021，2026-12-02）**：`TryEncodeStream` 已删除。它只接受默认选项、内部 `new byte[bound]`，且对 ICO/CUR/EXR 与 `GetMaxEncodedSize` 自相矛盾。编码侧改用 `GetMaxEncodedSize` + 强类型 span 入口 + `Stream.Write`。`TryDecodeStream` 保留。

### 二、动画帧枚举：`TryEnumerateFrames`

```csharp
public readonly struct AnimationFrame
{
    public ReadOnlyMemory<byte> Pixels { get; }   // 已合成到画布的 RGBA8
    public int DelayMilliseconds { get; }
    public int Left { get; }                       // 该帧在画布上的区域
    public int Top { get; }
    public int Width { get; }
    public int Height { get; }
}

public static bool TryEnumerateFrames(
    ReadOnlyMemory<byte> data,
    ICollection<AnimationFrame> frames,
    out ImageInfo canvasInfo,
    out DecodeError error,
    in DecodeOptions options = default);
```

**支持范围**：GIF、动画 WebP（ANMF）、APNG。静态图返回单帧。

**合成语义**：每帧输出**已合成到画布的完整 RGBA8 图**，调用方不需要自己处理 disposal / blend。这是刻意的选择：三套格式的合成语义各不相同（GIF 有 4 种 disposal、WebP 有 blend/dispose 两套、APNG 有 blend/dispose 组合），把语义差异封装在库内，对外只暴露「这一帧长什么样」。

**代价**：每帧都是整画布大小，内存是帧数 × 画布。对 100 帧 1080p 的动图是 830 MB。因此接口收 `ICollection<AnimationFrame>` 而非返回数组，调用方可传自定义集合实现流式消费（只保留当前帧）。

**明确不做**：
- 动画**编码**。三套格式的编码器都要处理帧差、disposal 决策、时间轴，工作量与收益不成比例。
- 跨格式动画转换（GIF→WebP 等）。这需要统一的时间轴模型，本 ADR 只做「读同一格式的帧」。

### 三、JPEG DCT 缩放：只做 1/8

```csharp
public int ScaleDenom { get; init; }   // 取值 1（默认）或 8；其它值抛 ArgumentOutOfRangeException
```

**只做 1/8 的理由**：1/8 时 IDCT 退化为 `DC × 1/8 + 128`，不需要新的变换核族；而 1/2 与 1/4 需要 4×4 与 2×2 的缩减 IDCT，是独立的算法族。缩略图主场景（生成 1/8 或更小的预览）用 1/8 一档即可，剩余缩小用 `ImageOps.Resize` 完成。

**适用范围**：只支持 4:4:4 与灰度。4:2:0 的 1/8 需要色度平面也是 1/8 尺寸，而上采样逻辑按原始比例硬编码，留待后续。不满足条件时 `ScaleDenom = 8` 返回 `UnsupportedFeature`，不静默退回原尺寸。

**输出尺寸**：`ceil(width/8) × ceil(height/8)`。`TryReadInfo` 在 `ScaleDenom = 8` 时报告缩放后尺寸。

**与 ADR-018 §4.2 的关系**：ADR-018 判定「四档全做风险高于收益」并删除了 `ScaleDenom` 属性。本条恢复该属性，但取值收窄为 1 与 8，并把「其它值抛异常」写进契约——这是与 ADR-018 的显式差异，不是推翻：ADR-018 反对的是「声明四档但只做一档」，本条是「声明一档就只做这一档」。

### 四、TIFF 多页：新增 `TryReadTiffPages`

```csharp
public static bool TryReadTiffPageCount(
    ReadOnlySpan<byte> data,
    out int pageCount,
    out DecodeError error);

public static bool TryDecodeTiffPage(
    ReadOnlySpan<byte> data,
    int pageIndex,
    Span<byte> destination,
    int destinationStride,
    out ImageInfo info,
    out DecodeError error,
    in DecodeOptions options = default);
```

**为什么是新入口而不是改现有解码**：`TiffParser.TryParse` 遇到 `nextIfd != 0` 直接返回 `UnsupportedFeature`。改成接受多页会让所有既有调用方拿到「第一页」，而它们此前的预期是「多页不支持」——静默行为变化。新入口保持既有语义不变。

**明确不做**：BigTIFF（64 位偏移是独立容器形态，需双轨解析器）。

## 影响

- `requirements.md`：新增 FR-D-14（流式入口）、FR-D-15（动画帧枚举）、FR-D-16（DCT 缩放 1/8）、FR-D-17（TIFF 多页）；§6「明确不做」删去「动画编码」中的「只解首帧」表述（改为「解码支持帧枚举，编码不做」），新增「BigTIFF」一条。
- `format-scope.md`：§2.1 的 GIF/WebP/PNG 行补「动画帧枚举」；§2.1 的 TIFF 行补「多页」；§3 排除项删「TIFF 多页」，保留 BigTIFF。
- `architecture.md`：§13 ADR 索引加本 ADR。
- `task-plan.md`：新增 M14 与 D-17。
- `README.md`：新增「流式 I/O」「动画」「缩略图解码」「TIFF 多页」四节。
- `perf-thresholds.md`：DCT 缩放新增观察键（不进判定）；流式入口不设键。
- AOT 探针补 4 项。
- `PublicAPI.Unshipped.txt` 追加新类型与方法。

## 风险

| 风险 | 应对 |
|---|---|
| 流式入口被误认为零分配 | XML 注释与 README 双处写明；测试断言流式路径确有分配 |
| 动画每帧整画布导致内存爆 | 接口收 `ICollection` 让调用方可流式消费；测试覆盖 100 帧小图的内存上界 |
| 动画合成语义写错（disposal） | 三格式各自的 disposal 用独立测试逐值验证；与独立实现逐帧对拍 |
| DCT 缩放改变尺寸导致上游 stride 算错 | `ScaleDenom = 8` 时 `TryReadInfo` 报告缩放后尺寸；容量校验按缩放后尺寸；测试覆盖「用原尺寸缓冲解码缩放图」返回 `DestinationTooSmall` |
| TIFF 多页入口与单页入口行为不一致 | 两入口共用同一 IFD 解析函数，只是页选择不同；测试断言第 0 页与单页入口逐字节一致 |
| 4:2:0 的 1/8 未支持，调用方误用 | 返回 `UnsupportedFeature` 而非静默降级；测试锁定 |

## 未决

- 真流式解码（不读满）：需要重写全部解析器，不在本 ADR 范围。
- 动画编码与跨格式转换：需统一时间轴模型，另立 ADR。**2026-12-06 修订：GIF 动画编码已按 ADR-030 落地（`TryEncodeGifFrames`）；APNG 与动画 WebP 编码、跨格式转换仍未做。**
- **2026-12-07 修订**：APNG 与动画 WebP 的帧编码按 ADR-031 落地（`TryEncodePngFrames` / `TryEncodeWebpFrames`）；动画信息查询按 ADR-032 补齐（`TryReadAnimationInfo`、帧数与循环次数）；跨格式转换仍未做。
- JPEG 1/2 与 1/4 缩放：需缩减 IDCT 族，留待 1/8 落地后评估。
- BigTIFF：需双轨解析器。

## 检查方式

1. `dotnet build -c Release` 0 警告，PublicAPI 分析器通过。
2. `dotnet test` 全绿，新增用例覆盖：流式往返与既有 span 路径逐字节一致、三格式动画帧数与逐帧像素、DCT 缩放 1/8 尺寸与 PSNR、TIFF 多页逐页与单页入口一致。
3. `bash tools/verify.sh` 十步全绿。
4. AOT 探针含 4 项新用例并通过。
