# API 与架构审计（2026-12-05）

> 定位：首次发布前的 API 定稿审计。结论用于确定 v1 公开契约与架构冻结基线，之后不再做结构性重构。
> 证据等级：`[事实]` 源码或脚本可直接证明；`[推断]` 需实测或外部确认；`[裁决]` 需项目负责人决定。
> 与历史文档的关系：`docs/design/review-and-optimization-2026-12-02.md` 覆盖交付形态与资源所有权；`docs/optimization-plan-2026-12-04.md` 覆盖正确性与性能。本文件只登记 API 面、架构形态与门禁有效性的发现，不重复前两轮已处置项。WebP 有损编码的产品化另立里程碑，见 `docs/design/webp-lossy-milestone-2026-12-05.md`。
> 行号锚点：HEAD `c7df5a7`。改动前先核对锚点，行号漂移以符号名定位。

## 0. 结论

| 维度 | 判定 | 依据 |
|---|---|---|
| 架构分层 | 合理，已收敛 | 11 个 codec 无互相引用；依赖方向由 12 条架构测试强制；v3 论证自评 6.5 分，结论是不整体推进 |
| API 设计 | 设计正确，面基本完整 | 32 个门面方法覆盖 8 类能力；错误语义、两段式、强类型入口均有 ADR 支撑 |
| 冲突 | 1 处实质冲突 | `TryEncodeWebpLossy` 公开面与 D-07、FR-E-02 矛盾 |
| 缺口 | 1 处 | 只装 `ImgCs.Imaging` 的消费者无法获得 bpp，无法正确调用任何 Into 入口 |
| 重复 | 无结构性重复，有 3 处横切重复值得收口 | 本地 64 MiB 池两份逐字相同、字节序读取器 11 份、帧合成数学三份 |
| 冗余 | 少量低价值面 | `AnimationFrame` 源区域字段、`ImageInfo.Rgba8ByteCount`，均已承诺，保留 |
| 正确性 | 6 项契约违规 | 见 P0，全部有代码级证据 |
| 门禁 | 有效但存在可绕过路径 | 见 G1 至 G5 |
| 是否大改 | 不需要 | 未发现循环依赖、上帝类、请求模型分裂、重复实现 |

关键时机事实：仓库无 git tag、三包无版本号、无发布记录。全部 `PublicAPI.Shipped.txt` 条目是分析器纪律下的自我冻结，尚未成为发布承诺。本次是唯一可零成本修正公开面的窗口。

## 1. 审计范围与方法

| 项 | 内容 |
|---|---|
| 代码 | 17 个项目 33,379 行 `src/`，3 个公开程序集 57 个公开类型，`ImageCodec` 32 个公开方法 |
| 契约 | 三份 `PublicAPI.Shipped.txt` 468 行逐条核对 |
| 文档 | `architecture.md` 全 18 节、`requirements.md`、`format-scope.md`、`compliance.md`、25 个 ADR、README |
| 裁决 | ADR-007/011/017/022/024/025、v3 论证、12-02 评审、12-04 审计、perf-ledger 表 2/3 |
| 门禁 | `verify.sh` 21 个编号步骤、11 个门禁脚本、架构测试、PublicAPI 分析器配置 |
| 方法 | 多源对账（代码与五份文档交叉）、门禁反查（脚本能否被绕过）、敌对视角（新用户、破坏者、维护者、合规审计员） |

## 2. 架构评估

### 2.1 分层是真实的

实际依赖图（`ProjectReference` 核实）：

```
ImgCs (门面) ──> 11 个 Codecs.* ──> Core ──> Primitives ──> Abstractions
                                        └──────────┘
ImgCs.Imaging ──> Primitives ──> Abstractions
```

Codecs 项目额外显式引用 Primitives 与 Abstractions，方向仍单向。`architecture.md:37` 写成严格链式，实际是 DAG，属文档表述偏差。

### 2.2 架构不变量的机械载体

| 不变量 | 载体 | 缺口 |
|---|---|---|
| 依赖方向 | `DependencyDirectionTests`（12 个 `[Fact]`） | 新增 Primitives 或其他 `ImgCs.X` 引用不会被抓 |
| codec 解码入口签名 | `arch-invariants.mjs` 加基线 | 只匹配单行签名；编码入口完全不查 |
| `DecodeRequest` 字段只增不改 | 同上 | 只查字段名，类型/属性/构造器变更不触发 |
| 能力表覆盖 | 同上加 `capability-matrix.mjs --check` | `All8` 在工具内硬编码，源码常量变化不敏感 |
| 公开 API 面 | PublicAPI 分析器加 `TreatWarningsAsErrors` | `ImgCs.Imaging` 的两个契约文件可被删除而静默关闭 |

### 2.3 不需要重构的判断依据

1. v3 论证的结论是「不应作为极致架构整体推进」，组甲已全部落地，组乙两项缺外部输入。
2. 本次未发现结构性缺陷：无循环依赖、无跨格式重复实现、无上帝类、请求模型单一。
3. 剩余问题集中在契约收口、横切基元归属与文档漂移，都是点状问题。

需要澄清一处措辞：能力表是「能力判定」的单一事实源，门面分派仍是静态 switch（`architecture.md` §10 明确保留 switch）。`CodecCapabilityTable.cs` 头部注释写「门面分派…都从它派生」，容易读成「分派由表驱动」。建议改为「能力判定从表派生，分派为静态 switch」。

## 3. API 评估

### 3.1 入口矩阵

| 能力 | Allocate | Into | 上界 |
|---|---|---|---|
| byte 域解码 | `TryDecode` | `TryDecodeInto` | 无 |
| float 域解码 | `TryDecodeFloat` | `TryDecodeFloatInto` | 无 |
| 区域解码 | 无 | `TryDecodeRegion` | 无 |
| 分页解码 | 无 | `TryDecodePage` | 无 |
| 流解码 | `TryDecodeStream` | 无 | 无 |
| 动画 | 经 `ICollection` | 同左 | 无 |
| byte 域编码 | 无 | 12 个强类型入口 | `GetMaxEncodedSize` |
| float 域编码 | 无 | `TryEncodeFloat` 双重载 | `GetMaxEncodedSizeFloat` |
| 图标多尺寸 | 无 | `TryEncodeIco/Cur(frames)` | `GetMaxEncodedSize(frames,format)` |

矩阵自洽：解码需要 allocate（调用方不知道尺寸），编码走两段式。不对称有 ADR-007 依据。

### 3.2 设计正确的地方

1. 错误语义二分：可恢复失败返回 `bool` 加错误码，编程错误抛异常。
2. 三套错误枚举通用概念同数值（ADR-024）。
3. 选项用 `readonly struct` 加 `init` 校验，零分配。
4. `ImageView` 统一 28 个 `ImageOps` 入口，布局契约显式（ADR-023）。
5. 能力表前置拒绝，不支持的能力在解析前返回。

### 3.3 冲突：WebP 有损编码

| 来源 | 陈述 |
|---|---|
| `requirements.md` FR-E-02 | 「WebP 有损编码首版不做（D-07）」 |
| `task-plan.md` T-M5-05 | 「dropped：D-07 裁决首版不做」 |
| ADR-015 第 4 节 | 体积判据未达（1.47 至 2.02 倍），维持 D-07 |
| `ImageCodec.Encode.cs` `TryEncodeWebpLossy` | 完整公开入口 |
| `README.md:157` | 公开宣传 |
| `CodecCapabilityTable.cs` Webp 行 | `EncodeCapability.Lossy` 置位 |

后果：被裁决「不做」的能力进了 Shipped 与能力矩阵。发布后移除属破坏性变更，保留则承诺一个体积不达标的产品能力。

### 3.4 缺口：Imaging 包的 bpp

`ImageCodec.GetBytesPerPixel` 是唯一公开 bpp 查询。`ImgCs.Imaging` 包只依赖 `ImgCs.Abstractions`，不含 `ImgCs`。所有 `ImageOps` 入口都需要 stride，因此独立装 Imaging 包无法正确调用 [事实]。

## 4. 问题清单

### 4.1 P0 正确性与契约（6 项，全部已核实）

| ID | 位置 | 现象 | 验收判据 |
|---|---|---|---|
| P0-1 | `TiffCodec.TryEncodeFloat` | 只校验 `sourceStride >= width*4`，不校验 `rgba.Length`；循环内 `rgba.Slice(y*sourceStride, width*4)` 在短源上抛 `ArgumentOutOfRangeException`。对照 `ExrEncoder` 有完整校验 | 短源返回 `false + InvalidArgument`，测试用 `Assert.False` 锁定并断言不抛 |
| P0-2 | `TiffParser.TryGetInt` 与 `TiffParser` 标签 256/257 调用点 | 缺必需标签时 `error = None` 且返回 false，上层构造 `DecodeResult.Failure(None)`。公开 `TryDecode` 可返回 `false + DecodeError.None` | 缺标签返回 `InvalidData`（或 `Incomplete`），测试断言错误码非 None |
| P0-3 | `QoiCodec.TryDecode` | 循环以像素计数结束，不校验 8 字节结束标记，不拒绝尾部垃圾；像素边界截断被判成功 | 缺结束标记返回 `Truncated`；尾部多余字节按 `InvalidData` 或显式忽略并登记 |
| P0-4 | `PngParser` 主循环、`BmpCodec` RLE 循环 | PNG 缺 IEND 仍成功；BMP RLE 数据耗尽 `return true`，未覆盖像素保持清零 | 缺 IEND 返回 `Truncated`；RLE 未遇结束码返回 `Truncated` |
| P0-5 | `GifCodec.Decode` 循环外 `return true` | 只有头与调色板、无图像块的 GIF 返回成功，画布全透明 | 返回 `Incomplete`，与 `DecodeError` 注释的语义一致 |
| P0-6 | `ImageCodec.Animation` 的 `frames is null`、`ImageCodec.Stream` 的 `source is null` | 返回 `InvalidData`，违反第 12 节「空引用抛异常」 | 抛 `ArgumentNullException`，测试用 `Assert.Throws` |

P0-5 需要先确认：GIF 规范是否允许无图像块的流。当前按「头部可读但图像数据缺失」归 `Incomplete`，与错误枚举注释一致。若裁决为「合法空画布」，则改为文档登记。

### 4.2 P1 API 语义与一致性（15 项）

| ID | 位置 | 现象 | 处理 |
|---|---|---|---|
| P1-1 | `TryEncodeWebpLossy` | 公开面与 D-07 冲突 | 裁决项，见第 7 节 |
| P1-2 | `ImageCodec.GetBytesPerPixel` | Imaging 独立包无 bpp 入口 | 在 `ImgCs.Imaging` 增加同名转发 |
| P1-3 | `GifFrameReader`、`PngFrameReader`、`WebpFrameReader` | 只用 `ImageSizeLimits` 硬上限，不接收 `DecodeOptions`；动画路径不遵守 `MaxEdge`/`MaxPixels` | 三处加 options 参数，用 `options.IsValid` |
| P1-4 | `ImageCodec.GetMaxEncodedSize`、`GetMaxEncodedSizeFloat`、`GetMaxEncodedSize(frames)` | 0 同时表示「格式不支持」与「尺寸非法」 | 非法尺寸抛 `ArgumentOutOfRangeException`，格式不支持返回 0 |
| P1-5 | `ImageCodec.TryDecodeInto` | `ApplyOrientation=true` 对非 JPEG 仍走池中转与整图拷贝 | 先 `DetectFormat`，按 `Orientation` 能力位短路 |
| P1-6 | `ImageCodec.TryDecodeInto` | 16 位布局请求先 `RejectsHighDepthSource` 调一次 `TryReadInfo`，主路径再调一次 | 合并为一次，复用结果 |
| P1-7 | `EncodeOptions.cs` 与各编码器 | 选项校验三层：init 抛（4 项）、编码器返回错误（`TiffFloatEncodeOptions.Compression=Lzw`、`PngColorType` 越界返回 `CannotEncode`）、Imaging 入口校验（8 个值域选项） | 值域一律 init 抛；枚举未定义值在入口返回错误，规则写进架构 8.2 |
| P1-8 | `TgaCodec` 的 `DestinationTooSmall` 回填、`WebpCodec` 有损失败回填 | TGA 回填上界而非实际产物长度；WebP 有损只回填 payload 不含容器开销 | 统一为「实际需要长度」，或把契约改为「上界」并全库一致 |
| P1-9 | 各解析器的首段长度检查 | 「头长度不足」的判据分裂：GIF/TIFF/EXR/TGA/ICON 返回 `Truncated`，PNG/JPEG/BMP/QOI/PBM/WebP/ANI 把长度与魔数合在一个条件返回 `InvalidSignature`（`PngParser.cs:61`、`JpegParser.cs:37` 等）；WebP 熵流截断统一映射为 `InvalidData` | 建立统一判据：长度不足 `Truncated`，长度足够但魔数不符 `InvalidSignature`，结构完整但内容非法 `InvalidData` |
| P1-10 | `DecodeError.Incomplete` | 源码中仅 `ImageCodec.Stream.cs` 与 `Gif/LzwDecoder.cs` 两处使用（`bin/obj` 生成物不计），事实上是死枚举 | 与 P1-9 同批统一，或删除该值并同步 ADR-024 |
| P1-11 | ICO/CUR、BMP、TGA、GIF | `HasAlpha` 口径不同：ICO 恒 true（`ImageCodec.Icon.cs:38`）；BMP 按 alpha 掩码判定（`BmpCodec.cs` Header.HasAlpha）；TGA 由头部 32bpp 决定；GIF 用首帧透明索引。证据来自逐文件通读，GIF 阈值未逐行复核 `[推断]` | 文档写清每格式定义；能统一的统一（ICO 按条目实际 alpha 判定） |
| P1-12 | `PngEncoder.ChooseColorType` | `ColorType=Palette` 与 `PaletteColors>0` 同时设置时，有损路径优先，显式 ColorType 被覆盖 | XML 注释写优先级，或同时设置时抛 `InvalidArgument` |
| P1-13 | `BmpCodec`、`TgaCodec`、`TiffDecoder`、`GifCodec.Decode`、`PngDecoder`、`DibEntryDecoder` | 调色板索引越界三种语义：黑色、透明、硬失败。部分文件未逐行复核 `[推断]` | 统一为「越界索引按黑色不透明」或硬失败，写成格式范围表一行 |
| P1-14 | PBM、TIFF、JPEG、WebP 有损、PNG 显式色型 | 编码侧 alpha 处理无能力位：PBM 非不透明返回 `UnsupportedFeature`，TIFF 静默丢 alpha，JPEG 无 alpha 分支，WebP 有损只写 VP8 块，PNG 显式 Rgb/Grayscale 丢 alpha | 能力表新增编码 `Alpha` 位，或文档逐格式写清并给查询入口 |
| P1-15 | `PngDecoder` 的 `stopAtIdat` | `InfoOnly` 语义因格式而异：PNG 只解析到首个 IDAT，其余格式解析完整结构（ADR-019 的有意优化） | 文档登记为有意差异，不要求统一 |

### 4.3 P2 结构重复（11 项，含做与不做）

| ID | 位置 | 现象 | 决定 |
|---|---|---|---|
| P2-1 | `PngEncoder` 与 `Vp8lEncoder` 的 `LargePool`/`_largePoolOverflow`/`RentLarge` | 三件套逐字相同（64 MiB × 2） | **做**：下沉到 Primitives 的 `EncodedBufferPool`，统一溢出计数 |
| P2-2 | 8 个格式约 11 份字节序读取器，TIFF 端序读取器 4 份 | 边界语义各写一遍 | **做**：Primitives 新增 `SpanReader`（小端、大端、边界检查一致） |
| P2-3 | GIF、PNG、WebP 帧合成 | source-over 混合数学三份 | **部分做**：共享混合内核，disposal 逻辑留各格式 |
| P2-4 | GIF 与 TIFF 的 LZW 共 4 份 | 字典机制可共享，位打包不同（LSB vs MSB、early change） | **不做**：LZW 已登记串行下界，合并收益低于回归风险。复活条件：LZW 进入优化轮 |
| P2-5 | 每个容器格式 2 至 4 套遍历（Parser/Metadata/FrameReader/Decode） | 容器级防护需同步改多处 | **不做**：各遍历用途不同，统一风险大。登记维护注意：改容器防护必须全查 4 处 |
| P2-6 | 编码侧无统一请求，浮点编码是裸参数 | 无法复用 `EncodeRequest.TryPrepare` | **不做**：当前仅 2 个浮点格式。复活条件：第三个浮点编码格式出现 |
| P2-7 | 能力表与分派 switch | 文档措辞让人以为分派由表驱动 | **做**：只改注释与架构文档措辞，不动代码 |
| P2-8 | `GetMaxEncodedSize` 三种推导形态 | 常数族、推导族、非法输入约定不一 | **不做**：V2 产品界测试已锁上界。文档登记每格式推导依据 |
| P2-9 | `GifCodec.Parse` 与 `GifFrameReader` 各有一份调色板表与隔行行序 | 返回类型已分叉（byte[] vs uint[]） | **低优先做**：随 GIF 下一次改动合并 |
| P2-10 | `WebpCodec` 的 VP8L 与 VP8 写出 | RIFF 容器头与奇偶补零逐行同构 | **低优先做**：与 P1-8 同批 |
| P2-11 | `kernel-index.mjs` 只扫 `Kernels/` 目录 | WebP 热内核（Vp8Decoder.Idct、Vp8Encoder.Kernels、Vp8lPredict）、`PixelOps`、GIF/TIFF LZW 均无登记 | **做**：登记扩展到热内核文件，或把 WebP 内核移入 `Kernels/` |

### 4.4 P3 文档漂移（15 项）

| # | 位置 | 原文 | 实际 |
|---|---|---|---|
| D1 | `architecture.md` ADR 索引、`decisions/README.md` | ADR-025「删除 PngCompressionLevel、Rgba8ByteCount」 | 是改名，两个名字是现行名 |
| D2 | `architecture.md` 8.1 代码块 | `CodecEntry` 含 `MaxSourceBits` | 无该字段 |
| D3 | `architecture.md` 8.1 | 「13 行表」 | 14 项（Unknown 占位） |
| D4 | `architecture.md` 2.1 表 | 行数快照 638/132 | 689/134 |
| D5 | `architecture.md` 2.2 | `src/SharedSource/` 未启用 | 目录不存在 |
| D6 | `architecture.md` 11 | GIF 单文件混合 | 已拆 9 个文件 |
| D7 | `architecture.md` 15 | `verify.sh` 二十一步 | 执行 20 步，第 15 步是注释 |
| D8 | `architecture.md` 2 | `DependencyDirectionTests` 7 条 | 12 个 `[Fact]` |
| D9 | `architecture.md` 16 | 诊断字段写入规则由 `diagnostic-guard` 承载 | 该脚本只查 `Stopwatch.StartNew()` 字面量 |
| D10 | `format-scope.md` 2.2 JPEG 行 | 可选重启间隔 | 无该选项；同文件第 6 节写「关闭」 |
| D11 | `format-scope.md` 2.2 PBM 行 | 二进制 | `PbmEncodeOptions.Ascii` 支持 P2/P3 |
| D12 | `format-scope.md` 2.2 GIF 行 | ADR-GIF-QUANT 待立项，M4 前 | 已采纳，M4 已完成 |
| D13 | `README.md:125` | ApplyOrientation 对 JPEG 与 TIFF 生效 | 只对 JPEG；TIFF 的 2..8 被拒绝 |
| D14 | `README.md:231` | 几何操作只接受 RGBA8 | 接受 Rgba32 与 Bgra32（同文 181 行也如此） |
| D15 | `README.md:246` | PaletteColors 越界行为与默认一致 | init 抛 `ArgumentOutOfRangeException` |
| D16 | 项目 `AGENTS.md:7` | 9 格式 | 13 格式 |
| D17 | `README.md:25` | Abstractions 含能力表 | 能力表在 Core，internal |
| D18 | `AnimationFrame` 构造注释 | 尺寸与延迟非法时按最小值归一 | 只归一延迟 |
| D19 | `architecture.md` 11 | 每个格式必须有 `XxxCodec.cs` 入口与 `XxxPlan.cs` | PNG 入口在 `PngDecoder`/`PngEncoder`，`PngPlan` 定义在 `PngParser.cs` 内；`api-surface.mjs` 的入口文件名单也用 Decoder/Encoder 代表入口 |

计数口径说明：13 是格式总数，11 是 RGBA8 编码格式数，9 是性能判定格式数。三处数字各有定义，文档缺一处集中解释，建议在 `format-scope.md` 顶部加口径表。

### 4.5 门禁缺口（5 项）

| ID | 缺口 | 证据 | 失效场景 |
|---|---|---|---|
| G1 | 无自动执行载体，AOT 可被 SKIP | 无 CI 配置；`tools/githooks` 只有 `commit-msg`；`verify.sh` 的 AOT SKIP 不计失败 | 门禁只在有人手动运行时生效；无 MSVC 的机器上 AOT 永久绿色 |
| G2 | PublicAPI 可静默关闭 | `src/Directory.Build.props` 的 `AdditionalFiles` 带 `Exists`；`api-surface.mjs` 不读 Imaging | 删除 Imaging 的两个契约文件即关闭该程序集分析器 |
| G3 | 快照基线可自我放宽 | 三个脚本都有 `--write-baseline`；`DecodeRequest` 只查字段名 | 门禁红后重写基线即绿；字段类型变更不触发 |
| G4 | 变异回放判据方向错误 | 编译失败、超时都记 killed；清单 10 条可删 | 测试未跑也变绿 |
| G5 | 判定批门禁验证旧批 | 最新 `fromStreams=true` 批停在 11-29；12-05 批为 false，门禁 SKIP | 门禁在无合格批次时保持绿色 |
| G6 | 编码入口与上界入口无签名门禁 | `arch-invariants.mjs` 只匹配 `TryDecode(in DecodeRequest)`；`GetMaxEncodedSize` 与 `TryEncode` 无结构约束 | 编码入口签名漂移、上界入口缺失，只能靠人工审查发现 |

## 5. 优化方案与任务清单

### 5.1 执行顺序

```
第 0 批  正确性止血（P0-1..P0-6）        无依赖，立即做
第 1 批  用户裁决（第 7 节四项）          阻塞第 2 批
第 2 批  API 定稿（P1-1..P1-8）          依赖第 1 批
第 3 批  门禁加固（G2、G4、G5、G1）       与第 2 批并行
第 4 批  文档机械化（D1..D18）           与第 3 批并行
第 5 批  结构收口（P2-1、P2-2、P2-3、P2-11）  依赖第 0/2 批
第 6 批  冻结与季度审计                   全部完成后
```

第 0 批不前移任何 API 变更，可独立提交与回滚。第 1 批是唯一需要人工决策的阻塞点。

### 5.2 任务表

| ID | 任务 | 文件 | 规模 | 依赖 | 验收 | 回滚 |
|---|---|---|---|---|---|---|
| T0-1 | TIFF 浮点短源校验 | `TiffCodec.cs` | S | 无 | 新增短源测试返回 `InvalidArgument`；现有浮点往返绿 | 单提交回滚 |
| T0-2 | TIFF 缺标签错误码 | `TiffParser.cs` | S | 无 | 新增缺 256/257 用例断言 `InvalidData` | 单提交回滚 |
| T0-3 | QOI 结束标记校验 | `QoiCodec.cs` | S | 无 | 缺标记 `Truncated`；尾部垃圾用例 | 单提交回滚 |
| T0-4 | PNG IEND 与 BMP RLE 截断 | `PngParser.cs`、`BmpCodec.cs` | S | 无 | 两个截断用例返回 `Truncated` | 单提交回滚 |
| T0-5 | GIF 头-only 判定 | `GifCodec.Decode.cs` | S | 需确认规范裁决 | 头-only 返回 `Incomplete` 或文档登记 | 单提交回滚 |
| T0-6 | null 参数改抛 | `ImageCodec.Animation.cs`、`ImageCodec.Stream.cs` | S | 无 | `Assert.Throws` 锁定 | 单提交回滚 |
| T1-1 | 裁决 WebP 有损（第 7 节） | 决策 | S | 无 | ADR 记录 | 不适用 |
| T2-1 | WebP 有损按里程碑实施（W0 至 W4），达标后公开 | 见 `docs/design/webp-lossy-milestone-2026-12-05.md` | XL | T1-1 | 里程碑第 1 节五条判据全过 | 内部分支开发，公开面不动 |
| T2-2 | Imaging bpp 入口 | `ImageOps.Helpers.cs`、PublicAPI | S | T1-2 | 只装 Imaging 的临时项目可编译运行 | 单提交回滚 |
| T2-3 | 帧枚举贯通 options | 3 个 FrameReader、门面 | M | 无 | 收紧上限的动画用例 | 单提交回滚 |
| T2-4 | 上界 0 语义 | `ImageCodec.cs`、`.Float.cs`、`.Icon.cs` | S | T1-4 | 三处行为一致 | 单提交回滚 |
| T2-5 | 方向中转短路与 16 位预检合并 | `ImageCodec.cs` | S | 无 | 行为测试绿；`ab-verify --e2e png --quick` 不倒退 | 单提交回滚 |
| T2-6 | 选项校验统一 | `EncodeOptions.cs`、`ImagingTypes.cs`、各编码器 | L | T1-3 | 选项边界测试全绿；CHANGELOG 记录行为变更。分三批：编码选项、解码选项、Imaging 选项 | 分批提交，可逐批回滚 |
| T2-7 | 回填语义统一 | `TgaCodec.cs`、`WebpCodec.cs` | S | 无 | 两段式精确重试用例 | 单提交回滚 |
| T2-8 | 截断错误码统一 | 12 个格式解析器 | L | 无 | 每格式至少一个截断用例断言统一码。分三批：PNG/JPEG、GIF/TIFF/WebP、BMP/TGA/PBM/QOI/EXR/Icon | 按格式分批 |
| T2-9 | `Incomplete` 收口 | 与 T2-8 同批 | S | T2-8 | 错误分类测试 | 同 T2-8 |
| T2-10 | `HasAlpha` 口径文档化 | XML 注释、format-scope | S | 无 | 文档审阅 | 不涉及代码 |
| T2-11 | 编码 alpha 能力查询或文档化 | `CodecCapabilityTable`、format-scope | M | T1 批 | 逐格式 alpha 行为可查 | 单提交回滚 |
| T2-12 | InfoOnly 差异文档化 | `architecture.md` 8.2、XML 注释 | S | 无 | 文档审阅 | 不涉及代码 |
| T3-1 | PublicAPI 三程序集强制 | `src/Directory.Build.props`、`api-surface.mjs` | S | 无 | 删除文件即构建失败 | 单提交回滚 |
| T3-2 | 变异回放判据 | `mutation-replay.mjs` | M | 无 | 注入编译错误判红；清单下限入基线 | 单提交回滚 |
| T3-3 | 判定批最新性 | `compare-batches.mjs`、流仓库 | M | 需查 12-05 批 false 原因 | 最新批不合格即红 | 单提交回滚 |
| T3-4 | 门禁执行载体 | 新 pre-push 钩子、周检脚本 | M | 无 | 钩子安装后故意引入警告即被拦 | 可移除 |
| T3-5 | 编码入口与上界入口签名门禁 | `arch-invariants.mjs` 加基线 | M | 无 | 改编码入口签名即红；删上界入口即红 | 单提交回滚 |
| T4-1 | ADR 索引生成 | 新脚本、25 个 ADR 首行 | M | 无 | `--check` 与手写索引一致 | 单提交回滚 |
| T4-2 | 文档漂移修正 | 第 4.4 节 18 处 | M | 无 | `doc-symbol-check` 与人工复核 | 单提交回滚 |
| T4-3 | README 示例可执行 | 新 `tests/ImgCs.DocSamples` | M | 无 | 示例编译运行通过 | 单提交回滚 |
| T4-4 | 计数口径表 | `format-scope.md` 顶部 | S | 无 | 三处数字解释一致 | 单提交回滚 |
| T5-1 | 本地池下沉 | 新 Primitives 类型、PNG/WebP | M | T0 批 | 分配基线不退化；两格式产物一致 | 单提交回滚 |
| T5-2 | SpanReader 下沉 | 新 Primitives 类型、8 个格式 | L | T0 批 | 全量测试绿；产物逐字节一致 | 按格式分批 |
| T5-3 | 帧混合内核共享 | 新 Primitives 类型、3 个格式 | M | T0 批 | 三格式合成用例绿 | 单提交回滚 |
| T5-4 | 内核登记扩展 | `kernel-index.mjs`、WebP 内核 | M | 无 | `--check` 覆盖 WebP 与 PixelOps | 单提交回滚 |
| T6-1 | 冻结基线 | `arch-invariants-baseline.json`、文档 | S | 全部 | 基线包含 32 个门面方法名 | 不适用 |
| T6-2 | 季度检查点 | `verify.sh`、月度报表 | M | T6-1 | 14 项检查可一键运行 | 不适用 |

### 5.3 任务清单合理性自评

| 检查项 | 结论 |
|---|---|
| 每项有文件与验收 | 是，见 5.2 |
| 依赖关系显式 | 是，T1 阻塞 T2，T0 无依赖 |
| 单批可独立回滚 | 是，除 T2-6、T2-8 需按文件或格式分批 |
| 规模标注 | S 为单文件小改，M 为 2 至 4 文件，L 为跨格式批量 |
| 是否有「顺手改」混入 | 已剔除：P2-4、P2-5、P2-6 明确不做，P2-9、P2-10 低优先 |
| 是否阻塞发布 | T0、T1、T2、T3-1 阻塞发布；T3-2 至 T3-5、T4、T5 不阻塞 |
| 是否与既有裁决冲突 | T2-1 依赖用户裁决；其余不与 ADR 冲突 |
| 证据是否经过复核 | P0 六项已逐条核对源码；P1-9/P1-10 已用 grep 复核；P1-11/P1-13 部分为逐文件通读，标注 `[推断]` |

## 6. 审计方案（可复用）

### 6.1 季度检查点（14 项）

| # | 检查 | 命令 | 现状 |
|---|---|---|---|
| 1 | 文档符号存在 | `node tools/doc-symbol-check.mjs --check` | 已有 |
| 2 | ADR 索引与正文首行一致 | 新脚本（T4-1） | 缺 |
| 3 | 能力表、枚举、文档矩阵一致 | `node tools/capability-matrix.mjs --check` | 已有 |
| 4 | 编码入口与上界入口成对 | 脚本枚举 PublicAPI | 缺（R1 无载体） |
| 5 | 解码域与 Into 变体成对 | 同上 | 缺（R1 无载体） |
| 6 | codec 入口签名、门面参数上限 | `node tools/arch-invariants.mjs --check` | 已有，需扩编码入口 |
| 7 | 选项校验时机一致 | 新脚本（grep init throw 与入口校验） | 缺 |
| 8 | 文件规模只收敛 | `node tools/file-size-check.mjs` | 已有，需防基线放宽 |
| 9 | 内核登记一致 | `node tools/kernel-index.mjs --check` | 已有，需扩目录外内核 |
| 10 | 错误枚举数值一致 | `node tools/error-model-check.mjs` | 已有，需查必需成员存在 |
| 11 | 包面与双包共存 | `node tools/pack-check.mjs --check` 加共装验证 | 部分 |
| 12 | 判定批最新性 | `compare-batches --check-latest` | 已有，需改 SKIP 为红 |
| 13 | 基线 diff 只允许收紧 | 新脚本比较 HEAD 与工作区基线 | 缺 |
| 14 | 公开 API 面与 README 入口名一致 | 新脚本比较 PublicAPI 与文档标识符 | 缺（R2 无载体） |

### 6.2 每次 API 变更的 8 项检查

1. 新增入口的错误语义明确（可恢复失败还是抛异常）。
2. 新增选项字段在 init 或文档中写清取值范围，与统一规则一致。
3. `PublicAPI.Unshipped.txt` 同步，构建零警告。
4. 进 AOT 探针。
5. 进行为测试（`Api/` 或 `Capability/`）。
6. 新能力位同步能力表与 `capability-matrix.md`。
7. R1 成对性有结论（上界、Into 变体）。
8. README 与架构文档入口清单同步。

### 6.3 门禁自身的验证

每次新增或修改门禁，按三步做：注入已知坏输入，确认变红，撤销。`doc-symbol-check.mjs` 的注释记录过它曾放过跨类型同名成员的假绿。`arch-invariants.mjs` 的入口签名正则只匹配单行，建议补一个「签名换行」的变异用例证明它会红。

## 7. 待裁决四项

| # | 议题 | 选项 | 推荐 | 理由 |
|---|---|---|---|---|
| 1 | WebP 有损公开面 | A 内部开发到达标后公开（见 `docs/design/webp-lossy-milestone-2026-12-05.md`）<br>B 立即移出公开面并维持 internal<br>C 保留并标注实验 | A | 用户 2026-12-05 裁决做完整里程碑（ADR-026）。现状入口已 public，W0-5 先回收为 internal，达标后 W4-4 一次性公开属纯增量 |
| 2 | Imaging bpp 入口 | A `ImgCs.Imaging` 增加 `ImageOps.GetBytesPerPixel` 转发<br>B 要求消费者同时装 `ImgCs` | A | 纯增量，解决独立包不可用 |
| 3 | 选项校验统一 | A 值域一律 init 抛（含 Imaging 8 个选项）<br>B 只文档化现状 | A | 首次发布前统一成本最低；否则分裂成为永久契约 |
| 4 | `GetMaxEncodedSize` 0 语义 | A 非法尺寸抛<br>B 保持 0 并文档说明 | A | 符合第 12 节「编程错误抛异常」 |

## 8. 冻结与长期机制

1. 以 T2 完成后的 `PublicAPI.Shipped.txt` 作为 v1 契约。删除或改名必须新建 ADR 并升主版本；新增先入 `Unshipped`。
2. 架构不变量扩到五条：门面公开方法集合（32 个方法名）纳入 `arch-invariants-baseline.json`。
3. 发布门禁：三包同版本、双包共装无冲突（`pack-check` 目前只查包 ID）、AOT 探针覆盖全部门面入口、README 示例编译通过。
4. 季度审计按 6.1 执行，与 `agents-md-reality-check.mjs` 月度报表同批。

## 9. 附录：证据索引

| 主题 | 文件与符号 |
|---|---|
| 门面入口 | `src/ImgCs/ImageCodec*.cs` 8 个 partial |
| 请求模型 | `src/ImgCs.Core/DecodeRequest.cs`、`EncodeRequest.cs` |
| 能力表 | `src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs` |
| 守卫 | `src/ImgCs.Core/DestinationGuard.cs`、`SourceGuard.cs`、`ImageOps.Helpers.cs` |
| 本地池 | `PngEncoder.LargePool`、`Vp8lEncoder.LargePool` |
| TIFF 契约 | `TiffCodec.TryEncodeFloat`、`TiffParser.TryGetInt` |
| QOI/PNG/BMP/GIF 截断 | `QoiCodec.TryDecode`、`PngParser` 主循环、`BmpCodec` RLE、`GifCodec.Decode` |
| 门禁 | `tools/verify.sh`、`arch-invariants.mjs`、`api-surface.mjs`、`mutation-replay.mjs`、`pack-check.mjs`、`compare-batches.mjs` |
| 门禁配置 | `Directory.Build.props`、`src/Directory.Build.props` |

## 10. 终局裁决（第二轮，2026-12-05 晚）

> 定位：在 §2 至 §8 的点状清单之上做一次全局复核，回答「架构与 API 是否已到终态、能否冻结」。
> 方法：三个 PublicAPI 契约文件逐条、nupkg 内容实测、两个独立编译探针、门禁脚本判据审查、源码抽读。
> 行号锚点：HEAD `d47cc84`。§0 与 §4 的原文保留为第一轮记录，过时数字在本节附注。

### 10.1 执行状态（先看现实）

| 项 | §5 计划 | HEAD 实际 |
|---|---|---|
| P0-1 至 P0-6 | 第 0 批 | **0/6 完成**。逐条复核仍在：`TiffCodec.cs:113` 只校验 stride，`TiffParser.cs:349` 缺标签返回 `None`，`QoiCodec` 无结束标记校验，`PngParser` 缺 IEND 仍成功，`GifCodec.Decode.cs:147` 头-only 返回 true，`ImageCodec.Animation.cs:31` 返回 `InvalidData` |
| P1-1 WebP 有损 | 待裁决 | 已部分消解：入口回收为 `internal`（`ImageCodec.Encode.cs:97`），能力表 `Lossy` 位已清（`CodecCapabilityTable.cs` Webp 行注释），与 ADR-026 一致 |
| P1-2 至 P1-15 | 第 2 批 | 未开始 |
| P2、G、D 系列 | 第 3/4/5 批 | 未开始。抽查 D3、D5、D8、D13 仍在 |
| 门禁 | 第 3 批 | G1、G2、G4 复核成立，另有本轮新增，见 10.2 |

结论：§5 的任务表是计划而非完成记录。冻结前必须先执行第 0 批。

### 10.2 本轮新发现

| ID | 问题 | 级别 | 证据 |
|---|---|---|---|
| A-1 | `ImgCs.1.0.0.nupkg` 与 `ImgCs.Imaging.1.0.0.nupkg` 都含 `lib/net11.0/ImgCs.Primitives.dll`；`pack-check.mjs` 只比较包 ID 集合 | P0（交付） | 两包 `unzip -l` 实测，`lib/net11.0` 清单均含同名程序集 |
| A-2 | 只装 `ImgCs.Imaging` 时无法从 `PixelFormat` 取每像素字节数，只能自写 switch；ADR-025 §5 保留门面入口的技术前提是「Abstractions 不能引 Primitives」 | P1 | 独立项目编译探针：`ImageOps.Resize` 通过，`ImageCodec.GetBytesPerPixel` 报 CS0103 |
| A-3 | 变异回放把编译失败与超时都记为 killed，测试有效性证明存在假绿 | P1（门禁） | `tools/mutation-replay.mjs` 的 `runTests` catch 分支一律 return false |
| A-4 | `api-surface.mjs` 只核对 `ImgCs.Abstractions`，门面与 Imaging 的契约文件不在脚本范围 | P1（门禁） | 脚本第 13 行只有一项 |
| A-5 | AOT 探针覆盖 22/31 个门面方法；Icon 系 4 个、`TryReadInfo`、`GetBytesPerPixel`、`TryDecodeFloatInto` 未覆盖 | P2（发布） | `tools/aot-probe/ImgCs.AotProbe/Program.cs` 统计 |
| A-6 | `TryEnumerateFrames` 接收 `DecodeOptions` 但不传给三个帧枚举器；动画路径不遵守 `MaxEdge`/`MaxPixels` | P1 | `ImageCodec.Animation.cs:47` 调 `GifFrameReader.TryEnumerate(span, frames, ...)` 无 options |
| A-7 | `ImageInfo.BitsPerChannel` 注释写「输出统一为每通道 8 位」，与 ADR-018 的 16 位布局输出冲突 | P2（文档） | `ImageInfo.cs:34` |
| A-8 | README 写 `ApplyOrientation` 对 JPEG 与 TIFF 生效，实际只对 JPEG | P2（文档） | `README.md:125` 对 `DecodeOptions.cs:28` |
| A-9 | `QuantizeResult` 是输出类型却带公开构造器，可构造 palette/indices/colorCount 不一致的非法状态 | P2 | `QuantizeTypes.cs:31` |
| A-10 | `CurEncodeOptions.HotspotX/Y` 依赖宽高，init 无法校验；§4.2 P1-7 的「值域一律 init 抛」对跨字段约束不成立 | P2 | `EncodeOptions.cs:10` |
| A-11 | `TryDecode` 对多页 TIFF 拒绝（测试锁定），GIF/APNG/WebP 单页入口解首帧；差异未在 `TryDecode` 注释说明 | P2（文档） | `TiffMultiPageTests.cs:122` |
| A-12 | §0 的「32 个门面方法」已过时：回收 `TryEncodeWebpLossy` 后为 31 | P3（文档） | 三个 PublicAPI 文件统计（门面 31、ImageOps 28、公开类型 56） |
| A-13 | §1 的行号锚点 `c7df5a7` 落后 HEAD 14 个提交 | P3（文档） | git log |

与第一轮同向的三处复核：能力表注释「13 种格式」含 Unknown 占位实际 14 项（D3）；ADR-025 索引描述写「删除 PngCompressionLevel、Rgba8ByteCount」，正文是改名（D1）；architecture.md 的派生计数与代码不一致（D4、D8）。

### 10.3 架构裁决：分层不动，打包形态收口一次

判定：分层合理，不需要重构；需要一次结构性收口，根因是 A-1 与 A-2 的同一处。

Primitives 层引入的动机是 Imaging 不得引用 Core（ADR-017），但它的交付形态没有随分层一起设计。结果是同一个 internal 程序集被两个入口包各复制一份，同时 bpp 语义被迫挂在编解码门面上（ADR-025 §5 自认语义错位）。

方案 C（推荐）：把 `ImgCs.Primitives` 的 6 个类型合并进 `ImgCs.Abstractions`，保持 internal，删除第 5 个程序集。

依据：

1. `IncludeInternalAssemblies` 已显式排除 Abstractions（`src/Directory.Build.props`），两个入口包今后只依赖同一个 Abstractions 包，同名文件冲突结构性消失。
2. `PixelFormatInfo.BytesPerPixel` 可在 Abstractions 内公开为 `PixelFormat` 扩展方法，门面转发；ADR-025 §5 的「两份 switch」前提随之消失，P1-2（Imaging 缺 bpp）同时闭环。
3. 性能零影响：Core、Codecs、Imaging 访问原语的程序集边界数量不变（合并前后都跨程序集），不新增也不损失内联机会。
4. 公开 API 只增一个扩展方法，首次发布前零成本。
5. 改动面：6 个文件移动，15 个 csproj 各删一行 Primitives 引用，依赖测试 12 条改 4 条并新增 1 条（Abstractions 内原语类型必须 internal），架构文档 §2 与 §18、README 包说明。

否决的替代：

- Primitives 独立成第 4 个包：包数 3 变 4，且会发布一个没有公开 API 的包，与交付形态裁决冲突。
- Imaging 内复制 5 个类型：两份源码，违反单一事实源。
- 保持双投递并加「两包文件一致」门禁：补丁，不解决 bpp 归属，也不消除同名文件分发。

### 10.4 API 裁决：原则正确，冻结前收口点状问题

不需要改的原则：静态门面、强类型编码入口、两段式上界、`readonly struct` 选项、三套错误枚举数值统一、查询入口降级、请求模型内部化。全部有 ADR 依据且与 AOT-first 一致。

冻结前要收口的：

1. P0 六项（正确性契约）。
2. A-6 帧枚举 options 贯通（与 P1-3 同批）。
3. A-9 删除 `QuantizeResult` 公开构造器。
4. P1-4 上界 0 的双语义：非法尺寸改为抛，格式不支持仍返回 0。
5. P1-7 改写为三层规则：单字段值域在 init 抛；跨字段或依赖尺寸的约束在入口返回错误（如 Cur 热点、TiffFloat 加 Lzw）；枚举未定义值在 init 抛。当前把三层混说成「一律 init 抛」不成立。
6. P1-8 回填语义统一为实际所需长度。
7. P1-9 与 P1-10 截断错误码与 `Incomplete` 收口。
8. A-2 的 bpp 归位（依赖 10.3）。

### 10.5 长期不做清单

| 方向 | 结论 | 依据 | 复活条件 |
|---|---|---|---|
| 动态或通用编码入口 | 不做 | ADR-011 | 出现无法用 12 分支 switch 表达的消费者场景 |
| `IsDecodeSupported` 与 `IsEncodeSupported` | 不做 | ADR-011，`GetMaxEncodedSize` 承担编码能力查询 | 需要在不分配缓冲的前提下查能力 |
| 接口、DI、插件式格式注册 | 不做 | ADR-007、ADR-009 | 需要运行时加载第三方格式 |
| Primitives 独立公开包 | 不做 | 10.3 | 合并后出现独立版本诉求 |
| Imaging 双形态模板化 | 不做 | BL-138 | AOT 重测或 JIT 常量传播改进 |
| 流式编码入口 | 不做 | ADR-011、ADR-021、T-O03 受阻 | .NET 提供 Span 直写 Stream |
| TIFF 单页入口容错为解第 0 页 | 不做 | 测试锁定，多页静默取首帧比拒绝更坏 | 无 |
| 三套错误枚举合并为一个 | 不做 | ADR-024 | 无 |
| 再调整分层（4 层之外） | 不做 | 本节裁决 | 出现循环依赖或第二个 ImgCs.X 包 |

### 10.6 审计方案（可长期执行）

分三层，与现有工具对齐，不新建体系。

提交级（目标 2 分钟内，每次提交）：

1. `dotnet build ImgCs.slnx -c Release` 零警告
2. `dotnet test tests/ImgCs.ArchitectureTests` 全绿
3. `node tools/arch-invariants.mjs --check`
4. `node tools/api-surface.mjs --check`（扩到三程序集后）
5. `node tools/capability-matrix.mjs --check`
6. `node tools/error-model-check.mjs --check`

发布级：`bash tools/verify.sh` 全 21 步。第 15 步不适用，其余不得 SKIP。

季度级（10 项）：

1. `node tools/doc-symbol-check.mjs --check`
2. ADR 索引首行与正文一致（T4-1 落地后）
3. 能力矩阵一致
4. 编码入口与上界入口成对（新增，读 PublicAPI）
5. 解码域与 `Into` 变体成对（新增）
6. 架构不变量五项（编码入口签名与门面方法集合纳入基线）
7. 选项校验三层一致（新增，按 10.4 第 5 条）
8. 文件规模只收敛（基线 diff 只允许收紧）
9. 内核登记（扩展到 WebP 热内核与 PixelOps）
10. 错误模型数值加包内容清单（新增：三包文件清单精确化，两包不得含同名程序集）

每次 API 变更的 8 项检查沿用 §6.2，第 2 项改为三层校验，第 4 项改为 AOT 探针加入口。

### 10.7 冻结协议

1. 以 10.3 与 P0 修复完成后的 `PublicAPI.Shipped.txt` 作为 v1 契约。
2. 五条架构不变量：依赖方向、codec 解码入口签名、编码入口签名与上界成对、门面公开方法集合、`DecodeRequest` 字段只增不改。
3. 变更分级：
   - 新增格式、能力位、像素格式：先 ADR 再实现。
   - 删除或改名公开成员：新 ADR 加主版本。
   - 改动分层、请求模型、包形态：需推翻本文档的 ADR。
4. 每个门禁必须有「注入坏输入会变红」的证明；没有证明的门禁按 fail-closed 对待。
5. 10.3 与 10.5 的裁决写入 `docs/decisions/ADR-027`，architecture.md §18 加索引。

（本节由 2026-12-05 晚第二轮审计补充。§0 至 §8 保留为第一轮记录，数字差异以本节为准。）

### 10.8 独立复核补充（消费者视角与门禁实测）

复核方法：一个只读 agent 按消费者视角逐条推演公开面，另一个按门禁源码与隔离副本注入 17 个探针。主 agent 对全部 P0 级断言逐条回源码复核，其中两项降级（见本节末）。

#### 10.8.1 API 语义（复核后成立）

| ID | 问题 | 级别 | 证据 |
|---|---|---|---|
| N-1 | 编码入口只接受 RGBA8 语义，解码却可输出 8 种布局。解码到非 `Rgba32` 后直接编码会静默换色，签名无法阻止 | P1 | `SourceGuard.cs` 硬编码 `width*4`；12 个编码入口无布局参数 |
| N-2 | `TryReadInfo` 不应用 `ApplyOrientation`，`TryDecode*` 应用。两段式流程在方向 5..8 的 JPEG 上按源宽高分配，解码输出宽高互换，得 `DestinationTooSmall` | P1 | `ImageCodec.cs:27-33` 对 `FacadePost.cs:96-113` |
| N-3 | `ResizeToMode(Fit)` 缺目标容量校验：`FitIntoBox` 直接 `destination.Slice(...).Clear()`，目标不足抛 `ArgumentOutOfRangeException`，违反可恢复失败契约 | P1 | `ImageOps.cs` FitIntoBox；`ImageOps.Helpers.cs` 的 `Ensure` 未调用 |
| N-4 | `ResizeToMode(Crop)` 返回尺寸小于目标且不写满目标，其余 mode 返回并写满目标；同一 out 参数语义随枚举值变化 | P1 | `ImageOps.cs:283-307`；测试断言 5×5 目标返回 4×4 |
| N-5 | 多页解码没有按页读头，页尺寸未知时无法分配缓冲；TIFF 各页尺寸可以不同 | P1 | `TryDecodePage` 只有 Into 形态；`TiffCodec.TryDecodePage` 逐页解析宽高 |
| N-6 | `TryEnumerateFrames` 收 `ReadOnlyMemory`，比其它解码入口的 `ReadOnlySpan` 更严；三个帧读取器内部都 `ToArray`，Memory 约束没有所有权依据 | P2 | `ImageCodec.Animation.cs:19`；三个 FrameReader 的 `ToArray` |
| N-7 | `Overlay` 与 `Mask` 的第二图布局不可声明，隐式假定与源同布局；Gray8 遮罩或异布局叠图无法表达 | P2 | `ImageOps.Composite.cs` 用源 `layout.BytesPerPixel` 校验第二图 |
| N-8 | `ImageView.Deconstruct` 丢 `Format`，解构重建的视图静默退回 `Rgba32` 语义 | P2 | `ImageView.cs:47-53` |
| N-9 | Imaging 层只查总像素 `MaxPixels`，不查 `MaxEdge`；同一图可能解码被拒、处理通过 | P2 | `ImageOps.Helpers.cs:56-59` |

#### 10.8.2 门禁实测（隔离副本 17 个探针）

| 编号 | 注入 | 结果 |
|---|---|---|
| P1 | `DecodeRequest.RowEnd` 由 `int` 改 `long` | 绿，字段类型变化未检测 |
| P2 | 字段改名为 `RowLast` | 红，字段名检测有效 |
| P3 | 门面新增 10 参数方法，含 `default(DecodeOptions)` | 绿，参数正则被 `)` 截断 |
| P4 | 新增 codec 目录无入口 | 红，入口检测有效 |
| P5 | `DecodeError.UnsupportedFeature` 改名 | 绿，通用名改名不被发现 |
| P6 | 从 `PublicAPI.Shipped.txt` 删 4 条非 required 符号 | 绿 |
| P7 | 源码加 `[Obsolete]` | 红（控制组） |
| P8 | PNG 去掉 `Frames` 位后 `capability-matrix --write` | 红转绿 |
| P9 | `ImageFormat` 增加第 14 值 | 红，能力表覆盖有效 |
| P10 | 内核文件移出 `Kernels/` 后重生成 | 红转绿，内核数 13→12 |
| P11b | 假符号写进未扫描文档 | 绿 |
| P13 | 改字段名后 `arch-invariants --write-baseline` | 红转绿 |
| P14 | `file-size --write-baseline` | 红转绿（当前 19 个超限） |
| P16 | 移走全部 matrix 批后 `compare-batches` | SKIP，exit 0 |
| N-10 | 当前工作树 `file-size-check --check` | **红**：`Vp8Encoder.cs` 673/595、`WebpCodec.cs` 427/400 |
| N-11 | 门面参数上限正则 | `([^)]*)` 遇 `default(...)` 截断，可绕过 |
| N-12 | 门禁自证 | 仓库无任何测试引用 tools/ 脚本，17 个探针是第一批红绿证据 |

#### 10.8.3 冻结相关（复核后成立）

| ID | 问题 | 级别 | 说明 |
|---|---|---|---|
| N-13 | 22 个公开 options 与 4 个数据 struct 的字段布局没有 ABI 冻结规则 | P2 | 新增字段改变结构体大小，已编译消费者与库不再匹配 [推断]；需在 v1 前裁决「布局冻结，新能力走新类型或新入口」 |
| N-14 | 能力轴增长没有扩展规则，31 个方法名未入不变量基线 | P2 | 每加一个能力就加一个方法，组合膨胀无约束 |
| N-15 | README 的 TIFF 平铺与多页示例不可直接使用 | P2 | `README.md:248-257` 的 `tiled` 变量未传入编码；`:313-320` 的 `width/height` 未定义 |
| N-16 | ADR-022 状态写「提案」，architecture.md 称「v3 提案已全部落地」 | P3 | 决策载体状态不一致 |
| N-17 | `arch-invariants` 只查 `DecodeRequest` 字段名，不查类型，不查 `EncodeRequest` | P1（门禁） | 探针 P1 已证 |

复核修正两项，不采纳原定级：

- `AnimationFrame.Width/Height` 的文档明确写「源区域，供诊断用」，静态图回退传画布宽高是「源区域即整画布」的合理退化，两条路径语义一致。降为 P2（命名不够防御，`Width` 易被误读为 `Pixels` 尺寸）；首次发布前若无消费方可考虑删除诊断字段。
- `DecodeOptions.MaxInputBytes` 默认 `int.MaxValue` 等于 `ReadOnlySpan<byte>` 的长度物理上限，文档「项目硬上限」在 span 语义下成立。降为 P2（Stream 场景应在 XML 写明 2 GB 为数组上限，不是新安全缺口）。

10.4 的收口清单补充四条：N-1（编码入口布局契约）、N-3（Fit 目标校验）、N-4（Crop 尺寸语义）、N-5（按页读头）。

10.6 的提交级门禁补充：门面参数正则改为括号配对扫描（N-11）；`file-size-check` 当前红必须先清零（N-10）。

执行方案与任务清单见 `docs/api-architecture-plan-2026-12-05.md`。五项待裁决已在该文档第 0 节定稿。
| 历史裁决 | `docs/decisions/ADR-007/011/017/022/024/025.md`、`docs/architecture-v3-argument.md` |
