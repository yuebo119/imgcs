# Flint 换库审计提出的能力与质量需求（2026-12-07）

> 来源：Flint 于 2026-12-07 完成图像库迁移后做的一轮换库审计。审计方法：PIL 13 作独立输入生成器与像素校验器；Flint 基线（迁移前实现，黑盒）与迁移后实现跑同一批输入；真实站点产物逐图比对。以下需求均附实测数字与可复现样本，API 命名为草案，按本项目规范调整。
>
> 依据：Flint 审计记录见其仓库 `.ai/state.md`「换库审计与修复」节与提交 `4739be7`。

## 需求总览

| 编号 | 需求 | 优先级 | 触发场景 | 现状（2026-12-07，v0.1.0） |
| --- | --- | --- | --- | --- |
| FR-01 | CMYK/YCCK JPEG 解码 | P0 | 印刷导出、扫描件 | 4 分量 JPEG 返回 `UnsupportedFeature` |
| FR-02 | 动画 WebP 的 `TryReadInfo` | P0 | 动画 WebP 输入 | 合法 ANMF 返回 `InvalidData`（帧枚举正常） |
| FR-03 | GIF 循环次数读取 | P0 | 动画 GIF 重建 | 只写不读，调用方需自解析 |
| FR-04 | APNG 编码 | P0 | APNG 缩放/重编码 | 只有帧读取，无编码器 |
| FR-05 | 动画 WebP 编码 | P0 | 动画 WebP 缩放/重编码 | 只有帧读取，无编码器 |
| FR-06 | JPEG 4:2:0 色度路径质量 | P1 | 体积敏感的重编码 | 纯色/高对比图 22.4 dB，4:4:4 为 34.6 dB |
| FR-07 | WebP 有损编码质量 | P1 | 模板显式要求 WebP | PSNR 比基线低 2.2 dB（ADR-026 阶段 2-4） |
| FR-08 | PNG `Auto` 色彩类型与 tRNS 契约 | P2 | 透明图编码 | 行为正确，但选择规则未文档化 |
| FR-09 | 16 位 PNG 降 8 位的舍入策略 | P2 | 深度图/科学图 | 可解码，降位方式未声明 |
| FR-10 | 错误语义一致性（能力边界 vs 数据错误） | P2 | 非法/不支持输入 | 合法 ANMF 报 `InvalidData`（应为 `UnsupportedFeature` 或成功） |

## FR-01 CMYK/YCCK JPEG 解码（P0）

**动机**：Flint 基线可解码 CMYK JPEG（站点里的印刷图、扫描件、设计稿导出）。迁移后此类文件在 Flint 资产管线回退直通、在模板 `images` 变换中构建失败。审计样本：PIL 生成的 16×16 CMYK JPEG，基线解码成功且重建为 sRGB，本库返回 `UnsupportedFeature`。

**需求**：

- 基线（SOF0）与渐进式（SOF2）4 分量 JPEG 解码到 RGBA8
- 支持 Adobe APP14 `transform` 标志（0 = CMYK 直通，2 = YCCK）
- 无 ICC 剖面时按常见约定转换（CMYK→RGB 使用与主流解码器一致的公式；有 ICC 时可选支持或明确忽略）
- 拒绝仍走 `UnsupportedFeature` 的仅限算术编码、12 位等真实未实现项

**API 草案**：无新入口，`TryDecodeInto` / `TryDecode` / `TryReadInfo` 内部扩展；`ImageInfo.Format` 仍为 `Jpeg`。

**验收判据**：

1. 样本集覆盖：基线 CMYK、渐进式 CMYK、YCCK（APP14 transform=2）、带 ICC 的 CMYK，各至少 3 个尺寸（16×16、256×256、1024×1024）
2. 与独立参考解码器（黑盒）输出对比，sRGB 转换后 PSNR ≥ 40 dB，平均通道差 ≤ 2
3. `TryReadInfo` 对上述样本成功且返回源尺寸
4. 回归：现有 JPEG 基线/渐进式用例字节级不变

**样本生成（PIL，可登记为语料来源）**：

```python
from PIL import Image
Image.new("CMYK", (256, 256), (0, 128, 128, 0)).save("cmyk_baseline.jpg", quality=90)
Image.new("CMYK", (256, 256), (0, 128, 128, 0)).save("cmyk_progressive.jpg", quality=90, progressive=True)
```

## FR-02 动画 WebP 的 TryReadInfo（P0）

**动机**：Flint 的解码入口先 `TryReadInfo` 再 `TryDecodeInto`。动画 WebP（RIFF + ANMF）在 `TryReadInfo` 返回 `InvalidData`，导致静态路径整体失败；而 `TryEnumerateFrames` 对同字节返回 2 帧、画布 20×10。同一输入两个入口结论矛盾。

**需求**：

- `TryReadInfo` 解析 VP8X 画布尺寸（ANMF 容器），返回画布宽高、`ImageFormat.Webp`、`HasAlpha` 按 VP8X 标志
- 若首版仍不解码动画 WebP 静态首帧，也应让 `TryReadInfo` 成功返回画布信息，`TryDecode*` 明确返回 `UnsupportedFeature`（不是 `InvalidData`）
- 错误分类：合法容器但能力未覆盖 = `UnsupportedFeature`；签名/结构损坏 = `InvalidData`

**验收判据**：

1. PIL 生成的 2 帧动画 WebP（20×10）`TryReadInfo` 成功，尺寸 20×10
2. 截断/改坏 ANMF 长度的样本返回 `InvalidData`
3. 静态 WebP 的 `TryReadInfo` 结果与非动画版本一致（回归）

**样本生成**：

```python
from PIL import Image
a = Image.new("RGB", (20, 10), (255, 0, 0)); b = Image.new("RGB", (20, 10), (0, 255, 0))
a.save("anim.webp", save_all=True, append_images=[b], duration=100, loop=0, quality=90)
```

## FR-03 GIF 循环次数读取（P0）

**动机**：Flint 重建动画 GIF 时需要保留源循环次数。当前 `TryEnumerateFrames` 只给帧与延迟，循环次数需调用方自己扫 `NETSCAPE2.0` 扩展（Flint 已临时自行解析，约 15 行）。

**需求**：帧枚举或新的动画信息入口暴露循环次数（0 = 无限，缺省 0），可直接喂给 `GifAnimationEncodeOptions.LoopCount`。

**API 草案**（二选一，按本项目风格定）：

```csharp
// 方案 A：新增动画信息入口（同时解决 FR-02）
public static bool TryReadAnimationInfo(
    ReadOnlySpan<byte> data,
    out AnimationInfo info,
    out DecodeError error,
    in DecodeOptions options = default);

public readonly struct AnimationInfo
{
    public ImageFormat Format { get; }
    public int Width { get; }
    public int Height { get; }
    public int FrameCount { get; }
    public int LoopCount { get; }   // GIF：NETSCAPE2.0；APNG/WebP：相应字段；缺省 0
}

// 方案 B：TryEnumerateFrames 增加 out int loopCount（破坏性，不推荐）
```

**验收判据**：

1. PIL `loop=2` 的 3 帧 GIF 返回 `FrameCount=3`、`LoopCount=2`；`loop=0` 返回 0
2. 无 NETSCAPE2.0 扩展的 GIF 返回 0
3. 静态 GIF 返回 `FrameCount=1`

## FR-04 APNG 编码（P0）

**动机**：Flint 基线保留 APNG 动画（解码多帧、逐帧缩放、重新编码）。本库只有 APNG 帧读取；Flint 现以「无变换直通原字节」规避，一旦模板要求缩放 APNG 就退化为首帧。

**需求**：新增 APNG 帧编码，与 `TryEncodeGifFrames` 对称。

**API 草案**：

```csharp
public readonly struct ApngEncodeOptions
{
    public static ApngEncodeOptions Default => default;
    public int LoopCount { get; init; }   // 0 = 无限
    public PngCompressionLevel CompressionLevel { get; init; }
    // 可选：帧 disposal / blend 语义，按 APNG 规范默认 source-over + 整画布
}

public static bool TryEncodePngFrames(
    ReadOnlySpan<AnimationFrame> frames,
    int canvasWidth,
    int canvasHeight,
    in ApngEncodeOptions options,
    Span<byte> destination,
    out int bytesWritten,
    out EncodeError error);

public static int GetMaxEncodedSizePngFrames(int canvasWidth, int canvasHeight, int frameCount);
```

**验收判据**：

1. 2 帧 20×10、`duration=100`、`loop=0` 的 APNG 可由 PIL 与主流浏览器打开：帧数 2、每帧延迟 100 ms、无限循环
2. 帧像素与输入 `AnimationFrame.Pixels` 逐像素一致（无损）
3. 单帧输入等价于 `TryEncodePng` 的结果语义（静态 PNG，无 acTL）
4. 容量上界准确：`GetMaxEncodedSizePngFrames` 对 1–100 帧样本不低估

## FR-05 动画 WebP 编码（P0）

**动机**：同 FR-04。Flint 基线可重编码动画 WebP 并保留帧；本库只有读。

**需求**：新增动画 WebP 编码（RIFF/ANMF），帧延迟、循环次数、每帧整画布。

**API 草案**：

```csharp
public readonly struct WebpAnimationEncodeOptions
{
    public static WebpAnimationEncodeOptions Default => default;
    public int LoopCount { get; init; }        // 0 = 无限
    public int Quality { get; init; }          // 1..100，默认 75，复用有损参数
    public bool Lossless { get; init; }        // 默认 false（有损逐帧）
}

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

**验收判据**：

1. 2 帧 20×10、`duration=100`、`loop=2` 的动画 WebP 可由 PIL 与浏览器打开：帧数、延迟、循环正确
2. 有损模式下帧 PSNR 与同质量静态 WebP 编码的差距 ≤ 1 dB
3. 容量上界不低估；AOT 五平台编译运行通过

## FR-06 JPEG 4:2:0 色度路径质量（P1）

**动机**：Flint 当前被迫固定 4:4:4，因为本库 4:2:0 的重编码质量明显低于 4:4:4（PIL 标准解码实测：PNG 源棋盘 22.4 dB 对 52.9 dB）。固定 4:4:4 的代价是照片体积 +5% 到 +34%。若 4:2:0 质量接近 4:4:4，Flint 可回到 4:2:0 省体积。

实测（PIL 源 → JPEG q85，PSNR 用 PIL 标准解码，基线为迁移前实现的黑盒产物）：

| 源 | 基线 4:2:0 | 本库 4:2:0 | 本库 4:4:4 |
| --- | --- | --- | --- |
| PNG 源 8 px 棋盘 | 16.4 dB | 22.4 dB | 52.9 dB |
| PNG 源纯色分界 | 34.7 dB | 40.5 dB | 52.9 dB |
| PNG 源 4K 照片 | 44.4 dB | 未单独测 | 46.5 dB |
| JPEG 源 8 px 棋盘 | 43.2 dB | 22.4 dB | 34.6 dB |
| JPEG 源纯色分界 | 99.0 dB | 40.5 dB | 52.6 dB |

两个场景的结论不同：PNG 源（转码）基线 4:2:0 本身差，本库 4:2:0 略好但远低于 4:4:4；JPEG 源（重编码）基线因同网格往返接近无损，本库 4:2:0 明显更差。共同问题是本库 4:2:0 的绝对质量低。

**需求**：色度下采样用与主流编码器一致的加权/盒式均值，上采样用双线性或三角形插值（避免最近邻/零填充），使 4:2:0 质量接近本库 4:4:4 与基线水平。

**验收判据**：

1. PNG 源棋盘与纯色分界 4:2:0 PSNR ≥ 45 dB（当前 22.4 / 40.5，4:4:4 上限 52.9）
2. JPEG 源棋盘 4:2:0 PSNR ≥ 40 dB（当前 22.4，基线 43.2），纯色分界 ≥ 90 dB（当前 40.5，基线 99.0）
3. 4K 照片 4:2:0 与 4:4:4 的 PSNR 差 ≤ 2 dB
4. 4:2:0 体积比 4:4:4 小 ≥ 15%（同一照片、同质量）
5. 基线/渐进式 JPEG 解码回归不变

## FR-07 WebP 有损编码质量（P1）

**动机**：Flint 模板显式要求 WebP 时使用有损编码。审计实测比基线低 2.2 dB（照片 41.2 对 43.4 dB），ADR-026 已登记该差距且未达发布判据。

**需求**：按 ADR-026 阶段 2-4 补齐（环路滤波、RD 代价、trellis 量化）。

**验收判据**：ADR-026 判据全过（体积中位 ≤1.15、最差 ≤1.40、PSNR 差 ≥ -0.5 dB、耗时 ≤1.2、可解码 100%、确定性）。样本沿用 ADR-026 现有语料，不新造。

## FR-08 PNG Auto 色彩类型与 tRNS 契约（P2）

**动机**：Flint 的 Pad 透明依赖 `PngColorType.Auto` 在透明输入上输出调色板 + tRNS。行为目前正确（PIL 读 `transparency=0`，角落 RGBA (0,0,0,0)），但选择规则未文档化，调用方无法据此写契约测试。

**需求**：在 `docs/format-scope.md` 或编码选项文档中写明：

- 何时输出灰度/灰度+alpha/RGB/RGBA/调色板（含全不透明输入的降通道规则）
- 透明输入时 tRNS 的写入条件与透明索引约定
- `PaletteColors`、`Dither` 与 Auto 的交互

**验收判据**：文档条款与实现逐条对应；新增 2 个契约用例（全不透明 → 无 tRNS；含透明索引 → 有 tRNS 且索引正确）。

## FR-09 16 位 PNG 降 8 位的舍入策略（P2）

**动机**：Flint 默认解码布局为 Rgba32，16 位 PNG 源会降 8 位输出。降位方式（舍入或截断）未声明，影响色彩平滑度。

**需求**：文档化降位为 `(v * 255 + 32767) / 65535` 式舍入（或与现有实现一致并声明），并在 `docs/format-scope.md` 标注。

**验收判据**：16 位 0/128/255/32768/65535 梯度 PNG 降位后误差 ≤ 1 级；文档与实现一致。

## FR-10 错误语义一致性（P2）

**动机**：FR-02 暴露的同类问题。合法但未实现的容器形态应报 `UnsupportedFeature`；`InvalidData` 只用于结构损坏。否则调用方无法区分「换格式/换工具」与「文件坏了」。

**需求**：审计并统一 `DecodeError` 的使用边界，尤其：ANMF 容器、CMYK JPEG、算术编码 JPEG、12 位 JPEG、多页 TIFF 的单页入口（已有约定，照此列清单）。

**验收判据**：一份「格式/特性 → 错误枚举」对照表进 `docs/format-scope.md`；每个条目有对应用例。

## Flint 侧交接点（实现后可移除的临时绕行）

| 本库需求 | Flint 现有临时绕行 | 完成后 Flint 动作 |
| --- | --- | --- |
| FR-01 CMYK | 错误信息提示转 sRGB | 错误分支保留，正常路径恢复 |
| FR-02 ANMF TryReadInfo | 动画 WebP 无变换直通 | 直通分支可保留（性能更优）或删 |
| FR-03 LoopCount | 自解析 NETSCAPE2.0（约 15 行） | 改用 `TryReadAnimationInfo`，删自解析 |
| FR-04/05 APNG/动画 WebP 编码 | 无变换直通、有变换取首帧 | 有变换时改走帧编码，删首帧降级 |
| FR-06 4:2:0 质量 | 固定 4:4:4（照片体积 +5%） | 回到 4:2:0，体积回到基线水平 |
| FR-07 WebP 质量 | 无 | 无需变更 |

Flint 侧对应的临时实现位置（供交接核对）：`src/Flint.Core/Assets/ImageProcessor.cs` 的动画分支与 `ReadGifLoopCount`；`src/Flint.Core/Templates/TemplateAssetTransforms.cs` 的 `TryTransformAnimatedGif`。
