# ADR-031：APNG 与动画 WebP 帧编码

- 状态：已接受（2026-12-07）
- 决策人：项目负责人（「按最优方案，完整实现」授权，来源 `docs/flint-image-audit-requirements-2026-12-07.md` FR-04/FR-05）
- 关联：ADR-019（动画帧枚举）、ADR-027（公开面冻结）、ADR-030（GIF 动画编码）、`requirements.md` §6、`format-scope.md` §2/§3

## 背景

ADR-030 把动画编码收窄到 GIF，理由是 APNG 与动画 WebP 的容器与帧语义差异大、没有同一消费方需求。2026-12-07 的换库审计给出了相反证据：消费方的动画资产管线里同时存在 APNG 与动画 WebP，迁移后这两类资产在需要缩放或重编码时会静默退化为首帧，与 GIF 当初的问题同型。FR-04/FR-05 因此要求补齐两个帧序列编码入口。

反转范围的判断依据不是「格式齐全」，而是「无告警的数据丢失」：帧解码已支持（ADR-019），编码缺失会让调用方在变换路径上无法保留动画。GIF 的既有决策不推翻，三种格式的输入契约保持一致。

## 决策

### 1. 统一的输入契约

两个入口沿用 `TryEncodeGifFrames` 的形态（ADR-030 §1）：

```csharp
public static bool TryEncodePngFrames(
    ReadOnlySpan<AnimationFrame> frames,
    int canvasWidth,
    int canvasHeight,
    in ApngEncodeOptions options,
    Span<byte> destination,
    out int bytesWritten,
    out EncodeError error);

public static int GetMaxEncodedSizePngFrames(int canvasWidth, int canvasHeight, int frameCount);

public static bool TryEncodeWebpFrames(
    ReadOnlySpan<AnimationFrame> frames,
    int canvasWidth,
    int canvasHeight,
    in WebpAnimationEncodeOptions options,
    Span<byte> destination,
    out int bytesWritten,
    out EncodeError error);

public static int GetMaxEncodedSizeWebpFrames(int canvasWidth, int canvasHeight, int frameCount);
```

`AnimationFrame.Pixels` 必须是 `canvasWidth × canvasHeight` 的已合成 RGBA8，与 `TryEnumerateFrames` 的输出直接对接；`Left/Top/Width/Height` 只作信息，不参与编码。空帧序列返回 `InvalidArgument`；单帧输入按静态编码处理（见 §2、§3）。延迟按格式时间单位换算，负值按 0。

### 2. APNG 输出形态

- 块序列：`IHDR`（RGBA8、非隔行）+ `acTL` + 首帧 `fcTL`/`IDAT` + 后续帧 `fcTL`/`fdAT`。
- 每帧都是整画布：`fcTL` 的 width/height 等于画布，x/y 为 0；`blend_op = SOURCE`（0）、`dispose_op = NONE`（0）。输入已合成，不需要 alpha 混合或背景恢复。
- 延迟写 `delay_num/delay_den`：以毫秒为源，优先 `delay_num = ms, delay_den = 1000`；超出 16 位时按最大可表示比例约分，仍超出则截断到 65535/1000。
- `acTL.num_frames` 等于帧数，`num_plays` 等于 `LoopCount`（0 = 无限）。
- 单帧输入只写静态 PNG（无 `acTL`/`fcTL`/`fdAT`），与 `TryEncodePng` 的产物语义一致；这是「动画入口不该让单帧退化成另一个容器」的显式规则。
- 压缩档位复用 `PngCompressionLevel`，默认与静态编码一致。

### 3. 动画 WebP 输出形态

- 容器：`RIFF/WEBP` + `VP8X`（animation 标志；存在非不透明像素时置 alpha 标志）+ `ANIM`（背景色 0，`loop_count = LoopCount`）+ 每帧一个 `ANMF`。
- `ANMF` 帧头：x/y 为 0，width/height 为画布减 1（规范存的是减一值），duration 为毫秒，flags 取「dispose = none、blend = no-blend」。输入已合成，no-blend 避免与上一帧再混合。
- 帧负载直接嵌入静态编码器产出的 `VP8 ` 或 `VP8L` 子块；有损且存在 alpha 时嵌入 `ALPH` 子块。每帧复用对应的静态编码路径，因此「动画帧质量与同参数静态编码一致」是结构性保证，不是额外调参目标。
- `WebpAnimationEncodeOptions` 字段：`LoopCount`（0 = 无限，1–65535）、`Quality`（0–100，默认 75）、`Lossless`（默认 false）。有损与无损两条路径都受支持。
- 单帧输入按同参数静态编码处理（`Lossless` 选 VP8L，否则 VP8），不写 `VP8X`/`ANIM`/`ANMF`。

### 4. 容量上界

- `GetMaxEncodedSizePngFrames`：单帧 `GetMaxEncodedSize` 上界 × 帧数 + 签名/IHDR/acTL/IEND + 每帧 `fcTL` 与 `fdAT` 头，取保守值。
- `GetMaxEncodedSizeWebpFrames`：`max(静态有损上界, 静态无损上界)` × 帧数 + RIFF/VP8X/ANIM 与每帧 ANMF 头；不因选项不同而低估。
- 两个上界都必须在 1–100 帧样本上验证「不低估」，并由 `*_ProductFitsDeclaredBound` 驱动。

### 5. 能力位与文档

| 载体 | 修订 |
|---|---|
| `CodecCapabilityTable` | PNG 与 WebP 的编码能力加 `EncodeCapability.Frames` |
| `requirements.md` §6 | 删除「APNG 与动画 WebP 编码不做」，保留「跨格式动画转换不做」 |
| `requirements.md` §2.2 | 新增 FR-E-07（APNG 帧编码）与 FR-E-08（动画 WebP 帧编码） |
| `format-scope.md` §2.2 / §3 | PNG、WebP 编码行改为「单帧与动画」；排除项只留跨格式转换 |
| `README.md` 与 `docs/usage.md` | 格式表与动画章节同步；删除「动画编码不做」 |
| `docs/architecture.md` §13 | ADR 索引补本文件 |

### 6. 不做

- 不做帧差编码、变化区域 bbox、跨帧调色板复用或帧间预测：输入契约是已合成画布，整画布写入与 `TryEnumerateFrames` 对称，往返可逐像素校验。体积换正确性是可接受的首次形态。
- 不做跨格式动画转换（GIF↔APNG↔WebP）：需要统一时间轴与调色板/alpha 语义，另立需求。
- APNG 不写 `dispose_op = BACKGROUND` 或 `PREVIOUS` 的编码策略；解码侧继续支持全部值。

## 2026-12-08 后续修订

§6「不做帧差编码、变化区域 bbox、跨帧调色板复用」被 ADR-035 决策 2 取代：同源 APNG 重编码体积 +19% 是真实开销，三格式改为统一帧差引擎，`fcTL` 的偏移与尺寸按变化矩形写出，`dispose_op` 与 `blend_op` 按差异选择。输入契约（已合成整画布帧）不变。原文不追溯改写。

## 后果

- 三种格式的动画资产都能「解码 → 变换 → 重编码」，不再静默退化首帧。
- 产物体积约为「帧数 × 单帧整画布」，与 GIF 动画编码同型；`perf-thresholds.md` 不为动画编码新增判定键。
- 新公开类型与入口触碰 ADR-027 冻结：按次版本规则更新 `PublicAPI.Unshipped.txt`、`public-struct-baseline.json` 与 `api-surface-baseline.json`。
- WebP 有损帧编码的质量仍受 ADR-026 的已知差距约束；本 ADR 只保证与同参数静态编码一致。

## 验证

1. 本库编码 → 本库 `TryEnumerateFrames` 回读：帧数、延迟、循环、像素逐点（APNG 与 WebP 各 ≥2 用例）。
2. PIL 13 黑盒：APNG 与动画 WebP 的帧数、每帧延迟、循环次数、首末帧像素。
3. 单帧输入产物不含动画块；`GetMaxEncodedSize*` 在 1–100 帧不低估。
4. 确定性：同输入同参数连续两次编码逐字节一致。
5. `capability-matrix --check` 通过；全量测试绿。
