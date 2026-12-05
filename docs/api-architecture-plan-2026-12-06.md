# API 与架构收口方案（2026-12-06）

> 定位：`docs/api-architecture-audit-2026-12-06.md` 的执行版。审计记录问题与证据，本文档记录执行范围、任务、验收与回滚。
> 本轮执行范围经用户指令确认：审计发现的问题与优化建议全部实施，明确不做的两项在第 5 节附理由。
> 基线：HEAD `83393ab`。规模口径：S 为单文件小改，M 为 2 至 4 文件，L 为跨格式批量。

## 1. 执行原则

1. 批内按任务顺序执行，每批结束跑验收命令，全绿进入下一批。
2. 每项先写锁定测试再改实现；不可测项（纯文档）在提交信息标注。
3. 单次提交只做一件事；API 变更与内部重构不同提交。
4. 改动 `src/` 的提交注明审计编号（A-x、B-x）。
5. 公开面变更后重生成五个基线，基线提交信息带 `api-baseline:` 前缀。
6. 不做「顺手优化」；执行中发现的新问题进第 6 节待登记区。

## 2. 批 1：API 形态收口（A-1 至 A-5、B-4）

### 2.1 A-1 上界入口单语义

问题：`GetMaxEncodedSize(width, height, Ico|Cur)` 对超过 256 的尺寸返回 0，而 0 的契约是「格式无编码方向」；同族多帧上界对非法帧尺寸抛。

改动：

- `src/ImgCs/ImageCodec.Icon.cs`：`GetMaxIconEncodedSize` 的超限分支由 `return 0` 改为抛 `ArgumentOutOfRangeException`，异常信息带尺寸与上限。
- `src/ImgCs/ImageCodec.cs`：`GetMaxEncodedSize` 的 XML 注释补充「超过格式自身上限（ICO/CUR 为 256）同样抛」。

验收：`GetMaxEncodedSize(257, 257, Ico)` 抛；`(256, 256)` 返回正数；`(1, 1, Ani)` 仍返回 0。测试落 `IconTests`。

### 2.2 A-2 页查询入口受约束选项管辖

问题：两入口不接收 `DecodeOptions`，`MaxInputBytes` 与 `MaxEdge` 不生效，与 `TryReadInfo` 结论相反。

改动：

- `src/ImgCs/ImageCodec.Pages.cs`：
  - `TryReadPageCount(data, out pageCount, out error, in DecodeOptions options = default)`，入口先查 `options.IsInputLengthValid(data.Length)`。
  - `TryReadPageInfo(data, pageIndex, out info, out error, in DecodeOptions options = default)`，请求改用传入的 `options`。
- `PublicAPI` 两行迁移（Shipped 删旧、Unshipped 加新）。
- README 的页示例无需改（默认参数）。

验收：`MaxInputBytes` 收紧时两入口返回 `DimensionTooLarge`；`TryReadPageInfo` 在 `MaxEdge` 收紧时返回 `DimensionTooLarge`。测试落 `DecodeOptionsFacadeTests`。

### 2.3 A-3 布局转换补 default

问题：`FacadePost.ConvertLayout` 的 switch 无 default，次版本新增 `PixelFormat` 值会静默不写并返回成功。

改动：

- `src/ImgCs/FacadePost.cs`：switch 末尾加 default 返回 `UnsupportedFeature`，注释说明「防御次版本新增枚举值；当前不可达，因为 bpp 查询先拦截」。
- 新增测试：枚举全部 `PixelFormat` 值，断言 `GetBytesPerPixel > 0` 且 `ConvertLayout` 对 1×1 图返回成功。新增值漏登记 bpp 或漏写分支都会红。

### 2.4 A-4 视图解构收窄

问题：两个公开 `Deconstruct` 重载，4 出参版丢 `Format`，解构重建静默退回 Rgba32。

改动：

- `src/ImgCs.Imaging/ImageView.cs`：4 出参重载改 `internal`，5 出参保持 public。
- `PublicAPI.Shipped.txt` 删 4 出参行。
- 内部调用点不变（同程序集可见）。

验收：`PublicAPI` 中 `ImageView.Deconstruct` 只剩 5 出参；构建零警告。

### 2.5 A-5 第二图统一 ImageView

问题：`Overlay` / `Mask` 第二图是裸 span 加独立 stride，布局放在选项 nullable 字段，与其余 26 个入口形态不一致。

改动：

- `src/ImgCs.Imaging/ImageOps.Composite.cs`：
  - `Overlay(in ImageView image, in ImageView overlay, Span<byte> destination, int destinationStride, in OverlayOptions options, out ProcessingError error)`
  - `Mask(in ImageView image, in ImageView mask, Span<byte> destination, int destinationStride, in MaskOptions options, out ProcessingError error)`
  - 第二图布局从 `ImageView.Format` 取，接受 `PixelFormatInfo.Describe` 有效的 5 种 8 位布局（与源同面）；尺寸必须与源一致。
- `src/ImgCs.Imaging/ImagingTypes.cs`：删除 `OverlayOptions.OverlayFormat` 与 `MaskOptions.MaskFormat`。
- `PublicAPI.Unshipped.txt` 删两字段、更新两入口签名。
- 测试补异布局组合（源 Rgba32 + 第二图 Bgra32、源 Gray8 + 第二图 Rgb24），断言产物与预转换同布局一致。

### 2.6 B-4 帧枚举改 Span

问题：`TryEnumerateFrames` 与三个 FrameReader 收 `ReadOnlyMemory`，内部只用 `.Span`，帧像素是新分配，Memory 无所有权依据。

改动：`ImageCodec.Animation.cs`、`GifFrameReader.cs`、`PngFrameReader.cs`、`WebpFrameReader.cs` 的参数类型改 `ReadOnlySpan<byte>`；测试里 `.AsMemory(0, n)` 改 `.AsSpan(0, n)`，`ReadOnlyMemory<byte>.Empty` 改 `ReadOnlySpan<byte>.Empty`；`PublicAPI` 迁移。

验收：动画测试全绿；`PublicAPI` 中 `TryEnumerateFrames` 首参为 `System.ReadOnlySpan<byte>`。

## 3. 批 2：门禁与文档（B-1、B-2、B-3、B-7、B-8、B-10）

### 3.1 B-1 校验例外登记

`docs/architecture.md` §12 三层规则后加一行例外：`DecodeOptions.PixelFormat` 未定义值不在 init 抛，由入口返回 `UnsupportedFeature`，理由是前向兼容（旧库遇到新枚举值应可恢复拒绝）。

### 3.2 B-2 选项逐属性门禁

`tools/arch-invariants.mjs` 的 `checkOptionGuards` 由文件级改为逐 init 属性块：

判据：每个含 `init` 的属性，块内必须出现 `OptionGuard.`、`OptionRange.` 或 `ArgumentOutOfRangeException`，或满足以下豁免之一：

- 属性类型为 `bool` 或 `byte`（全值域合法）。
- 属性在脚本内白名单，且白名单条目带理由（跨字段约束走入口、`PixelFormat` 前向兼容、`Pad` 通道值）。

文件范围扩到 `DecodeOptions.cs`、`EncodeOptions.cs`、`ImagingTypes.cs`、`ImagingFilterTypes.cs`、`TransformOptions.cs`、`QuantizeTypes.cs`。

验收：删除任一受检属性的 init 校验后脚本变红（坏输入探针）。

### 3.3 B-3 能力位接通

问题：`Orientation` / `Scale` 能力位无行为消费者，门面用 `Format == Jpeg` 硬编码。

改动：

- `src/ImgCs/FacadePost.cs`：`ApplyOrientation` / `ApplyOrientationInto` 的方向处理开关改为 `CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Orientation)`；方向读取仍按格式（当前仅 JPEG）。
- `src/ImgCs/ImageCodec.Region.cs`：`ResolveOutputInfo` 同样改用能力位。
- `src/ImgCs/ImageCodec.cs`：`TryDecodeInto` / `TryDecode` 的快速路径判据改为「`ApplyOrientation` 且格式声明 Orientation 能力」，顺带消除非 JPEG 格式的无谓整图中转。
- `src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs`：注释注明 `Scale` 位为文档位，行为由 codec 自读 `ScaleDenom`。

验收：JPEG 行为不变；PNG 在 `ApplyOrientation = true` 时不再走中转（路径探针或像素一致性测试）；能力表测试补充「声明 Orientation 的格式与门面生效集合一致」。

### 3.4 B-7 多页入口说明

`ImageCodec.TryDecode` 的 XML 注释补一句：多页 TIFF 返回 `UnsupportedFeature`，GIF/APNG/WebP 解首帧，多页与动画分别走 `TryDecodePage` 与 `TryEnumerateFrames`。

### 3.5 B-8 项目注释

`src/ImgCs/ImgCs.csproj` 的 `IncludeInternalAssemblies` 注释删除「Primitives」。

### 3.6 B-10 选项形态规则

`docs/architecture.md` §12 加一行：选项 struct 的默认值，零值即默认用普通字段，非零默认用 nullable backing field 加 getter 兜底。

## 4. 批 3：内部一致性（B-5、B-6、B-9）

### 4.1 B-5 编码目标守卫

新增 `src/ImgCs.Core/EncodeDestinationGuard.cs`：

```csharp
internal static class EncodeDestinationGuard
{
    public static bool Ensure(Span<byte> destination, int required, out int bytesWritten, out EncodeError error);
}
```

语义：`destination.Length < required` 时回填 `required` 并返回 `DestinationTooSmall`；`required` 必须是实际所需长度（ADR-027 §2.1）。

替换 11 个格式的入口层容量判断（Bmp、Exr、Gif、Icon 两处、Jpeg、Pbm、Png、Qoi、Tga、Tiff 三处、Webp 两处）。熵编码器内部的流内边界检查（Tga RLE、Vp8、Vp8l）保留，并在文件内注释说明「流内边界，不属于入口容量判据」。

验收：各格式两段式精确重试用例保持绿；产物逐字节一致（编码产物哈希）。

### 4.2 B-6 源与目标判据拆分

`src/ImgCs.Imaging/ImageOps.Helpers.cs`：`Ensure` 拆为 `EnsureSource`（源不足返回 `InvalidArgument`，与编码侧 `SourceGuard` 一致）与 `EnsureDestination`（目标不足返回 `DestinationTooSmall`）；尺寸上限检查两处共用。

验收：源短于声明尺寸返回 `InvalidArgument`；目标不足仍返回 `DestinationTooSmall`。

### 4.3 B-9 Luma 合并

`Compositing.Luma` 删除，改调 `Filters.Luma`（两份实现逐字相同，均为 `(299R + 587G + 114B + 500) / 1000`）；`Filters.Luma` 由 private 改 internal。

验收：Mask 的亮度模式产物逐字节一致。

## 5. 明确不做

| 项 | 不做理由 | 复活条件 |
|---|---|---|
| C-1 D4 变换合并（EXIF 方向、`ImageOps.Transform`、`Rotator` 90 度） | 三处契约不同（原地安全声称、读写分离、任意角度重采样），`OrientationTransform` 已按方向做过行内优化；合并需统一契约并保留 8 条优化路径，回归风险大于可维护性收益 | JPEG 方向重排需要改算法，或 AOT 口径下发现内联收益 |
| C-2 `QuantizedImage` 与 `QuantizeResult` 双类型 | 分层必要代价：`WuQuantizer` 在 Abstractions，公开结果类型在 Imaging，Abstractions 不能反向引用 | 分层调整或公开类型迁入 Abstractions（需新 ADR） |

## 6. 批 4：基线与验证

1. 重生成 `tools/api-surface-baseline.json`、`tools/arch-invariants-baseline.json`、`tools/public-struct-baseline.json`、`tools/freeze-manifest.json`；`file-size-baseline.txt` 只在新文件超限时更新（`EncodeDestinationGuard.cs` 约 30 行，不触发）。
2. `bash tools/verify.sh`，失败 0 步；AOT 在本机可跑，跳过 0 步。
3. 全量测试与 AOT 探针覆盖保持。
4. 文档同步：`architecture.md`（§12 两条规则与例外、§10 分派说明如受 B-3 影响）、README（Overlay/Mask 示例如有）、`format-scope.md` 不动。

## 7. 任务表

| ID | 任务 | 文件 | 规模 | 依赖 | 验收 |
|---|---|---|---|---|---|
| A-1 | 上界单语义 | ImageCodec.Icon.cs、ImageCodec.cs | S | 无 | 257 抛、256 正常、Ani 为 0 |
| A-2 | 页入口 options | ImageCodec.Pages.cs、PublicAPI、测试 | S | 无 | 两入口受上限约束 |
| A-3 | 转换 default | FacadePost.cs、测试 | S | 无 | 全枚举布局转换成功 |
| A-4 | 解构收窄 | ImageView.cs、PublicAPI | S | 无 | 公开面只剩 5 出参 |
| A-5 | 第二图 ImageView | ImageOps.Composite.cs、ImagingTypes.cs、PublicAPI、测试 | M | 无 | 异布局组合产物一致 |
| B-4 | 帧枚举 Span | Animation.cs、3 FrameReader、PublicAPI、测试 | S | 无 | 动画测试绿 |
| B-1 | 校验例外登记 | architecture.md | S | 批 1 | 文档审阅 |
| B-2 | 逐属性门禁 | arch-invariants.mjs | M | 批 1 | 坏输入探针变红 |
| B-3 | 能力位接通 | FacadePost.cs、Region.cs、ImageCodec.cs、能力表注释、测试 | M | 批 1 | JPEG 不变；PNG 不走中转 |
| B-7 | 多页注释 | ImageCodec.cs | S | 无 | 文档审阅 |
| B-8 | csproj 注释 | ImgCs.csproj | S | 无 | 文档审阅 |
| B-10 | 选项形态规则 | architecture.md | S | 无 | 文档审阅 |
| B-5 | 编码目标守卫 | 新 Core 文件、11 格式 | L | 批 1 | 两段式用例绿；产物一致 |
| B-6 | 源目标判据拆分 | ImageOps.Helpers.cs | S | 无 | 源短 InvalidArgument |
| B-9 | Luma 合并 | Filters.Helpers.cs、Compositing.cs | S | 无 | Mask 产物一致 |

## 8. 风险与回滚

| 风险 | 缓解 | 回滚 |
|---|---|---|
| A-5 改签名波及 README/DocSamples | 同批更新示例，DocSamples 编译验收 | 单提交回滚 |
| A-2/B-4 签名变更 | 未发布，零成本；基线同批重生成 | 单提交回滚 |
| B-3 接通能力位改变非 JPEG 方向路径 | 输出像素不变，补一致性测试 | 单提交回滚 |
| B-5 触及 11 个编码器 | 按格式分组提交，产物哈希比对 | 按格式回滚 |
| B-2 门禁改造误报存量 | 白名单带理由，先跑报告模式核对 | 单提交回滚 |

## 9. 执行记录

| 批 | 内容 | commit | 验收输出 | 偏差 |
|---|---|---|---|---|
| 1 | A-1..A-5、B-4 | `d044fe2` | 全量 1172 项通过；api-surface 与 public-struct 基线同步；五个静态门禁绿 | 测试撞出 `ApplyMask` 的既有隐藏假设（读遮罩内容用了源的通道偏移），A-5 同批修复 |
| 2 | B-1、B-2、B-3、B-7、B-8、B-10 | `4937897` | 全量 1173 项通过；逐属性门禁坏输入探针变红后恢复绿；doc-symbol 通过 | 无 |
| 3a | B-6、B-9 | `59729ba` | 全量 1173 项通过；源不足错误码改 InvalidArgument 的锁定测试同步 | 行为变更已记录 |
| 3b | B-5 | `b69c989` | 全量 1173 项通过；file-size 门禁一度因 TGA 注释增行拦截，改行尾注释后收敛 | 首次全量遇机器慢批，WebP 有损耗时断言误报；单跑与复跑均绿 |
| 4 | 基线重生成与全量验证 | 本批 | 见第 10 节 | |

## 10. 批 4 验收

1. `tools/api-surface.mjs --check`：三程序集哈希一致（批 1 已重生成）。
2. `tools/arch-invariants.mjs --check`：五条不变量通过（入口签名、门面方法集合、请求字段、依赖方向、入口成对）。
3. `tools/public-struct-baseline.json`：批 1 已更新（OverlayOptions 与 MaskOptions 各少一个 nullable 字段）。
4. `tools/freeze-manifest.json`：README、architecture、ADR-027、PublicAPI、基线的哈希重生成。
5. `bash tools/verify.sh`：失败 0 步、跳过 0 步。
6. 全量测试：1173 项通过。
7. AOT 探针接入主解决方案（批 4 补充）：`tools/aot-probe` 加入 `ImgCs.slnx` 的 `/tools` 文件夹。此前它独立构建，API 签名变更只由 `verify.sh` 第 4 步暴露（批 1 实际踩中）。接入后坏输入探针成立：把探针改回 `AsMemory`，`dotnet build` 报 CS1503；恢复后绿。

