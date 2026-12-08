# ADR-030：GIF 动画编码（帧序列入口）

- 状态：已接受（2026-12-06）
- 决策人：项目负责人（消费方迁移需求驱动）
- 关联：ADR-019（动画帧枚举与「动画编码不做」的原裁决）、ADR-022（能力矩阵）、ADR-027（API 冻结）、`requirements.md` §6、`format-scope.md` §2/§3

## 背景

ADR-019 曾裁决「动画编码不做」，理由是编码要处理帧差、disposal 决策与时间轴，工作量与收益不成比例。该裁决在帧**解码**侧留出了能力（`TryEnumerateFrames`），编码侧保持单帧。

消费方迁移改变了收益判断。参考实现路径中的图片库在保存时会保留非泛型图像对象的全部帧，而本库只有单帧 GIF 编码入口；迁移后动画 GIF 资产会**静默**退化为静态首帧，且消费方测试对动画零覆盖，不会报错。这是无告警的数据丢失，不能靠文档提醒规避。

## 决策

### 1. 新增帧序列编码入口

```csharp
public static bool TryEncodeGifFrames(
    ReadOnlySpan<AnimationFrame> frames,
    int canvasWidth,
    int canvasHeight,
    in GifAnimationEncodeOptions options,
    Span<byte> destination,
    out int bytesWritten,
    out EncodeError error);

public static int GetMaxEncodedSizeGifFrames(int canvasWidth, int canvasHeight, int frameCount);
```

`GifAnimationEncodeOptions` 只有 `LoopCount`（0 = 无限循环，默认；1 至 65535 有限次）。

**输入契约**：每帧的 `AnimationFrame.Pixels` 必须是 `canvasWidth × canvasHeight` 的已合成 RGBA8，与 `TryEnumerateFrames` 的输出直接对接；`Left/Top/Width/Height` 只作信息，不参与编码。`DelayMilliseconds` 按 1/100 秒四舍五入写入（GIF 的时间单位），超出 0 至 655350 毫秒范围截断。

**为什么不用 `TryEncodeGif` 加重载**：单帧入口收 `ReadOnlySpan<byte>` 与尺寸，多帧入口收帧序列与画布，参数形态不同；共用入口会把「单帧 vs 多帧」的分支塞进入口层，且选项类型不同（`GifEncodeOptions` 与 `GifAnimationEncodeOptions`）。独立入口与 ICO 多尺寸编码 `TryEncodeIco(ReadOnlySpan<IconFrame>)` 的既有形态一致。

### 2. 输出形态：整画布帧 + 局部调色板 + disposal=2

每帧写入：

- 图形控制扩展：disposal=2（恢复背景），透明像素存在时带透明索引；
- 图像描述符：全画布区域 + 局部颜色表标志；
- 局部颜色表：每帧独立量化（中位切分，ADR-GIF-QUANT），255 色 + 1 个透明索引或 256 色；
- LZW 子块：最小码长 8，与单帧编码器同一条路径。

不写全局颜色表；多帧时写 NETSCAPE2.0 循环扩展，单帧不写。

**为什么整画布而不是帧差**：帧差要引入变化区域检测、disposal 决策（4 种）与跨帧调色板复用，每一项都需要独立验证；而输入契约是「已合成画布」，整画布写入与 `TryEnumerateFrames` 的合成语义天然对称，往返可逐像素校验。代价是体积：每帧都是一份整画布 LZW 流与一份局部色表。

**为什么每帧局部调色板而不是全局**：全局色表要求所有帧共用一个 256 色量化结果，跨帧颜色差异大时质量明显下降；局部色表按帧量化，质量与单帧编码一致，实现也更简单（复用 `Quantizer.Build`）。

### 3. 范围：只做 GIF

APNG 与动画 WebP 编码不做。三者的容器与帧语义差异大（APNG 是 PNG 块序列、WebP 是 RIFF ANMF），没有同一消费方需求；GIF 是当前唯一有「保存动画」实际场景的格式。

### 4. 能力位

`EncodeCapability.Frames` 的定义从「多尺寸图标编码」扩展为「帧序列编码（IconFrame 多尺寸图标 / AnimationFrame 动画帧）」，GIF 声明该位。这是能力位的语义扩展而非新位：两者都是「输入是帧序列、输出是单容器」的编码形态，能力测试与矩阵工具按格式声明，不按位义分支。

### 5. 文档载体修订

| 载体 | 修订 |
|---|---|
| `requirements.md` §6 | 「动画编码不做」收窄为「APNG 与动画 WebP 编码、跨格式动画转换不做」 |
| `format-scope.md` 编码矩阵 | GIF 行改为「单帧与动画」；排除项只留 APNG/动画 WebP 编码 |
| `README.md` | 格式表 GIF 编码列与已知限制段同步 |
| `docs/decisions/ADR-019` | 追加后续修订节指向本 ADR，原文不改写 |

## 后果

- 动画 GIF 可完整往返：`TryEnumerateFrames` 输出直接作为 `TryEncodeGifFrames` 输入，帧数、延迟、像素经本库与参考解码器双侧验证。
- 产物体积大于带帧差的编码器：体积约为「帧数 × 单帧整画布」量级。这是首版的功能性取舍，不设体积判据（`perf-thresholds.md` 无 GIF 动画编码行）。
- 透明为 1 位（GIF 格式约束）：alpha < 128 的像素编码为透明索引，往返后 alpha 为 0，其余为 255。与单帧编码的透明策略一致。
- 后续若体积成为问题，可加变化区域 bbox 与跨帧调色板复用，API 与输入契约不变。

## 验证

1. 本库编码 → 本库 `TryEnumerateFrames` 读回：帧数、延迟、像素逐点校验（`GifAnimationEncodeTests.RoundTrip_TwoFrames_OursToOurs`）。
2. 本库编码 → 参考解码器读回：帧数与像素校验（`EncodedAnimation_IsReadableByReferenceDecoder`）。
3. 循环扩展字节布局、透明往返、延迟取整、容量回填、参数错误、确定性与上界覆盖各有独立用例。
4. `capability-matrix --check` 通过；全量测试绿。

## 2026-12-07 后续修订

§3「只做 GIF」的范围裁决被 ADR-031 取代：APNG 与动画 WebP 的帧编码在同日按消费方迁移需求补齐（`TryEncodePngFrames` / `TryEncodeWebpFrames`）。GIF 的输入契约、输出形态（整画布 + 局部调色板 + disposal=2）与不做帧差的取舍保持不变；三格式共用同一 `AnimationFrame` 输入契约。原文不追溯改写。

## 2026-12-08 后续修订

§2「为什么整画布而不是帧差」与「后果」段的「不做帧差」被 ADR-035 决策 2 取代：同源动画重编码体积 +28% 是真实开销，三格式改为统一帧差引擎（变化矩形、局部调色板、disposal 按差异选择）。GIF 的 disposal 不再固定 2；输出仍保证回读逐帧合成与源一致。输入契约（已合成整画布）不变。原文不追溯改写。
