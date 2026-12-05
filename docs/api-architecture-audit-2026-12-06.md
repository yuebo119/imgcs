# API 与架构终局审计（2026-12-06，第三轮）

> 定位：v1 冻结（ADR-027）之后的终局复核。目标是确认冻结形态自洽、找出冻结规则与代码结构之间的残留缝隙，并把「以后不再大改架构与 API」的前置条件写清楚。
> 与前两轮的关系：`docs/api-architecture-audit-2026-12-05.md` 的两轮审计与 `docs/api-architecture-plan-2026-12-05.md` 的 34 项任务已全部执行完毕（批 -1 至批 4）。本文只记本轮新发现，不重复已关闭项。
> 证据等级：`[事实]` 源码或脚本可直接证明；`[推断]` 需实测或外部确认；`[裁决]` 需项目负责人决定。
> 行号锚点：HEAD `3e3d773`。符号名优先，行号漂移时按符号定位。
> 审计日实测：五个静态门禁（arch-invariants、api-surface、error-model、capability-matrix、file-size）全部通过；公开面为门面 28 个方法名（32 条签名）、Imaging 28 个入口，三程序集契约文件逐条核对。

## 0. 结论

| 维度 | 判定 | 依据 |
|---|---|---|
| 架构是否需要重构 | 不需要，已达终态 | 四层单向依赖由 12 条架构测试与 `arch-invariants` 双重强制；11 个 codec 零互引；请求模型单一；未发现循环依赖、上帝类、分裂的请求模型 |
| API 是否需要重新设计 | 不需要，面已收敛 | 入口矩阵按「能力 × 形态」自洽；强类型编码入口、两段式上界、`readonly struct` 选项、三套错误枚举同数值均有 ADR 依据 |
| 冲突 | 1 处（A-1）：上界入口第三语义 | 同一上界家族内「非法尺寸抛」与「返回 0」并存 |
| 重复 | 无架构级重复；3 处跨层同构（C-1 至 C-3），其中 2 处为分层或性能的必要代价 | 见第 5 节 |
| 冗余 | 1 处公开冗余（A-4） | `ImageView` 两个 `Deconstruct` 重载语义不同 |
| 冻结规则与代码的缝隙 | 3 处（A-2、A-3、B-3） | 冻结规则允许次版本新增枚举值，而代码有三处会静默漏处理或双轨判断 |
| 是否阻塞发布 | 5 项（A-1 至 A-5）建议在首次发布前收口 | 发布后改动签名需主版本；现在改动零成本 |
| 长期审计 | 三层方案可执行 | 见第 7 节 |

一句话判断：**架构与 API 的设计不需要再动，需要先把 5 处「形态不一致」收口，再把 3 处「冻结规则与代码结构的缝隙」补上；此后按版本规则演进即可，不存在需要二次重构的结构性理由。**

## 1. 审计范围与方法

| 项 | 内容 |
|---|---|
| 代码 | `src/` 14 个项目 285 个文件；三个公开程序集的 `PublicAPI.Shipped/Unshipped` 逐条核对 |
| 文档 | `architecture.md` 全 18 节、ADR-027 全文、前两轮审计与计划、`requirements.md` 分发约束相关节 |
| 门禁 | `arch-invariants.mjs` 全文、`api-surface.mjs` 全文、`freeze-check.mjs`、`pack-check.mjs`、`verify.sh` 步骤表、`src/Directory.Build.props` |
| 方法 | 入口逐条推演（每方法追到实现与错误分支）、能力位反查（每个位找消费者）、重复实现比对（同数学结构在几处）、门禁反查（能否被绕过、能否抓到自己）、冻结规则对照（ADR-027 允许的变更是否都有代码与门禁承接） |
| 独立盘点 | Imaging 层 18 个文件与 30 个入口的结构、校验与布局契约由只读子代理全量盘点，主审计逐条抽验 |

## 2. 架构终态复核

### 2.1 分层是真实的且可机械验证

```
ImgCs → Codecs.* → Core → Abstractions
ImgCs.Imaging → Abstractions
```

- 依赖方向由 `DependencyDirectionTests`（12 条）与 `arch-invariants.mjs` 的 csproj 扫描双重强制 [事实]。
- `Core` 与 11 个 `Codecs.*` 的 `PublicAPI.Shipped` 为空，内部实现不外泄 [事实]。
- `ImgCs.Abstractions` 是依赖叶子，`ImgCs.Primitives.*` 命名空间的原语全部 internal，经 IVT 开放，两入口包不再各带一份同名 dll [事实]。
- `ImgCs.Imaging` 只依赖 Abstractions，独立安装可用（`PixelFormatExtensions.GetBytesPerPixel` 是唯一公开增量）[事实]。

### 2.2 请求模型与门面流水线

`DecodeRequest` 单一结构承载三种模式（InfoOnly / DecodeInto / DecodeAllocate）与两种输出域（Bytes8 / Float32），`EncodeRequest<TConfig>` 承载强类型选项；门面固定四步（Detect → Check → Dispatch → Post），后处理只在 `FacadePost` 一处实现 [事实]。这套模型经两轮审计与冻结加固，未发现需要引入第三态或平行入口的场景。

### 2.3 能力模型

`CodecCapabilityTable` 按 `ImageFormat` 整数索引，14 行（13 个格式加 Unknown 占位），能力位与文档矩阵由 `capability-matrix.mjs` 机械对齐 [事实]。门面在解析前用能力位拒绝不支持的能力，零解析成本 [事实]。

本轮唯一发现的偏差：`Orientation` 与 `Scale` 两个位没有门面消费者，门面用 `Format == ImageFormat.Jpeg` 硬编码判断（见 B-3）。其余位均有真实读者。

### 2.4 内核治理与验证体系

内核文件头两行登记（`kernel:` / `falsified:`）由 `kernel-index.mjs` 校验；`verify.sh` 的 20 个编号步骤覆盖构建、测试、AOT、EPSL、bench、名称、内核、诊断、公开面、能力矩阵、文件规模、命名、架构不变量、跨平台、文档符号、包面、变异回放、判定批有效性、错误模型、冻结清单 [事实]。验证体系本身是完整闭环，本轮的关注点只在「门禁能否抓到冻结规则允许的变更」。

## 3. API 面复核

### 3.1 入口矩阵（当前形态）

| 能力 | Allocate | Into | 上界 | 备注 |
|---|---|---|---|---|
| byte 域解码 | `TryDecode` | `TryDecodeInto` | 无 | 解码需要 allocate，调用方不知道尺寸 |
| float 域解码 | `TryDecodeFloat` | `TryDecodeFloatInto` | 无 | 同上 |
| 区域解码 | 无 | `TryDecodeRegion` | 无 | PNG 全宽条带走行窗口，其余整图裁剪 |
| 分页解码 | 无 | `TryDecodePage` | 无 | 按页解码，异尺寸页由 `TryReadPageInfo` 支撑 |
| 流解码 | `TryDecodeStream` | 无 | 无 | 读满整份输入后走 span 路径 |
| 动画 | 经 `ICollection` | 同左 | 无 | 每帧整画布合成 |
| byte 域编码 | 无 | 11 个强类型入口 | `GetMaxEncodedSize` | 九参数形态，含 `sourceFormat` |
| float 域编码 | 无 | `TryEncodeFloat` 双重载 | `GetMaxEncodedSizeFloat` | 目标格式由选项类型判别 |
| 图标多尺寸 | 无 | `TryEncodeIco/Cur(frames)` | `GetMaxEncodedSize(frames,format)` | 每帧一个 PNG 条目 |

矩阵自洽：解码侧 allocate 与 Into 成对（除流与按页），编码侧两段式，上界入口覆盖全部分支。不对称均有 ADR 依据。

### 3.2 设计正确且不建议动的部分

1. 错误语义二分：可恢复失败返回 `bool` 加错误码，编程错误抛异常；三套错误枚举通用概念同数值（ADR-024）。
2. 选项 `readonly struct` 加 `init` 校验，零分配；三层校验规则（单字段值域 init 抛、跨字段入口返回、枚举未定义值 init 抛）在编码选项与 Imaging 选项上已落地。
3. `ImageView` 统一 28 个 `ImageOps` 入口中的 26 个（两个复合入口的例外见 A-5），布局从视图取。
4. 12 项逐像素滤镜双形态、几何 8 入口只收 Rgba32/Bgra32、逐像素 17 入口支持 5 种 8 位布局、`Quantize` 只收 Rgba32，布局契约逐类清晰且有测试。
5. 能力表前置拒绝、静态 switch 分派、热路径无接口分派，与 AOT-first 一致。

### 3.3 形态一致性清单（本轮逐项核对）

| 维度 | 结论 |
|---|---|
| 命名：`Try` 前缀 + `*Into` + `*Float` | 一致；`TryEncodeIco/Cur` 单帧与多帧靠参数类型区分，编译器可辨 |
| 参数顺序：输入 → 尺寸 → 选项 → 输出 → out | 一致；唯一例外是 `TryEncodeFloat`（无 `sourceFormat`，浮点源布局固定） |
| 输入类型：Span vs Memory | 不一致点：`TryReadMetadata` 用 Memory（返回切片引用输入，必要），`TryEnumerateFrames` 用 Memory（内部只 `.Span`，帧像素新分配，无所有权依据，见 B-4） |
| 选项模型：默认值非零用 nullable backing，默认值为零用普通字段 | 内部规则清晰但未成文（见 B-10） |
| 第二图布局：参数位 vs 选项位 | 不一致（A-5） |
| 错误码回填：实际所需长度 | 解码侧单一守卫，编码侧 11 格式手写（B-5），语义已由 ADR-027 §2.1 统一 |

## 4. 本轮发现（A 级：发布前收口）

### A-1 上界入口的第三语义：ICO/CUR 超尺寸返回 0

[事实] `GetMaxEncodedSize(width, height, ImageFormat.Ico)` 对 257×257 返回 0：

- `ImageCodec.cs` 的通用上界入口先做 `ImageSizeLimits.IsValid`（257 在 65535 以内，通过），再走 switch。
- `ImageCodec.Icon.cs` 的 `GetMaxIconEncodedSize` 对 `width is < 1 or > MaxIconEdge` 返回 0，`MaxIconEdge = 256`。
- 同族的 `GetMaxEncodedSize(ReadOnlySpan<IconFrame>, format)` 对非法帧尺寸抛 `ArgumentOutOfRangeException`（已有测试锁定）。

于是同一个 API 家族出现三种行为：尺寸超过库上限抛；尺寸超过格式上限返回 0；多帧路径对格式上限抛。0 的契约是「该格式没有编码方向」，ICO 有编码方向，0 在此是错误答案。调用方拿到 0 会误判格式不支持，而 `TryEncodeIco` 对同一输入返回 `InvalidArgument`。

**修复**：`GetMaxIconEncodedSize` 的超限分支改为抛 `ArgumentOutOfRangeException`（与 `ImageSizeLimits` 检查同形），保留「格式无编码方向返回 0」单语义。补两条测试：单图 257 抛、单图 256 正常。

### A-2 页查询入口不受约束类选项管辖

[事实] `TryReadPageCount` 明确注释「不收 DecodeOptions」，`TryReadPageInfo` 内部用 `DecodeOptions.Default` 构造请求。后果：

- `MaxInputBytes` 对这两个入口不生效。调用方设了 1 MB 上限，仍可把 2 GB TIFF 交给页查询（`TiffParser.TryWalkIfdChain` 自带 `MaxPageCount = 65536` 与环检测，DoS 面有限，但契约被绕过）。
- `MaxEdge` / `MaxPixels` 对 `TryReadPageInfo` 不生效。`TryReadInfo` 对超大页返回 `DimensionTooLarge`，`TryReadPageInfo` 返回成功并给出巨大尺寸。同一语义的两个读头入口给出相反结论。

这违反 `architecture.md` §8.2「约束类选项必须生效，所有入口一致」。

**修复**：两入口追加 `in DecodeOptions options = default`（放在 out 参数之后），`TryReadPageCount` 增加 `options.IsInputLengthValid`，`TryReadPageInfo` 把 options 传入 `DecodeRequest`。补两条测试：收紧上限后两入口被拒。按 ADR-027 §4 这属签名变更，发布前零成本。

### A-3 布局转换 switch 缺 default，次版本新增枚举值会静默不写

[事实] `FacadePost.ConvertLayout` 的 switch 覆盖 8 个 `PixelFormat` 值，没有 default 分支，循环体结束后直接 `error = None; return true`。

ADR-027 §4 允许「新增枚举值」走次版本。若将来新增第 9 个 `PixelFormat` 值而漏改此处，`PixelFormatInfo.BytesPerPixel` 返回非零（新值必须登记），`ConvertLayout` 通过容量校验，然后一个像素都不写，返回成功。这是冻结规则允许的变更与代码结构之间的真实缝隙，不是假想场景。

**修复**：switch 加 default 返回 `UnsupportedFeature`（或抛 `InvalidOperationException` 并注明不变量）。推荐返回 `UnsupportedFeature`，与未定义值在入口的既有行为同形。补一条测试：临时用未登记的布局值走 `TryDecodeInto` 断言 `UnsupportedFeature`。

### A-4 `ImageView.Deconstruct` 两个重载，旧版丢 Format

[事实] 4 出参重载（`ImageView.cs`）不返回 `Format`，5 出参重载（S-11 新增）返回。两个都是 public。消费者用 4 出参解构再重建视图，会静默退回 Rgba32 语义，正是 S-11 要消除的陷阱。4 出参版本的实际用途只有内部代码的 `var (s, w, h, stride) = image`。

**修复**：4 出参重载改 `internal`，公开面只留 5 出参。内部调用点改为 4 出参（internal 仍可用）或加 discard。同步更新 `PublicAPI` 与 `api-surface` 基线。

### A-5 `Overlay`/`Mask` 的第二图形态与全库不一致

[事实] 两个入口的第二图是「裸 span + 独立 stride 参数」，布局放在选项的空字段（`OverlayOptions.OverlayFormat`、`MaskOptions.MaskFormat`，均为 `PixelFormat?`，null 表示继承源布局）。全库其它 28 个 Imaging 入口统一用 `ImageView` 承载「像素 + 尺寸 + 步长 + 布局」，只有这两个例外。

这是 S-12 在不破坏签名的前提下做的补丁形态：为了让第二图布局可声明，选择了在选项里加字段。代价是三种形态混用（参数位、选项位、视图），且两个 nullable 字段的语义（null = 继承）与 `ImageView.Format`（非空，默认 Rgba32）不同。

**修复**：`Overlay` / `Mask` 第二图改收 `in ImageView`，删除 `OverlayFormat` / `MaskFormat` 两个 Unshipped 字段。语义变为「第二图独立声明布局，默认 Rgba32」，比「继承源布局」更可预测。产物行为对同布局输入不变，测试补异布局用例。这是签名变更，发布前零成本。

## 5. 本轮发现（B 级：发布前或首个补丁收口）

| ID | 问题 | 级别 | 处理 |
|---|---|---|---|
| B-1 | `DecodeOptions.PixelFormat` 的未定义枚举值不在 init 抛，与 `architecture.md` §12 第 3 层规则冲突。但行为本身是对的（未定义值在入口返回 `UnsupportedFeature`，对旧库遇到新枚举值更友好），编码选项则统一在 init 抛 | P2 | 在 §12 登记例外：「`PixelFormat` 未定义值走入口返回 UnsupportedFeature，不抛，理由是新值前向兼容」 |
| B-2 | `arch-invariants` 的选项校验检查是文件级（文件含 `init` 且含任一校验标记即通过），且文件列表不含 `DecodeOptions.cs`。`PixelFormat` 的缺校验因此无人发现 | P2 | 改为按 init 属性块扫描（每个属性至少一个 `OptionGuard`/`OptionRange`/显式 throw，或有白名单例外），并把 `DecodeOptions.cs`、`EncodeOptions.cs` 之外的选项文件全部纳入 |
| B-3 | `Orientation` 与 `Scale` 能力位无门面消费者（全库仅能力表定义处出现），`FacadePost.ApplyOrientation`/`ApplyOrientationInto`/`ResolveOutputInfo` 用 `info.Format == ImageFormat.Jpeg` 硬编码。将来次版本给其它格式声明 Orientation 时，能力位与行为会脱节 | P2 | 门面改用 `CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Orientation)` 判定；顺带修 P1-5 遗留（ApplyOrientation=true 但格式无 Orientation 能力时仍走整图中转）。`Scale` 位同理，由 `JpegCodec` 内部按位判断或保留为文档位并在表中注明 |
| B-4 | `TryEnumerateFrames` 与三个 `FrameReader` 收 `ReadOnlyMemory<byte>`，内部只用 `.Span`，帧像素是新分配（`canvas.AsMemory().ToArray()`），Memory 无所有权依据；与其它解码入口的 Span 形态不一致 | P3 | 改 `ReadOnlySpan<byte>`（签名变更，发布前） |
| B-5 | 编码侧目标容量校验是 11 个格式共 23 处手写 `DestinationTooSmall`（入口级约 12 处，其余为熵编码器内的流内边界检查），解码侧统一 `DestinationGuard`。违反架构 §1 第 8 条「一次校验，一处实现」 | P3 | 新增 `EncodeDestinationGuard`（判超限 + 回填实际所需），入口级 11 处替换；流内边界检查保留并注明理由；门禁加「入口层不得直接写 `EncodeError.DestinationTooSmall`」 |
| B-6 | `ImageOps.Helpers.Ensure` 对源缓冲不足返回 `DestinationTooSmall`（源不足应 `InvalidArgument`，与编码侧 `SourceGuard` 一致） | P3 | 拆源/目标两条判据 |
| B-7 | `TryDecode` 对多页 TIFF 拒绝、对 GIF/APNG/WebP 解首帧的差异未在 XML 注释说明（A-11 遗留） | P3 | 注释一行 |
| B-8 | `ImgCs.csproj` 注释仍写「Core、Primitives 与 11 个 codec」，Primitives 已删除 | P3 | 改注释 |
| B-9 | `Filters.Luma` 与 `Compositing.Luma` 两份 BT.601 实现 | P3 | 合并到 `Filters.Helpers` |
| B-10 | 选项 struct 的默认值实现有两种形态（非零默认用 nullable backing，零默认用普通字段），没有成文规则 | P3 | 在 `architecture.md` §12 加一行 |

## 6. 结构重复判定（C 级：登记，不在发布前做）

| ID | 重复 | 判定 |
|---|---|---|
| C-1 | D4 变换群（8 个元素）在三处各实现一份：`OrientationTransform.Apply`（EXIF 2..8，内部原语，JPEG 解码热路径）、`ImageOps.Transform`（0/90/180/270 × 翻转）、`Rotator` 的 90 度快速路径 | 真实同构。不合并的理由：三处契约不同（前者声称原地安全但无调用方需要，后者读写分离），且前者已按方向做过行内优化（T-F20）；合并需统一契约并保留 8 条优化路径，回归风险大于可维护性收益。**登记为 1.x 内部重构候选**，触发条件：JPEG 方向重排需要改算法时一并做 |
| C-2 | `QuantizedImage`（Abstractions internal）与 `QuantizeResult`（Imaging public）字段同构，逐字段转存 | 分层必要代价。`WuQuantizer` 在 Abstractions，公开结果类型在 Imaging，Abstractions 不能引用 Imaging。不建议动 |
| C-3 | `Filters.Luma` 与 `Compositing.Luma` | 同程序集内重复，合并成本低，归入 B-9 |

## 7. 复核确认不再重开（D 级）

以下项本轮重新评估后维持既有裁决，重提需新 ADR：

| 项 | 维持依据 |
|---|---|
| 三套错误枚举不合并 | ADR-024；数值统一已解决跨层映射 |
| 静态门面 + 硬编码 switch | ADR-007/022；门面每图一次调用，函数指针收益可忽略 |
| `GetBytesPerPixel` 双入口（门面转发 + 扩展方法） | ADR-025 §5 保留入口，ADR-027 裁决 1 确定实现归属；冗余仅一行转发 |
| Imaging 双形态不模板化 | BL-138 实测；泛型特化与运行时布局同速且均慢于手写快路径 |
| 编码入口九参数 | ADR-027 §7 既定形态，参数再增走主版本 |
| `TryEncodeIco` 单帧无选项 | ICO 单帧无参数，加空选项违反 YAGNI；将来若支持 DIB 条目按主版本加 |
| `TryEncodeFloat` 双重载按选项类型分派 | ADR-021；强类型目标格式，AOT 友好 |
| `TryDecodeStream` 无 Into 变体 | 流入口语义是「先读满」，Into 无意义 |
| TIFF 单页入口拒绝多页 | 测试锁定；静默取首帧比拒绝更坏 |
| `AnimationFrame` 源区域字段保留 | 三个帧读取器都产出，未来增量合成需要；保留并把注释从「供诊断用」改为「源区域，供增量合成与诊断」 |
| `ImageInfo.Rgba8ByteCount` 保留 | 上轮已承诺，调用方两段式分配需要 |
| Core 的 JPEG 熵类型（已知妥协） | 跨程序集内联在 JIT 下不生效，迁回会变慢（BL-42）；复活条件 AOT 重测 |

## 8. 优化方案

### 8.1 批次与顺序

| 批 | 内容 | 依赖 | 规模 | 验收 |
|---|---|---|---|---|
| 批 A（发布阻塞） | A-1 上界语义、A-2 页入口 options、A-3 ConvertLayout default、A-4 Deconstruct 收窄、A-5 第二图 ImageView | 无 | S + M | 各自锁定测试；全量测试绿；三个 API 基线同步重生成 |
| 批 B（发布阻塞，文档与门禁） | B-1 例外登记、B-2 选项逐属性门禁、B-3 能力位接通、B-7、B-8、B-10 | 批 A | S + M | 门禁用坏输入探针证明会红；架构文档与代码一致 |
| 批 C（1.x 补丁） | B-4 帧枚举 Span、B-5 编码目标守卫、B-6 源目标判据拆分、B-9 Luma 合并 | 批 B | M | 产物逐字节一致；全量测试绿 |
| 批 D（观察） | C-1 D4 变换收敛 | 触发条件 | M | 产物逐字节一致；JPEG 方向路径 A/B 不退化 |

规则：

1. 批 A 内每项单独提交，可独立回滚；每项先写锁定测试再改实现。
2. 批 A 完成后重生成五个基线（`api-surface`、`arch-invariants`、`public-struct`、`freeze-manifest`、`file-size`），提交信息带 `api-baseline:`。
3. 批 A 与批 B 完成后跑 `bash tools/verify.sh`，失败 0 步、跳过 0 步。
4. 批 C 不动公开面，只动内部；每格式一个提交。
5. 批 D 不在发布前做。

### 8.2 逐项验收判据

| ID | 锁定测试 |
|---|---|
| A-1 | `GetMaxEncodedSize(257,257,Ico)` 抛；`GetMaxEncodedSize(256,256,Ico)` 返回正数；`GetMaxEncodedSize(1,1,ImageFormat.Ani) == 0` 保持 |
| A-2 | `TryReadPageCount` 与 `TryReadPageInfo` 在 `MaxInputBytes` 收紧时返回 `DimensionTooLarge`；`TryReadPageInfo` 在 `MaxEdge` 收紧时返回 `DimensionTooLarge` |
| A-3 | 未登记布局值走 `TryDecodeInto` 返回 `UnsupportedFeature`（不静默成功） |
| A-4 | 公开面只剩 5 出参 `Deconstruct`（`PublicAPI` 断言）；内部调用点编译通过 |
| A-5 | 异布局第二图（Bgra32 叠 Rgba32）产物与预转换后同布局逐字节一致；`OverlayFormat`/`MaskFormat` 从公开面消失 |
| B-2 | 删除 `DecodeOptions.MaxEdge` 的 init 校验后门禁变红（坏输入探针） |
| B-3 | 给某格式临时声明 `Orientation` 位后，`ApplyOrientation` 对其生效（探针后撤销）；JPEG 行为不变 |
| B-5 | 删除任一格式的 `DestinationTooSmall` 判据后门禁变红；两段式精确重试用例保持 |

### 8.3 风险与回滚

| 风险 | 缓解 |
|---|---|
| A-5 改签名波及 README 与 DocSamples | 同批更新 README 两处示例，`DocSamples` 编译即验收 |
| A-2 加可选参数改变二进制签名 | 未发布，零成本；同步 API 基线与冻结清单 |
| B-3 接通能力位改变非 JPEG 的 ApplyOrientation 路径 | 输出像素不变（非 JPEG 无 Orientation），只省一次中转；补像素一致性测试 |
| B-5 触及 11 个编码器 | 每个格式单独提交，产物哈希比对 |

## 9. 长期审计方案

### 9.1 三层检查

**提交级**（每次提交，`tools/githooks/pre-commit` + 手动，目标 2 分钟）：

1. `dotnet build ImgCs.slnx -c Release` 零警告（pre-commit 已有增量构建）。
2. `node tools/arch-invariants.mjs --check`（pre-commit 已有）。
3. `node tools/api-surface.mjs --check`（pre-commit 已有）。
4. `node tools/capability-matrix.mjs --check`（pre-commit 已有）。
5. `node tools/error-model-check.mjs --check`（pre-commit 已有）。
6. `dotnet test tests/ImgCs.ArchitectureTests`（手动，改动 csproj 或分层相关时必须）。

**发布级**（每次发布，`bash tools/verify.sh`）：

1. 全 20 步通过，失败 0、跳过 0。AOT 步骤在无 MSVC 环境可 SKIP，但发布机必须 0 SKIP。
2. `node tools/freeze-check.mjs --check`（15 个契约文件哈希）。
3. `node tools/pack-check.mjs --check`（恰好三个入口包，两包无同名 dll，dll 清单精确）。
4. 三包同版本号，双包共装与只装 Imaging 两个探针编译运行。

**季度级**（与 `agents-md-reality-check` 月度报表同批）：

1. 编码入口与上界入口成对（`arch-invariants` 已有，扩展为逐格式对齐 switch）。
2. 解码域与 Into 变体成对（人工对照入口矩阵）。
3. 选项三层一致（B-2 改造后的逐属性扫描）。
4. 能力位消费者检查：每个能力位至少一个行为消费者或显式标注「文档位」（B-3 后新增）。
5. 基线只收敛（三个 `--write-baseline` 的放宽拒绝逻辑已有，季度人工跑一次 diff）。
6. 内核登记一致（`kernel-index --check`）。
7. 文件规模只收敛（`file-size-check`，基线 diff）。
8. 公开面文档三方一致（`doc-symbol-check` + README / format-scope / PublicAPI）。
9. 包面清单（`pack-check`）。
10. 冻结清单（`freeze-check`，发布前启用）。

### 9.2 变更分级（在 ADR-027 §4 之上补充触发条件）

| 变更 | 版本 | 必做动作 |
|---|---|---|
| 新增格式 | 次版本 | `architecture.md` §13 七步；能力表；阈值行；bench 键；README；格式范围矩阵 |
| 新增能力位或像素格式 | 次版本 | 先 ADR；能力表 + `capability-matrix`；`FacadePost` 的 default 保护；`PixelFormatExtensions`；`PixelOps` 转换；入口契约测试 |
| 新增公开方法 | 次版本 | `Unshipped`；`api-surface` 基线；AOT 探针；门面方法集合基线；README |
| 删除或改名公开成员 | 主版本 | 新 ADR；`api-baseline:` 提交；迁移说明 |
| 公开 struct 字段增删 | 主版本 | `public-struct-baseline`；`api-baseline:` 提交 |
| 改分层或请求模型 | 主版本 | 推翻 ADR-027 §1 的新 ADR |

### 9.3 触发式重审条件（不做周期性全面重构）

只有下列条件之一出现才重新审计架构与 API 全表：

1. 出现循环依赖或第二个 `ImgCs.X` 入口包。
2. 消费者报告契约冲突（同一入口两种合理解读）。
3. 需要新增第 14 个格式且它推翻请求模型的一个假设（例如多输出域或流式解码）。
4. .NET 平台提供改变基础形态的能力（Span 直写 Stream、JIT 常量传播改进、AOT 内联策略变化）。
5. 发布后出现主版本变更需求。

未命中上述条件时，季度检查点只做 9.1 的机械核对，不重读全表。

### 9.4 「不再大改」的成立依据

本轮审计覆盖了三层：设计原则与 ADR 依据（是否自洽）、代码结构与契约（是否一致）、门禁与变更规则（能否拦住漂移）。三层的结论分别是：设计自洽、结构一致（收口 A-1 至 A-5 后）、门禁可拦（补上 B-2、B-3 后）。剩余的不一致都是点状形态问题，没有需要重新设计的结构。因此 v1 之后的工作形态是：

- 新格式、新能力：按 9.2 的次版本增量，不动既有面。
- 性能：按 perf 体系（EPSL、阈值表、台账）继续，不触 API。
- 内部结构：B-5、C-1 这类收敛按需做，不影响契约。
- 主版本：只在 9.3 的触发条件下发生。

## 10. 附录：证据索引

| 主题 | 文件与符号 |
|---|---|
| 上界入口 | `ImageCodec.cs` `GetMaxEncodedSize`；`ImageCodec.Icon.cs` `GetMaxIconEncodedSize`、`GetMaxEncodedSize(frames)` |
| 页入口 | `ImageCodec.Pages.cs` `TryReadPageCount`、`TryReadPageInfo`；`TiffParser.MaxPageCount` |
| 布局转换 | `FacadePost.ConvertLayout` |
| 视图 | `ImageView.Deconstruct`（两个重载） |
| 复合入口 | `ImageOps.Composite.cs` `Overlay`、`Mask`；`OverlayOptions`、`MaskOptions` |
| 能力位 | `CodecCapabilityTable.cs`；`FacadePost.cs` `ApplyOrientation`、`ApplyOrientationInto`；`ImageCodec.Region.cs` `ResolveOutputInfo` |
| 选项校验 | `EncodeOptions.cs` `OptionGuard`；`DecodeOptions.cs`；`ImagingFilterTypes.cs` `OptionRange` |
| 帧枚举 | `ImageCodec.Animation.cs`；三个 `*FrameReader.cs` |
| 编码目标校验 | 11 个 Codec 的 `DestinationTooSmall` 分支；对照 `DestinationGuard.cs` |
| Imaging 重复 | `OrientationTransform.cs`；`ImageOps.cs` `Transform`；`Rotator.cs`；`Filters.Helpers.cs` `Luma`；`Compositing.cs` `Luma`；`WuQuantizer.cs` `QuantizedImage` |
| 门禁 | `arch-invariants.mjs`（checkOptionGuards、checkEncodeBoundPairs）；`api-surface.mjs`；`freeze-check.mjs`；`pack-check.mjs`；`verify.sh` |
