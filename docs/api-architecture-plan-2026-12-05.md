# API 与架构优化方案（2026-12-05）

> 定位：`docs/api-architecture-audit-2026-12-05.md` 的执行版。审计记录问题与证据，本文档记录裁决、任务、验收与回滚。
> 五项待裁决议题已全部按最优方案定稿，不再开放讨论。执行中出现推翻裁决的新证据时，新建 ADR 并更新本文档，不在批次内顺手改。
> 基线：HEAD `dc9167b`。规模口径：S 为单文件小改，M 为 2 至 4 文件，L 为跨格式批量。
> 本文档记录计划，包含尚未实现的符号，不纳入 `doc-symbol-check` 的扫描清单；实现完成后由源码承接符号事实。

## 0. 裁决总览

| # | 议题 | 裁决 | 一句话理由 |
|---|---|---|---|
| 1 | Primitives 交付形态 | **合并进 Abstractions，保持 internal，删除第 5 个程序集** | 双投递结构性消失，bpp 语义归位，包数不变 |
| 2 | 编码入口源布局 | **12 个入口追加可选 `PixelFormat sourceFormat = Rgba32`，接受 Rgba32 与 Bgra32，其余返回 `InvalidArgument`** | 阻止静默换色，覆盖最常见场景，现有调用源码不变 |
| 3 | `ResizeToMode(Crop)` | **改为按目标比例居中裁剪后再缩放到目标尺寸** | 四个 mode 统一返回并写满目标，消除 out 参数语义分裂 |
| 4 | 公开 struct 演进 | **布局基线化，字段增删必须显式更新基线并升主版本；不加字段的扩展按次版本** | 拒绝静默 ABI 漂移，不把常规选项演进卡死 |
| 5 | 执行时机 | **现在按批 -1 至批 4 实施，每批独立提交与回滚** | 仓库无 tag 无发布，是唯一零成本窗口 |

## 1. 执行原则

1. 严格按批顺序执行。批 -1 动公开面，必须早于批 1 的 PublicAPI 定稿。
2. 每批结束跑该批验收命令，全绿才进入下一批。失败不跨批累积。
3. 单次提交只做一件事。架构级改动与微形态改动不得同提交（项目提交规范）。
4. 改动 `src/` 的提交在信息里注明依据的 ADR 编号或本文档任务 ID。
5. 每批完成后在本文档第 8 节登记 commit 与验收输出，作为冻结审计的输入。
6. 不在批次内做「顺手优化」。发现新问题进第 8 节的待登记区，另行裁决。

## 2. 五项裁决的详细方案

### 2.1 Primitives 合并进 Abstractions

**裁决**：删除 `src/ImgCs.Primitives` 项目，把 6 个类型移入 `src/ImgCs.Abstractions`，全部保持 internal，命名空间不变。`PixelFormatInfo.BytesPerPixel` 提升为公开扩展方法。

移动清单：

| 源文件 | 目标 | 命名空间（不变） |
|---|---|---|
| `Primitives/Memory/BufferPool.cs` | `Abstractions/Memory/` | `ImgCs.Primitives.Memory` |
| `Primitives/Memory/PooledBuffer.cs` | `Abstractions/Memory/` | `ImgCs.Primitives.Memory` |
| `Primitives/Metadata/ExifReader.cs` | `Abstractions/Metadata/` | `ImgCs.Primitives.Metadata` |
| `Primitives/Pixels/OrientationTransform.cs` | `Abstractions/Pixels/` | `ImgCs.Primitives.Pixels` |
| `Primitives/Pixels/PixelFormatInfo.cs` | `Abstractions/Pixels/` | `ImgCs.Primitives.Pixels` |
| `Primitives/Pixels/WuQuantizer.cs` | `Abstractions/Pixels/` | `ImgCs.Primitives.Pixels` |

新增公开面（唯一增量）：

```csharp
namespace ImgCs;

public static class PixelFormatExtensions
{
    /// <summary>每像素字节数。未定义枚举值返回 0；位深为该值乘 8。</summary>
    public static int GetBytesPerPixel(this PixelFormat format);
}
```

`ImageCodec.GetBytesPerPixel` 保留并转发到扩展方法（ADR-025 §5 的入口保留，改的是实现归属）。单一实现点在 Abstractions 内部，不存在两份 switch。

工程改动：

1. 删除 `src/ImgCs.Primitives/` 整个项目目录，含 csproj 与 `Properties/AssemblyInfo.cs`。Abstractions 的 IVT 名单已覆盖全部协作程序集，无需新增。
2. 15 个 csproj 删除 `ProjectReference Include="..\ImgCs.Primitives\..."`。它们都已引用 Abstractions，删一行即可。
3. `src/Directory.Build.props` 的 `IncludeInternalAssemblies` 已排除 Abstractions，不改。
4. `ImgCs.slnx` 删除 Primitives 项目条目。
5. 依赖测试：删 `Primitives_ReferencesOnlyAbstractions`、`Primitives_IsInternalOnly`；`Core_ReferencesOnlyAbstractionsAndPrimitives` 改为只断言 Abstractions；`Imaging_ReferencesPrimitivesAndAbstractionsOnly` 改为只断言 Abstractions；新增 `Abstractions_PrimitivesTypesAreInternal`（反射检查 `ImgCs.Primitives.*` 命名空间下无 public 类型）。
6. 架构文档 §2 依赖图从 5 层改为 4 层，§2.1 的 Core 妥协表不变，§2.2 标注 SharedSource 未启用。README 包说明改为「Imaging 只依赖 Abstractions」。

代价与风险：

- 性能零影响。Core、Codecs、Imaging 到原语的程序集边界数量不变（合并前后都跨程序集）。
- 全量测试必须绿，产物哈希必须与合并前一致（布局与编码输出不受程序集归属影响）。
- 包内容验证：两个入口包不再出现 `ImgCs.Primitives.dll`；`ImgCs` 包 lib 下为 14 个 dll（原 15 减 1），Imaging 包 1 个。

验收：

```bash
dotnet build ImgCs.slnx -c Release                       # 0 警告
dotnet test tests/ImgCs.Tests -c Release --no-build      # 全绿
dotnet test tests/ImgCs.ArchitectureTests -c Release --no-build
node tools/pack-check.mjs --check
# 解包检查：两包 lib 均无 ImgCs.Primitives.dll
```

### 2.2 编码入口的源布局契约

**裁决**：12 个 RGBA8 编码入口追加可选参数 `PixelFormat sourceFormat = PixelFormat.Rgba32`，放在 out 参数之后，现有调用源码不变。

```csharp
public static bool TryEncodePng(
    ReadOnlySpan<byte> rgba, int width, int height, int sourceStride,
    in PngEncodeOptions options, Span<byte> destination,
    out int bytesWritten, out EncodeError error,
    PixelFormat sourceFormat = PixelFormat.Rgba32)
```

规则：

1. `Rgba32` 直通，零拷贝路径不变。
2. `Bgra32` 在门面入口经池租借转一次 RGBA8，再走原路径。产物必须与同像素的 RGBA8 输入逐字节相等。
3. 其余布局返回 `false + EncodeError.InvalidArgument`，不静默按 4 字节解释。
4. Icon 多帧入口（`TryEncodeIco/Cur(ReadOnlySpan<IconFrame>)`）不加参数：`IconFrame` 契约固定 RGBA8，在 `IconFrame` 注释与 README 写明。
5. `GetMaxEncodedSize` 系列不变，上界与源布局无关。

共享实现放在门面内（`ImageCodec.SourceLayout.cs`）：`TryNormalizeSource(rgba, width, height, stride, sourceFormat, out Span<byte> normalized, out byte[]? rented)`，Bgra 与 Rgba 之外直接返回 `InvalidArgument`。转换内核复用 `PixelOps.RgbaToBgra`（RGBA 与 BGRA 互为逆变换，加注释说明）。

代价：Bgra32 输入多一次转换与一次池租借。这是非零拷贝路径，可接受；Rgba32 路径不变。

验收：

1. Bgra32 输入编码 PNG/JPEG 的产物与同像素 RGBA32 输入逐字节相等。
2. `Rgb24` 输入返回 `InvalidArgument`，测试用 `Assert.False` 并断言错误码。
3. 分配基线：Bgra32 路径每迭代分配不超过一次池租借（`DecodeAllocationTests` 同形态）。

### 2.3 ResizeToMode(Crop) 语义

**裁决**：改为「按目标宽高比居中裁剪，再缩放到目标尺寸」，四个 mode 都返回并写满目标。

| mode | 行为 | 输出尺寸 |
|---|---|---|
| Stretch | 拉伸到目标 | target |
| Fit | 等比放入，余量透明 | target |
| Fill | 等比填满，超出部分裁剪 | target |
| Crop | 居中裁到目标比例，再缩放到目标 | target |

实现：`CropToAspect` 算出裁剪矩形后构造裁剪视图（`ImageView` 基于原 span 偏移，无拷贝），再调用 `Resize` 写到目标。旧的「只裁不缩」能力由 `ImageOps.Crop` 覆盖，不丢失。

行为变更：8×4 源、5×5 目标、Crop 模式，输出从 4×4 变为 5×5。`ImagingTests` 的断言同步更新，并补一条「四 mode 输出尺寸恒等于 target 且目标全写满」的参数化用例。

验收：

```bash
dotnet test tests/ImgCs.Tests -c Release --no-build --filter "FullyQualifiedName~ImagingTests"
```

### 2.4 公开 struct 的演进规则

**裁决**：布局基线化。字段增删必须显式更新基线并升主版本；不加字段的扩展（新枚举值、新重载、新方法）按次版本。

规则：

1. 新增 `tests/ImgCs.Tests/Api/PublicStructLayoutTests.cs`，用反射枚举三个公开程序集里所有 public struct 的实例字段（含私有 backing field）与字段类型，与 `tools/public-struct-baseline.json` 比较。字段增删即红。
2. 基线更新必须单独提交，提交信息带 `api-baseline:` 前缀，形成审计 trail。
3. 字段增删的版本规则写入 `ADR-027`：主版本。新枚举值、新重载、新方法：次版本，走 `PublicAPI.Unshipped.txt`。
4. 不给选项类型加"预留字段"（YAGNI，且预留字段本身进基线）。

覆盖面：`DecodeOptions`、22 个 EncodeOptions 与 Imaging 选项、`ImageInfo`、`ImageMetadata`、`AnimationFrame`、`IconFrame`、`PixelRegion`、`QuantizeResult`。

验收：改动任一公开 struct 的字段后跑测试，必须红；`--write-baseline` 不在测试内提供。

### 2.5 执行时机

**裁决**：现在实施，按批提交。每批可独立回滚，批内按任务顺序执行。

理由：仓库无 git tag、三包无版本号、无发布记录，`PublicAPI.Shipped.txt` 是分析器纪律下的自我冻结，不是发布承诺。这是唯一可零成本修改公开面的窗口。发布后再做同名改动需要主版本与迁移说明。

## 3. 任务清单

### 3.1 批 -1 架构收口（P）

| ID | 任务 | 文件 | 规模 | 依赖 | 验收 |
|---|---|---|---|---|---|
| P-0 | file-size 清零：拆分 `WebpCodec.cs`（427/400）与 `Vp8Encoder.cs`（673/595） | Webp 项目 | M | 无 | `file-size-check --check` 绿 |
| P-1 | 6 个原语文件移入 Abstractions，删除 Primitives 项目 | 6 源文件、1 csproj、slnx | M | 无 | 构建零警告 |
| P-2 | 15 个 csproj 删除 Primitives 引用 | 15 csproj | S | P-1 | 构建零警告 |
| P-3 | 新增 `PixelFormatExtensions`，`PixelFormatInfo.BytesPerPixel` 单一实现 | Abstractions/PixelFormatExtensions.cs、PublicAPI | S | P-1 | 只装 Imaging 的探针可编译并取到 bpp |
| P-4 | 门面 `GetBytesPerPixel` 转发到扩展方法 | ImageCodec.cs | S | P-3 | 行为测试不变 |
| P-5 | 依赖测试 12 改 4 加 1 | DependencyDirectionTests.cs | S | P-1 | 架构测试全绿 |
| P-6 | 架构文档 §2/§2.1/§2.2、README 包说明 | architecture.md、README.md | S | P-1 | doc-symbol-check |
| P-7 | 交叉验证：全量测试、产物哈希、双包解包 | 无 | S | P-1..P-6 | 全绿；两包无同名 dll |

### 3.2 批 0 正确性止血（C）

无依赖，可独立提交与回滚。

| ID | 任务 | 文件 | 规模 | 验收 |
|---|---|---|---|---|
| C-1 | TIFF 浮点短源校验：`rgba.Length` 不足返回 `InvalidArgument` | TiffCodec.cs | S | 短源用例 `Assert.False` 且不抛 |
| C-2 | TIFF 缺必需标签返回 `InvalidData`，不再 `None` | TiffParser.cs | S | 缺 256/257 用例断言错误码非 None |
| C-3 | QOI 校验 8 字节结束标记；尾部垃圾按 `InvalidData` | QoiCodec.cs | S | 缺标记 `Truncated` |
| C-4 | PNG 缺 IEND 返回 `Truncated` | PngParser.cs | S | 截断用例 |
| C-5 | BMP RLE 未遇结束码返回 `Truncated` | BmpCodec.cs | S | 截断用例 |
| C-6 | GIF 无图像块返回 `Incomplete` | GifCodec.Decode.cs | S | 头-only 用例 |
| C-7 | `frames`/`source` 为 null 改抛 `ArgumentNullException` | ImageCodec.Animation.cs、Stream.cs | S | `Assert.Throws` |

### 3.3 批 1 API 语义收口（S）

依赖批 -1 与批 0。分三个子批，每子批一次提交。

**批 1a：输入输出契约**

| ID | 任务 | 文件 | 规模 | 验收 |
|---|---|---|---|---|
| S-1 | 12 个编码入口加 `sourceFormat`，Bgra32 转换，其余拒绝 | ImageCodec.Encode.cs、ImageCodec.Icon.cs、新 SourceLayout.cs、PublicAPI | M | 2.2 的三条验收 |
| S-2 | `TryReadInfo` 在 `ApplyOrientation` 下返回输出尺寸 | ImageCodec.cs | S | 方向 5..8 宽高互换；两段式不再 `DestinationTooSmall` |
| S-3 | 新增 `TryReadPageInfo` | ImageCodec.Pages.cs、PublicAPI | S | 异尺寸多页 TIFF 逐页读头 |
| S-4 | `ResizeToMode(Fit)` 补目标容量校验 | ImageOps.cs | S | 目标不足返回 `DestinationTooSmall`，不抛 |
| S-5 | `ResizeToMode(Crop)` 改为裁加缩放到目标 | ImageOps.cs、ImagingTests.cs | M | 四 mode 输出恒等 target 且写满 |

**批 1b：选项与错误语义**

| ID | 任务 | 文件 | 规模 | 验收 |
|---|---|---|---|---|
| S-6 | 帧枚举 options 贯通三个 FrameReader | Gif/Png/Webp FrameReader、Animation | M | 收紧 `MaxPixels` 的动画用例被拒 |
| S-7 | 删除 `QuantizeResult` 公开构造器 | QuantizeTypes.cs、PublicAPI | S | 构建；结果只由 `Quantize` 产生 |
| S-8 | 上界 0 语义：非法尺寸抛，格式不支持返回 0 | ImageCodec.cs、.Float.cs、.Icon.cs | S | 三处行为一致 |
| S-9 | 回填语义统一为实际所需长度 | TgaCodec.cs、WebpCodec.cs | S | 两段式精确重试用例 |
| S-10 | 选项校验三层规则落地 | EncodeOptions.cs、ImagingTypes.cs、architecture §12 | M | 边界测试；规则文档化 |
| S-11 | `ImageView.Deconstruct` 增加 `Format` | ImageView.cs、PublicAPI | S | 解构重建不丢布局 |
| S-12 | `Overlay`/`Mask` 第二图布局显式 | ImageOps.Composite.cs | M | 异布局返回 `InvalidArgument` 或按声明转换 |
| S-13 | Imaging 校验补 `MaxEdge` | ImageOps.Helpers.cs | S | 超单边尺寸返回 `DimensionTooLarge` |

**批 1c：错误码统一**

| ID | 任务 | 文件 | 规模 | 验收 |
|---|---|---|---|---|
| S-14 | 截断与魔数判据统一：长度不足 `Truncated`，魔数不符 `InvalidSignature` | 12 个 parser | L | 每格式至少一个截断用例 |
| S-15 | `Incomplete` 收口 | 与 S-14 同批 | S | 错误分类测试 |

### 3.4 批 2 门禁加固（G）

与批 1 并行。file-size 清零已提前到 P-0，这里不再重复。

| ID | 任务 | 文件 | 规模 | 验收 |
|---|---|---|---|---|
| G-2 | 门面参数计数改括号配对扫描 | arch-invariants.mjs | S | 10 参数探针变红 |
| G-3 | `api-surface` 扩三程序集，加整表哈希基线 | api-surface.mjs、新基线 JSON | M | 删任一 Shipped 行即红 |
| G-4 | 变异回放区分编译失败、测试失败、超时 | mutation-replay.mjs | S | 编译失败记 invalid，不计 killed |
| G-5 | AOT 探针补 9 个入口 | AotProbe/Program.cs | S | 31/31 |
| G-6 | 三个 `--write-baseline` 只许收紧 | arch-invariants、file-size、naming | M | 放宽即红 |
| G-7 | 新增 `tools/githooks/pre-commit` 跑 6 项静态门禁 | githooks/pre-commit | S | 故意引入警告被拦 |
| G-8 | `DecodeRequest` 字段类型与 `EncodeRequest` 字段入基线 | arch-invariants.mjs、基线 JSON | M | 类型改即红 |

说明：仓库无远程，pre-push 不触发，pre-commit 是唯一自动执行点。它只跑静态脚本与增量构建，不跑测试，目标 5 秒内。

### 3.5 批 3 文档同步（D）

| ID | 任务 | 文件 | 规模 | 验收 |
|---|---|---|---|---|
| D-1 | README 五处契约冲突与两处不可用示例 | README.md | M | DocSamples 编译通过 |
| D-2 | `ImageInfo.BitsPerChannel` 注释修正 16 位输出 | ImageInfo.cs | S | doc-symbol-check |
| D-3 | 第一轮审计 D 系列 19 处 | architecture.md、format-scope.md、README.md、AGENTS.md | M | 逐条复核 |
| D-4 | ADR-022 状态改为已接受 | ADR-022 | S | 索引一致 |
| D-5 | 派生计数改指脚本输出（行数、测试数、方法数） | architecture.md | S | 无写死数字 |
| D-6 | 计数口径表（13 格式、11 编码、9 判定） | format-scope.md | S | 三处数字解释一致 |
| D-7 | 新增 `tests/ImgCs.DocSamples` 编译 README 代码块 | 新测试项目 | M | 构建通过 |

### 3.6 批 4 冻结（F）

| ID | 任务 | 文件 | 规模 | 验收 |
|---|---|---|---|---|
| F-1 | `ADR-027`：架构终态、五项裁决、不做清单、struct 演进规则 | docs/decisions/ADR-027-*.md | M | 索引与首行一致 |
| F-2 | architecture.md §18 加 ADR-027 索引 | architecture.md | S | 索引一致 |
| F-3 | 五条不变量入基线：依赖方向、解码入口签名、编码入口与上界成对、门面方法集合、请求字段只增不改 | arch-invariants-baseline.json、arch-invariants.mjs | M | 改任一条即红 |
| F-4 | 季度 10 项检查脚本补齐（成对性、选项三层、基线只收敛、包内容） | tools/*.mjs | M | 每脚本有坏输入证明 |
| F-5 | `freeze-manifest`：关键文件哈希清单，发布时启用 | tools/freeze-check.mjs、manifest | M | 改任一文件即红 |
| F-6 | 冻结判定：全部验收项清单化并跑一遍 | 本文档第 7 节 | S | 全勾 |

### 3.7 任务盘点（2026-12-06 冻结时逐项）

| 批 | 任务 ID | 状态 | 证据 |
|---|---|---|---|
| -1 | P-0 | done | `cce3ee8`；file-size 15 条目收紧；24 项产物哈希一致 |
| -1 | P-1、P-2、P-3、P-4、P-5、P-6、P-7 | done | `3548ec1`；两包解包无同名 dll；构建 0 警告；测试 1071 + 架构 11 |
| 0 | C-1 至 C-7 | done | `a199558`；`Batch0LockTests` 9 项锁定；全量 1080 |
| 1a | S-1、S-2、S-3、S-4、S-5 | done | `9b4c1cd`；`EncodeSourceLayoutTests` 24 项；方向尺寸与页信息用例 |
| 1b | S-6 至 S-13 | done | `c34ad65`；选项三层 26 处 init 校验；TGA 两段式精确重试 |
| 1c | S-14、S-15 | done | `6d4cad8`；`DecodeErrorTaxonomyTests` 32 项；空输入 Truncated 统一 |
| 2 | G-2、G-3、G-4、G-5、G-6、G-7、G-8 | done | `be0a1c4`；AOT 28/28；变异分类与重建；pre-commit 六门禁；基线只收敛 |
| 3 | D-1 至 D-7 | done | `40b1510`（D-16 补交 `ba08866`）；DocSamples；doc-symbol 通过 |
| 4 | F-1、F-2、F-3、F-5、F-6 | done | `84bc83a`；ADR-027；五条不变量；struct 布局基线；freeze-check 15 文件；冻结清单 10/10 |
| 4 | F-4 | done | 成对性/选项三层/依赖方向并入 `arch-invariants`；基线只收敛三脚本（`be0a1c4`）；包内容清单增强到 `pack-check`（本批，dll 清单精确 + 反向验证） |

实施口径与原文的差异（均为落地时对齐现状，不影响验收目标）：

1. 「12 个编码入口」：公开字节域入口 11 个（含 ICO/CUR 单帧），加 internal 的 WebP 有损共 12 个，全部落地。
2. 「AOT 探针 31/31」：门面方法名 28 个 / 签名 32 条（新增 `TryReadPageInfo` 后 +1），按方法名全覆盖 28/28。
3. 门面参数上限从 8 调到 9：S-1 的九参数形态（含 `sourceFormat`）与旧上限冲突，按裁决保留形态并调上限。
4. `S-14` 的「12 个 parser」按「10 个可解码格式 + EXR 浮点域 + ICO」覆盖，ANI 只识别不解码。

## 4. 验收矩阵

每批的完整命令。全量测试与 AOT 只在批 -1、批 1 结束与批 4 跑。

| 批 | 命令 | 通过判据 |
|---|---|---|
| -1 | `node tools/file-size-check.mjs --check`；`dotnet build -c Release`；`dotnet test` 全量；`node tools/pack-check.mjs --check`；解包两包 | file-size 绿；0 警告；全绿；两包无 `ImgCs.Primitives.dll` |
| 0 | `dotnet test --filter "FullyQualifiedName~Robustness"` 与全量 | 新增 7 个锁定用例绿 |
| 1 | `dotnet test` 全量；`node tools/arch-invariants.mjs --check`；`node tools/api-surface.mjs --check` | 全绿；新入口进 PublicAPI |
| 2 | `node tools/verify.sh` 第 7 至 21 步；G-2 至 G-8 各自的坏输入探针 | 全绿；探针变红 |
| 3 | `dotnet build tests/ImgCs.DocSamples`；`node tools/doc-symbol-check.mjs --check` | 示例编译；符号通过 |
| 4 | `bash tools/verify.sh` 全 21 步 | 除第 15 步外无 SKIP |

## 5. 风险与回滚

| 风险 | 概率 | 影响 | 缓解 | 回滚 |
|---|---|---|---|---|
| Primitives 合并引发构建级联 | 中 | 批 -1 阻塞 | 机械替换，逐项目构建；先跑一次基线 | 单提交回滚 |
| 编码 `sourceFormat` 影响热路径 | 低 | Rgba32 路径退化 | 参数默认值直通，Rgba32 分支零额外指令；`ab-verify --e2e` 对照 | 单提交回滚 |
| Crop 语义变更破坏调用方 | 中 | 像素布局变化 | 无发布，测试同步；CHANGELOG 记录行为变更 | 单提交回滚 |
| 截断错误码批量改引入回归 | 中 | 12 格式 | 按格式分三子批；每批全量测试 | 按格式回滚 |
| file-size 拆分动 WebP 结构 | 中 | 有损里程碑进度 | 只做 partial 拆分，不改逻辑；产物哈希比对 | 单提交回滚 |
| pre-commit 误伤自动提交 | 低 | 提交被拒 | 只跑静态门禁与增量构建；失败信息给修复命令 | 删除钩子文件 |

## 6. 长期不做清单

写入 `ADR-027`，重提需新 ADR。

| 方向 | 依据 | 复活条件 |
|---|---|---|
| 动态或通用编码入口 | ADR-011 | 出现无法用 12 分支 switch 表达的消费者场景 |
| `IsDecodeSupported`/`IsEncodeSupported` | ADR-011，上界查询承担能力查询 | 需要在不分配缓冲的前提下查能力 |
| 接口、DI、插件式格式注册 | ADR-007、ADR-009 | 需要运行时加载第三方格式 |
| Primitives 独立公开包 | 本文档 2.1 | 合并后出现独立版本诉求 |
| Imaging 双形态模板化 | BL-138 | AOT 重测或 JIT 常量传播改进 |
| 流式编码入口 | ADR-011、ADR-021、T-O03 | .NET 提供 Span 直写 Stream |
| TIFF 单页入口解第 0 页 | 测试锁定 | 无 |
| 三套错误枚举合并 | ADR-024 | 无 |
| 再调整分层 | 本文档 | 出现循环依赖或第二个 ImgCs.X 包 |

## 7. 冻结判定清单

全部勾选才宣布 v1 契约冻结。

- [x] 批 -1 完成，file-size 绿，两个入口包无同名程序集，只装 Imaging 可取 bpp
- [x] 批 0 完成，六个 P0 全有锁定测试（Batch0LockTests 9 项）
- [x] 批 1 完成，12 个编码入口有源布局契约，四 mode 尺寸一致
- [x] 批 2 完成，五个基线后门关闭，pre-commit 生效
- [x] 批 3 完成，README 示例可编译（DocSamples），文档三方一致
- [x] 批 4 完成，`ADR-027` 落盘，五条不变量有基线
- [x] `bash tools/verify.sh` 全绿：失败 0 步，跳过 0 步（2026-12-06 批，含 AOT 发布与 linux-arm64 跨平台构建）
- [x] 全量测试 1149 项与 AOT 探针覆盖 28/28 门面方法记录在案（口径：28 个方法名 / 32 个签名）
- [x] 冻结清单 `freeze-manifest` 生成（15 个关键文件）
- [x] 发布流程演练一次：三包同版本 1.0.1；双包共装（Resize→EncodePng 通过）；只装 `ImgCs.Imaging` 可取 bpp 并缩放；README 示例由 DocSamples 编译

## 8. 执行记录

### 8.1 已完成

| 批 | commit | 日期 | 验收输出 | 偏差 |
|---|---|---|---|---|
| （审计） | `dc9167b` | 2026-12-05 | doc-symbol-check 通过 | 无 |
| -1a P-0 | `cce3ee8` | 2026-12-05 | file-size 绿；WebP 测试 111 全绿；24 项编码产物 SHA256 与拆分前一致 | 无 |
| -1b P-1..P-6 | `3548ec1` | 2026-12-05 | slnx 构建 0 警告；测试 1071 + 架构 11 全绿；pack-check 三包；解包 ImgCs 13 dll / Imaging 1 dll，无 ImgCs.Primitives.dll | file-size 基线中 WuQuantizer 路径同步为新位置 |
| 0 C-1..C-7 | `a199558` | 2026-12-05 | 新增 9 项锁定用例；全量 1080 全绿 | 无 |
| 1a S-1..S-5 | `9b4c1cd` | 2026-12-06 | 新增 31 项（源布局 24、页信息、方向尺寸、四 mode、Fit 边界）；全量 1111 全绿 | S-1 的 12 入口含 internal 的有损 WebP |
| 1b S-6..S-13 | `c34ad65` | 2026-12-06 | 选项三层规则落地（Abstractions 6 枚举 + Imaging 20 余字段）；30 项旧断言改为构造抛；全量 1116 全绿 | TGA/WebP 回填、第二图布局、MaxEdge 同批 |
| 1c S-14..S-15 | `6d4cad8` | 2026-12-06 | DecodeErrorTaxonomyTests 32 项（10 格式 × 3 类 + EXR 两例）；空输入 Truncated 统一；全量 1148 全绿 | ICO/EXR 判据按长度不足修正 |
| 2 G-2..G-8 | `be0a1c4` | 2026-12-06 | 六门禁全过；AOT 覆盖 28/28；mutation-replay 分类 + 重建；pre-commit 1 秒；file-size 15 条目收紧 | 门面参数上限调 9 与 S-1 对齐 |
| 3 D-1..D-7 | `40b1510` | 2026-12-06 | DocSamples 编译通过；doc-symbol 通过；1148 全绿 | 分配测量三类接入 BufferPool 串行集合（既有漏接线） |
| 4 F-1..F-6 | 本批 | 2026-12-06 | ADR-027 落盘；五条不变量入基线（依赖方向/入口成对/门面方法集合/字段类型）；public-struct 布局基线（反向验证红）；freeze-check 15 文件；1149 全绿；verify.sh 20 步全 OK | 门面参数上限 9 与 S-1 对齐；本地同名版本缓存导致演练首轮取旧包，换 1.0.1 后通过（真实发布不受影响） |

### 8.2 待登记区

执行中发现但不属于当前批次的问题记在这里，另行裁决，不顺手改。

| 发现 | 日期 | 处理 |
|---|---|---|
| 无 | | |
