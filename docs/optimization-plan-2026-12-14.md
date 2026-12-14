# 2026-12-14 第三轮全库审计：优化方案与任务清单

> 定位：本文件是 2026-12-13 起第三轮全库审计的合并交付，承接 `docs/optimization-plan-2026-12-03.md`（12-03）与 `docs/optimization-plan-2026-12-04.md`（12-04）。两份旧方案的任务编号（P0-A/B/C、T-A/T-C/T-O/T-R/T-V、T-F）、台账编号（BL-*）与实施状态以其第 10 节及 12-04 第 11 节为单一事实源，本文件只登记本轮新增与残余项，不重号、不重复已收口或已证伪的方向。
> 清单边界：本文件只收录第三轮审计发现且未被 12-03/12-04 收口、证伪或降级观察的条目。读本文件不能推出「全库缺陷已闭合」；测试资产覆盖面与门禁体系的完整再审、逐像素 oracle 的完整核对不在本轮范围（见 §1.3）。
> 行号锚点：2026-12-13 HEAD `3a6dc0d`，审计时工作树干净。修复前先 `git log -1` 核对锚点，行号漂移以符号名定位。
> 证据等级：`[事实]` 源码可直接证明；`[推断]` 需构造输入实测或外部解码器行为确认；`[更正]` 修正本轮早前报告或既有文档中的错误结论。
> 任务前缀：`T-G`（第三轮，G = global），与 12-03 的 `T-A/T-C/T-O/T-R/T-V`、12-04 的 `T-F` 不重号，避免与现有任务编号体系冲突。
> 版本：v1（2026-12-14）。

## 1. 审计方法与覆盖

### 1.1 范围与方法

| 项 | 内容 |
|---|---|
| 范围 | `src/` 全部 15 个项目（Abstractions、Core、11 个格式项目、Imaging、门面 ImgCs），约 4.2 万行；`tests/` 仅定向核查与本轮发现相关的用例（MetadataTests、DecodeOverwriteTests、DecodeLimitsTests、StreamResourceBalanceTests、JpegScaledDecodeTests） |
| 方法 | 第一轮为分区全量读码（9 个只读代理分工：PNG+压缩、JPEG、VP8 有损、VP8L+容器、GIF/TGA/BMP/QOI/PBM/ICO、TIFF/EXR、Imaging+PixelOps、契约+门面+Core），主代理同步精读门面、请求/守卫、池与选项层；第二轮对高严重度结论逐条回源码复核；对疑点在代码层推导最小触发输入。后续补查以定向复读完成，未做全量重审 |
| 与 12-03/12-04 的关系 | 本轮先读取两份旧方案的收口记录再审计，对同名条目逐条比对（见 §2.1）；12-04 的 P0-F01/P0-F02 已在当前 HEAD 修复并逐条复核关闭（见 §6.1） |
| 已排除的误报 | `PixelOps.RgbaToRgb48Vector` 的 `hi.GetLower()` 在 .NET 中返回 `Vector64<ushort>`（4 个 ushort、8 字节），与该处 `StoreUnsafe` 的实际宽度一致，不越界。主代理回源码时按剩余宽度重算后剔除，12-04 第 1 节已用独立探针得出同一结论，本轮独立确认一致（见 §2.2） |

### 1.2 覆盖情况（如实登记）

| 子系统 | 覆盖深度 | 证据等级 |
|---|---|---|
| 门面 ImgCs、契约 Abstractions、Core 请求/守卫/池/诊断 | 全量读码 + 源码复核 | [事实] |
| PNG 解码、编码、动画（acTL/fcTL/fdAT） | 全量读码 + 源码复核 | [事实] |
| GIF/TGA/BMP/QOI/PBM/ICO-CUR（含 LZW、量化器、动画编码） | 全量读码 + 源码复核 | [事实] |
| WebP VP8 有损（解码、编码、环路滤波、概率/令牌） | 全量读码 + 源码复核（头部长度截断、构造期泄漏经回源码确认） | [事实] |
| WebP VP8L 编码、WebP 容器、TIFF 解析/解码/编码、EXR 解析 | 全量读码 + 定向复核 | [事实] |
| Imaging（Resampler、Convolution、Compositing、ImageOps、Filters）与 PixelOps | 全量读码 + 源码复核 | [事实] |
| JPEG 基线/渐进/缩放解码入口、RowWriter 分派 | 定向深读（ ScaledDecoder、JpegCodec、JpegRowWriter、ColorConvert 接口），熵解码与 IDCT 内核细节未做全量逐行再审 | [事实]（入口与契约层）；内核细节 [推断] |
| JPEG 编码器、VP8L 解码器、EXR 解码器、WebpCodec 分派与帧枚举、测试资产全量 | 未做逐行全量深读（代理任务在该范围发生供应商故障，改由主读定向抽查了关键入口；测试资产为定向核查） | 覆盖外，见 §1.3 |

### 1.3 明确不覆盖项

- 测试资产的全量再审（弱断言、吞异常、并行污染、随机种子）未做；本文件只登记与本轮发现直接相关的四个定向核查结论（§2.3、§6.3）。测试覆盖矩阵的完整建模留后续轮次。
- 逐像素 oracle 对拍未重建；解码正确性结论以源码推导与既有测试为据，畸形流 fuzz 未在本轮执行。
- 净室与专利事项不在本轮范围（项目级合规另有审计载体）。
- 构建配置只核查了 AOT/裁剪开关与包面结构，未做发布流程再审。

## 2. 与既有方案的衔接

### 2.1 12-03/12-04 收口复核

| 项 | 结论 |
|---|---|
| 12-04 P0-F01（VP8L meta 组 null 表以 0 填充） | 已修复。当前 `Vp8lDecoder.Entropy.cs:65-71` 对每组做 null 检查并以 `InvalidData` 返回，五通道解构在主循环外完成。[事实] |
| 12-04 P0-F02（meta 组数无上限导致分配放大） | 已修复。当前 `Vp8lDecoder.Entropy.cs:59-60` 有组数上限与「每组至少 20 位」的位流前置校验，先于组数组分配返回。[事实] |
| 12-03 P0 族 A（容器守卫）、族 B（全写）、族 C（组合语义） | 逐条复核未见回退（BMP RLE 清零、VP8 首分区检查、Region+ScaleDenom 均在）。[推断] 未重跑全量测试，以源码为准 |
| 12-04 第 11 节已实施的 T-F 任务 | 以 12-04 第 11 节为准，本文件不重复登记。 |

### 2.2 本轮更正

| 项 | 更正 |
|---|---|
| 主报告「Rgb48 向量化每行末越界写」 | [更正] `hi.GetLower()` 返回 `Vector64<ushort>`，8 字节写与有效数据长度一致，不越界。主报告已按此结论修正。 |
| 主报告「TIFF 平铺编码双遍重算约减半」 | [更正] BL-140 已实测双遍与单遍 1.0064（噪声带内）。本轮主报告据此删除该收益估计，正文只保留为登记项（见 §5.4），不立项。 |
| 主报告「PNG inflate 与反滤波融合」 | [更正] 台账已有融合证伪记录（行级交错在摘要成本下无可观收益）。本轮删除该条目，保留为登记项（见 §5.4）。 |
| 主报告「VP8L 减绿与末尾换序融合」「装载原语共享」 | [更正] 分别对应 BL-143、BL-142 已证伪，本轮不立项。 |

### 2.3 与 12-03/12-04 的编号冲突处理

本轮审计报告曾自创 R01~G07 等内部编号，与既有体系冲突且不自包含（跨文件无法解析）。落档时统一映射：缺陷条目使用 `P0-G01 / P1-G03 / P2-G###`（与 12-04 的 P0-F/P1-F/P2-F 体例同构），实施任务使用本节声明的 `T-G##` 前缀；证据等级与 12-04 对齐；任务验收写可执行命令/测试名，不写口号。跨文档引用一律带日期（如 `12-04 P0-F02`）。

## 3. 新增缺陷

### 3.1 S1（正确性与安全）

S1 的定义沿用本轮审计口径：可被畸形或合法输入触发的内存安全问题、死循环、超大分配、静默错误输出、公开契约破坏。行号以 HEAD `3a6dc0d` 为准，本次为第三次审计（前两次审计日期为 2026-12-03、2026-12-04）。凡 `git log` 证实已在 HEAD 修复或与既有记录重复的，不再列为新增。

### 3.2 S1 明细

| ID | 位置 | 机制 | 触发条件 | 影响 | 证据 |
|---|---|---|---|---|---|
| P0-G01 | `JpegScaledDecoder.cs:157-177`、`JpegCodec.cs:22-49`、门面 `ImageCodec.cs:92-95` | 缩放解码器恒写 RGBA8（4 B/像素），而 Rgb24/Gray8 直写路径按 3/1 B/像素校验后直接调用。`TryPrepare` 用 `OutputBytesPerPixel` 校验，ScaledDecoder 不接收该参数 | JPEG 输入 + `ScaleDenom∈{2,4,8}` + `PixelFormat=Rgb24` 或 `Gray8` | Rgb24：行内错位、尾部残留像素错误，返回成功。Gray8：`destination.Slice(y*stride, scaledWidth*4)` 在小缓冲下抛 `ArgumentOutOfRangeException` 逃逸 Try API | [事实] 三处源码对读 |
| P0-G02 | 门面 `ImageCodec.cs:78-95,163-169`、`ImageCodec.Png16.cs:27-79` | 非 Rgba32 直写路径（PNG Gray8/16、JPEG Rgb24/Gray8）与 `TryDecodePng16Allocate` 绕过 `ShouldApplyOrientation` 前置判定 | `ApplyOrientation=true` 且源 Orientation∈5..8，目标为 Gray8/Rgb24/Gray16/Rgb48/Rgba64 | 输出未旋转、宽高未互换，与文档及分配路径行为相反，静默错误 | [事实] 分支顺序对读 |
| P0-G03 | `LzwDecoder.cs:169-196,216` | LZW 尾段回写：`written+totalBytes > outputLength` 时从尾部倒写并置 `written=outputLength`，循环结束以「写满」判成功 | 任意 LZW 子块像素数大于声明的 `width×height` 的 GIF（字段错误即可构造） | 末段像素为链后缀垃圾，解码返回成功 | [事实] |
| P0-G04 | `GifCodec.Decode.cs:81,99`、`GifFrameReader.cs:99,122` | 帧矩形仅过 `IsValidAboveDefault`（5 亿像素），画布过 `options.IsValid`（默认 1 亿）；`PooledBuffer(width*height)` 的 int 乘法对大帧溢出 | 默认 `DecodeOptions`、画布 1×1、帧 22360×22360（体积数十字节的畸形 GIF 头） | 校验通过并分配约 500 MB，与 `MaxPixels`/`MaxWorkingSetBytes` 语义冲突 | [事实] |
| P0-G05 | `GifCodec.EncodeAnimation.cs:80-131`、`ImageCodec.Encode.cs:71`（文档） | 帧差矩形内 `disposal=1` 固定保留；变化像素由不透明变透明时透明索引不清除上一帧。且 `previousFrame = frame.Pixels` 与调用方缓冲同引用，共享缓冲时帧差恒零 | 多帧共享同一像素缓冲的动画编码；或"先红后全透明"的帧序 | 静默产出错误动画（透底残留旧色）；共享缓冲时动画冻结在首帧 | [事实] |
| P0-G06 | `DibEntryDecoder.cs:111-122,176-190` | 32 位条目 alpha 原位保留，掩码仅置零；alpha 全零且透明靠 AND 掩码的合法 32 位图标整图 alpha=0 | 合法 ICO/CUR：32 位 BGRA、alpha 通道全 0、含 AND 掩码 | 整图全透明，静默错误输出 | [事实] |
| P0-G07 | `TgaCodec.cs:45`、`BmpCodec.cs:42`、`QoiCodec.cs:146`、`PbmCodec.cs:68` | 公共上界公式 `width*height*(4~5)+…` 用 int 累加，而门面放行至 5 亿像素，乘积回绕为负 | 调用方按 `GetMaxEncodedSize` 请求 2 亿~5 亿像素尺寸 | 返回负上界，分配即抛异常；与实际编码口径（`IsValid` 1 亿）不一致 | [事实] 公式代码；触发尺寸 [推断] 需构造大尺寸调用验证 |
| P0-G08 | `Vp8Encoder.Setup.cs:249` | 首分区长度 `(headerLength << 5)` 写入 19 位字段，未校验 `headerLength > 0x7FFFF` | 大图（>约 6000×6000）且 B_PRED 密集时头分区超过 512 KB | 位移溢出截断，解码端按错误分区长度错位解析，`TryEncode` 仍返回 true | [事实] 写入侧无校验；触发尺寸 [推断]（需构造大图编码验证） |
| P0-G09 | `Vp8Decoder.cs:226-258` | 构造器先 `BufferPool.Rent` 三张平面，再解析分区表抛 `InvalidDataException`；调用方 finally 只 Dispose 已赋值对象 | 构造合法帧头、令 `first_part_size` 逼近载荷尾部且分区数 ≥2 的畸形 WebP | 每次约 1.5×像素数缓冲泄漏（16383² 约 400 MB），可循环触发至 OOM | [事实] 构造顺序 |
| P0-G10 | `ImageOps.cs:301` | `ResizeMode.Crop` 构造偏移视图用 `cropX * 4`，非 4 字节布局应为 `cropX * BytesPerPixel` | `ResizeToMode(Rgb24/Bgr24/Gray8, mode=Crop)` | 起点每列多偏移 1~3 字节，整行通道错位，静默错色 | [事实] |
| P0-G11 | `ImageOps.cs:344-352` | `FitIntoBox` 清零与中央偏移按 `targetWidth * 4` / `offsetX * 4` 计算，与目标布局 bpp 无关 | 非 4 字节布局走 Fit 模式 | 正常 stride 的 Rgb24/Gray8 目标被误拒；给 4 倍 stride 时内容按错误偏移写入 | [事实] |
| 已撤销 | `PixelOps.cs:642`（曾记为 Rgb48 越界写） | `hi.GetLower()` 返回 `Vector64<ushort>`（8 字节），StoreUnsafe 宽度与有效数据一致 | — | 不越界，撤销 | [更正] 与 12-04 第 1 节独立探针结论一致 |

补充说明：

- P0-G01 与 P0-G02 是本轮最优先的两个 S1：前者是写坏缓冲，后者是静默错图。二者的共同根因是「直写路径各自为政」：直写路径在加入时未复核 `OutputBytesPerPixel` 与 Orientation 两个正交维度。结构化修复见 §4.1 的 P1-1/P1-2。
- P0-G03 的根因是「写满即成功」代替了「读满即成功」：LZW 截断流在所有路径上都不应以成功收尾。修复方向是把尾段回写路径改判为 `InvalidData`，并对流耗尽路径统一返回 `Truncated/Incomplete`。
- P0-G04 与 P0-G15（§3.3，float 域预算）同属「尺寸上限口径分裂」家族；审计时建议按口径统一批处理，见 §4.2。
- P0-G08 的触发尺寸未实测构造，落档时标 [推断]。修复成本极低（写入前加一行上限校验并返回 `EncodeError`），不以证伪为由搁置；验收需包含 6000×6000 以上大图编码产物可被独立解码器解开的用例。
- P0-G10、P0-G11 与 S2-13（Resampler strip 无上限）、S2-14（旋转尺寸门禁缺失）同属 Imaging 的布局知识分裂，合并处理见 §4.1 的 P1-3。

### 3.3 S2（契约、资源与并发）

| ID | 位置 | 机制 | 影响 | 证据 |
|---|---|---|---|---|
| P1-G01 | `BufferPool.cs:118-220`（自管池记账） | `RentTier` 命中池中块时 `TierOwned` 不变；未命中且超上限时先 `+1` 再回滚 `-1`；归还时按档位长度尝试入袋并在超限时 `-1`。三条路径对同一计数器的权重不一致，长期并发池命中/归还可致漂移 | 池上限（每档 4 块）可名义失效或块被双计；无正确性影响，但破坏容量契约与诊断计数可信度 | [事实] 计数路径；漂移方向 [推断] |
| P1-G02 | `ImageCodec.Stream.cs:101-128` | 不可 seek 流按块增长：`total == buffer.Length` 时先扩容再判限，`next > limit` 即报 `DimensionTooLarge`，即使流恰在该点结束 | `MaxInputBytes` 处于 (len, 2len] 区间内且实际长度 ≤ limit 时被误拒 | [事实] |
| P1-G03 | `ImageCodec.Icon.cs:200-206,269` | 单帧 ICO/CUR 源布局要求 `stride >= width*4`，与文档承诺支持 Rgb24/Bgr24/Gray8 不符；且归一化后构造 `PixelSource` 用原始 `sourceStride` 而非 `source.Stride` | 合法三布局源必拒；带填充 Bgra32 读错 stride | [事实]（源布局契约代码）；269 行 [待复核] |
| P1-G04 | 门面 `ImageCodec.cs:377` 与 `EncodeRequest.cs:20` | `GetMaxEncodedSize` 用 `IsValidAboveDefault`（5 亿），`TryEncode*` 经 `EncodeRequest.TryPrepare` 用 `IsValid`（1 亿）；帧数组上界（Gif/Png/WebpFrames）又用 `IsValid` | 按公开上界预分配的调用方在 1 亿~5 亿像素区间得到 `DimensionTooLarge`，上界不可用 | [事实] |
| P1-G05 | `ImageCodec.Pages.cs:81-98,170-191` | `TryDecodePage` 非 Rgba32 路径直接 `DecodeAllocate` + 转换，未走 `TryPrepare` 的 16 位源拒绝判据 | 16 位 TIFF 源在此路径被静默降位，与 `TryDecodeInto/TryDecode` 的 `UnsupportedFeature` 不一致 | [事实] 路径代码；具体格式可达性 [推断] |
| P1-G06 | `Vp8Decoder.Diagnostics.cs`、`Vp8lDecoder.cs`、`ForwardDct.cs:239,253` 等 | 生产程序集内置可变静态诊断开关（65 处量级，含 `SkipQuantize`、`ForcedYModeMb`、`IgnoreCoeffProbUpdates`、多处 `Profile*`/`PhaseTrace`），其中数项改变解码语义且为进程级可变静态 | 测试/基准遗漏复位即跨调用污染；并发下竞态。属治理债务而非单点 bug | [事实] 存在性；触发概率 [推断] |
| P1-G07 | `Vp8Decoder.Reconstruct.cs:185-194` 对照 `Vp8Decoder.Predict.cs:19-45` | int16 钳位只落在 `DequantizeBlock`，融合路径 `DequantIdctAdd` 的 `Vector256.Multiply(系数, ac)` 后无 Min/Max | 畸形/极端合法流下 32 位溢出环绕成垃圾像素；标量回退与生产路径结果不一致 | [待核验] 本轮未逐行复核融合路径，代理报告行号供修复时定位 |
| P1-G08 | `GifFrameReader.cs:157-158` | `frames.Add` 在单个帧的 LZW 解码完成前已执行；`TryEnumerateFrames` 返回 false 时集合残留部分帧 | 调用方可能把部分帧当作结果消费 | [事实]（代理报告，本轮未回读该文件） |

说明：P1-G01 的计数漂移方向未实测（需并发借还压力探针），落档为 [推断]；即便方向不成立，「三条路径权重不一致」本身已违反单一记账口径，仍需统一。

### 3.4 S3（边界缺口与错误分类）

| ID | 位置 | 问题 | 证据 |
|---|---|---|---|
| P2-G01 | `ImageCodec.cs:140-144` 及 `DecodeRequest.cs`、`TryEnumerateFrames`、`TryReadAnimationInfo`、`TryReadMetadata`、`TryReadPageCount` | 输入长度超限统一映射 `DimensionTooLarge`，与错误分类（资源错误 vs 输入错误）及「空输入 = Truncated」口径冲突 | [事实] 映射代码 |
| P2-G02 | `ImageCodec.Pages.cs:21-55` | `TryReadPageCount` 注释称 `MaxEdge/MaxPixels` 照常生效，实际未传入解析，仅 `MaxInputBytes` 在门面校验 | [事实] |
| P2-G03 | `ImageCodec.cs:319-354`（`TryDecodeCoreFloat`） | float 解码入口未做 `options.CancellationToken` 检查；能否取消取决于各 codec 内部是否检查 | [事实] 入口；codec 内检查情况 [待核验] |
| P2-G04 | `ImageCodec.Encode.cs:98-105,142-149,205-212` | GIF/APNG/WebP 帧编码只校验 `Pixels.Length`，不校验 `AnimationFrame.Width/Height` 与画布一致 | [事实] |
| P2-G05 | `ImageCodec.Stream.cs:101-128` | 限额检查在读后判累积量，单次 `Read` 可多读一块越过 `MaxInputBytes` 后才拒（与 P1-G02 同批修复） | [事实] |
| P2-G06 | `PngDecoder.Decode16.cs:32-42,107-118` | Gray8/16 直写路径绕过 `MaxWorkingSetBytes`（与 P0-G15 float 同族，口径统一时一并处理） | [事实] |
| P2-G07 | `ImageCodec.Encode.cs:386-393`（`LastEncodeWarnings`） | 动画帧编码早期校验失败时未写入 `_lastEncodeWarnings`，返回上一次调用的警告值 | [事实] |
| P2-G08 | `DecodeOptions.cs:141-165` | `Equals/GetHashCode` 用原始字段而非生效值：`default` 与显式 `MaxEdge=65535`、`MaxInputBytes=int.MaxValue` 不等 | [事实] |
| P2-G09 | `ImageCodec.cs:212-245`（EnrichInfo）、`FormatDetector` 多处调用 | 每次解码重扫 Orientation/ICC（与 codec 解析重复）；单次入口内 `FormatDetector.Detect` 重复调用 3~5 次 | [事实]；量化影响 [推断]，见 §4.1 P1-2 |
| P2-G10 | `TiffParser.cs:190`（标签字典）、`:203`（BigTIFF next IFD） | 重复标签静默覆盖（字典后写胜）；BigTIFF `nextIfd` 由 `ReadInt64` 截断为 int | [事实] |
| P2-G11 | `ImageOps.cs:52`、`Resampler.cs:120-124` | `destinationWidth*sourceHeight > MaxPixels` 代理判据误杀合法目标且不校验 dest MaxEdge；源过短返回 `DestinationTooSmall` 与恒等路径 `InvalidArgument` 不一致 | [事实]（代理报告，行号供定位） |
| P2-G12 | `Compositing.cs:118-121` 与 `ImageOps.Composite.cs:122` | 遮罩语义文档自相矛盾（「全白保留 source」vs 代码「白→遮罩层」）。以代码为准修文档 | [事实] |
| P2-G13 | `OrientationTransform.cs:11` | 注释承诺可原位重排，case 2/3/4 在 `source==destination` 时先写后读破坏未读数据。当前调用方都传独立缓冲，属潜在契约 | [事实] |

### 3.5 S4（质量与重复）

| ID | 位置 | 问题 | 证据 |
|---|---|---|---|
| G19 | `PbmCodec.cs:353-362` | 十进制解析守卫 `accumulator > int.MaxValue/10` 后 `accumulator*10+9` 仍可能溢出为负，靠下游范围兜底 | [事实] |
| G20 | `BmpCodec.Rle.cs:47,79,117,151` | RLE 解码逐像素 `destination.Slice`，边界检查与引用传递全在热路径 | [事实]（代理报告） |
| G21 | `Vp8Decoder.cs:90,235`、`Vp8Decoder.Diagnostics.cs:87-91` | 死状态 `_mbHasCoefficients`、两份 `Predict8`、四处重复的 Clamp/Avg；环路滤波级别计算两遍且注释与代码矛盾 | [代理报告]，代码注释 [事实] |
| G22 | `Vp8Encoder.Pass.cs:175`、`Macroblock.cs:138`、`Pass.cs:108` | 色度只试算模式 0..2（TM 永不参与）；I16 代价混入占位 UV 代价、B_PRED 代价不含 UV，RD 口径不对等 | [代理报告] |
| G23 | `Vp8Encoder.cs:69,79` | 编码失败时 `bytesWritten` 回填内部上界缓冲长度而非实际所需长度 | [代理报告] |
| G24 | `Quantizer.cs:50-135`、`TgaCodec.cs:196,371-377`、`BmpCodec.cs:268`、`QoiCodec.cs:105-110` | 少色快路径忽略 `PaletteColors/Dither`；TGA 16 位 1 位 alpha 被吞为不透明；BMP 16 位掩码 alpha 的 Info 误报；QOI 超长 RUN 静默截断 | [代理报告]，部分 [事实] |

说明：S4 中代理报告的条目（G19~G24）在本文件只做登记，实施前需逐条回源码复核后再立项（见 §5.6 的任务）。

## 4. 架构问题与结构性优化方案

### 4.1 结构性重构（六项）

| ID | 问题 | 结构性改法 | 预期收益 | 验证方式 |
|---|---|---|---|---|
| P1-1 | 所有单帧编码器先写内部租池缓冲，再 `Ensure` + 整块 CopyTo（JpegEncoder、PngEncoder、GifCodec.Encode、Vp8lEncoder 两遍、TiffCodec/ExrCodec）。Webp 动画与 Tiff 部分路径已支持直写，模式未统一 | `destination.Length >= GetMaxEncodedSize` 时直接编码到 destination；容量不足才回落内部缓冲（Webp 动画已有该形态，推广为统一约定） | 省一次完整输出 memcpy 与一次内部缓冲租借；10 MB 级输出 [推断] 省 5%~15% 编码耗时与等量峰值。证据等级 [推断]，需 `--alloc` 对照实测后定档 | 预分配上界缓冲的基准与 `--alloc` 指标对照 |
| P1-2 | `TryDecode` 的 Orientation 用 `GC.AllocateUninitializedArray` 重分配整图；16 位/非 Rgba32 再 `ConvertAllocate`（峰值 2~3 倍）；`TryDecodeInto` 中转路径每调用租整图 + 方向 scratch 再租一次 | 方向变换直接写 destination（对 Rgba32 目标）或旋转进池 scratch 后单遍转出；16 位/非 Rgba32 与方向合并为一次转换，不再串联两次整图分配 | 峰值从 2~3× 降到 1×；[推断] 大图峰值内存降一个档位。证据 [推断]，数值需基准确认 | 大图解码峰值内存基准 + 像素逐字节一致 |
| P1-3 | Imaging 布局知识五处分散（PixelFormatInfo、Filters.Layout、Compositing/Convolution 局部偏移、Affine/Rotator 硬编码 4、Resampler.Scalar 只认 bpp）；能力口径三套（`EnsureGeometry`、`EnsureFilterBuffers`、Rotate/Affine 两套） | 单一 `Layout` 贯穿全部内核并提供 bpp；入口统一 `EnsureLayout(op, format)` 能力表；12 个逐像素滤镜改为泛型布局特化一份源码，消除快/慢双实现漂移 | 消除 P0-G10/G11 同族的硬编码 4 类缺陷；Bgra32 走专用路径 [推断] 15%~25% | Layout 等价测试矩阵 + `filters-bgra` 键 |
| P2-G09 | EnrichInfo 每次解码重复扫描方向与 ICC；单入口 `Detect` 重复 3~5 次 | 让 codec 在解析阶段填充 `ImageInfo.Orientation/HasIccProfile`（字段已存在但被门面覆盖），门面不再重扫；`Detect` 结果随请求传递一次 | 容器遍历减少一份；[推断] 开销为常数级但对大文件 InfoOnly 路径明显 | InfoOnly 耗时与文件长度脱钩回归 |
| 共性 | 六格式调色板查表/展开三处重复、行序翻转重复、位打包展开与 PixelOps 的 1 位表重复、GIF 内部静态解码与帧读取双实现 | 调色板展开、行序翻转、位解包下沉 `Core/PixelOps` 单一实现（`IndexToRgba` 一类），格式层只做容器与填充；GIF 抽 `GifBlockWalker/GifIndexExpand` | 消除语义漂移源（两份 palette 表零填充 alpha 不一致）；[推断] 无直接吞吐收益，主要是可维护性 | PixelOps 等价测试 + 六格式像素对拍 |
| 共性 | 池化双轨：`BufferPool`（ArrayPool ≤1 MB + 4 MB/16 MB 两档）与 Vp8lEncoder/PngEncoder 各自的 `LargePool`（64 MB×2）并存；`NormalizeSource` 绕过 BufferPool 取 ArrayPool；大缓冲走直分配不回收 | 大缓冲统一入 BufferPool 档位（增加 64 MB 档），`LargePool` 退役；`NormalizeSource` 统一走 BufferPool。注意 12-04 P1-F07 已登记「4K 上界约 66 MB 超出 16 MB 档」，本项与之同批实施 | 池命中率与峰值可观测；[推断] 4K 编码每轮省 66 MB 级 GC 分配（与 P1-F07 同一收益，不重复计） | `BufferPool.OverflowRentals` + 4K 分配基线 |

### 4.2 尺寸口径统一（与 P0-G04、P0-G15、P1-G04 同批）

现状是三套口径并存：解析层 `IsValidAboveDefault`（5 亿像素）、门面 `Options.IsValid`（默认 1 亿）、`MaxWorkingSetBytes` 仅在 byte 域生效。结构性改法：所有入口统一经 `DecodeOptions.IsValid` 生效上限（`AllowAboveDefaultPixels` 显式放开时取 `MaxPixels`、未显式取 5 亿）；`MaxWorkingSetBytes` 扩展到 float 域与 PNG16 分配路径，估算口径与 byte 域同一公式（像素缓冲 + 行缓冲 + 格式内部状态）。预期：消除 P0-G04 的绕过路径与 P0-G15 的 8 GB 分配；上界 API 与编码入口同口径。验证：`DecodeLimitsTests` 扩展至 float 域与 16 位分配路径 + 500M~1 亿区间对账用例。

### 4.3 诊断状态收敛（P1-G06 的结构性收口）

生产程序集内的 65 处诊断/探针开关改为三档：

1. 编译期门控：纯诊断计时类（`Profile*`、`PhaseTrace`、`Trace`）改为 `#if DEBUG` 或 `[Conditional]`，Release 构建物理不存在。
2. 调用级上下文：需要跨帧对比的开关（如 `SkipQuantize`、滤波级别）改为方法参数或只读配置对象，不再用可变静态。
3. 线程静态隔离：保留的线程复用缓冲统一登记上限（容量只增不减的 scratch 需设硬顶，见 §5.6 观察项）。

验证：新增架构测试断言产品程序集无 `internal static bool/int` 可变诊断字段（白名单除外）；并发探针两线程不同开关互不干扰。

### 4.4 性能方向（按根因分类，非承诺数值）

下表只列本轮源码可证的数据流重复与串行点；预期量级均为 [推断]，立项前必须先过沙盒判据（段级 ≥1.3× 且出噪声带，沿用 12-04 的退出判据）。

| 类 | 位置 | 根因 | 方向 | 证据 |
|---|---|---|---|---|
| 数据流重复 | GIF 编码全图三遍（透明扫描→量化统计→像素映射） | 三段独立全图扫描 | 合并为一次扫描（带早退） | [推断] 10%~20%（代理报告，未实测） |
| 数据流重复 | `Vp8lEncoder` 双遍标记（稀疏/稠密）与 High 第三遍全量搜索 | 每遍整图重扫 | High 默认关（已有 effort 分档）；峰值见 §5.6 | [事实] 形态 |
| 串行依赖 | `Vp8BoolDecoder` 每 bit 字段读写 + 分支化归一化 | 状态在内存字段而非寄存器 | 32 位 value 窗口进 ref struct 局部变量，归一化分支化（段占比 89% 系数段内） | [推断] |
| 分配与池化 | `JpegScaledDecoder` 每调用 `new byte[]` 平面；`Vp8lEncoder` 每 B_PRED 宏块 `new byte[16]` | 热路径新分配 | 池化平面与子模式数组（与 P1-F03 同批评估） | [事实] 分配点 |
| 分支/形态 | `TgaCodec`/`BmpCodec` 每像素 `switch(bpp)`；GIF 展开每行重复分支 | 未按形态预计算分派 | 按 bpp 拆循环（与 §4.1 布局收敛同批） | [事实] |
| SIMD/布局 | `PixelOps.IsOpaque` 无条件 Vector256（ARM64 双 Vector128 模拟）；`SimdCaps` 缺字节 shuffle 可用性位 | 能力位只有 x86 侧 | `SimdCaps` 补 `ByteShuffle` 位（AdvSimd/Ssse3 任一），内核按位分档 | [事实] |
| 算法级 | `WuQuantizer` Nearest 为 O(pixels×colors)（4000² 约 30 亿次距离） | 逐像素全色扫 | 32³ 颜色 LUT 后 O(pixels) | [事实] 复杂度；[推断] 100× 量级（需实测） |

### 4.5 明确不做（本轮复核确认）

| 方向 | 依据 | 登记 |
|---|---|---|
| PNG inflate 与反滤波行级融合 | 台账已有融合证伪（摘要成本抵消，含 Scripted 测） | 不重开；除非先独立证明 CRC 去留或带宽墙形态改变 |
| TIFF 平铺单遍压缩 | BL-140：1.0064 噪声带内 | 不重开 |
| CRC 与 inflate 合并（仅合并） | 台账：合并只省一次内存读取，数据本在 L2 | 不重开 |
| VP8L 减绿与末尾换序融合、装载原语共享、PNG 16 位 LUT | BL-143 / BL-142 / BL-144 已证伪（各自形态） | 不重开；减绿单独向量化走 12-04 F18 沙盒 |

## 5. 任务清单（条目级验收细节；执行顺序与最优路径以 §12 为准）

任务前缀 `T-G`。S/M/L 为工作量粗估（S ≤ 半天，M 数天，L 一周以上）；每批完成统一全仓验证（`verify` 门禁九项）后可提交，提交信息含编号。

### 5.1 第 1 批：正确性收口（S1）

| 任务 | 内容 | 文件 | 验收 | 量 |
|---|---|---|---|---|
| T-G01 | ScaleDenom 直写布局修复：当批门控（非 Rgba32 + ScaleDenom 时回退 RGBA 中转）先行；写出布局扩展随 T-G22 管线统一一并做（见 §11 D1） | `JpegScaledDecoder.cs`、`JpegCodec.cs`、`ImageCodec.cs` | 新增 Rgb24/Gray8 × ScaleDenom 2/4/8 参数化用例：像素与整图路径逐字节一致，无异常逃逸 | M |
| T-G02 | 非 Rgba32 直写路径的方向处理：直写入口统一加 `!ShouldApplyOrientation` 前置，或在收尾阶段以 orientation 变换收口 | 门面 `ImageCodec.cs`、`ImageCodec.Png16.cs` | Orientation 5..8 × (Gray8/Rgb24/16 位布局) 锁定测试，宽高互换与像素一致 | M |
| T-G03 | GIF LZW 尾段回写判失败：尾段不足报 `Incomplete/Truncated`，去掉「写满即成功」 | `LzwDecoder.cs` | 构造超长 LZW 流用例：返回失败错误码而非成功；正常流逐字节一致 | S |
| T-G04 | GIF 帧尺寸口径统一：帧矩形与画布共用 `options.IsValid`；`PooledBuffer` 尺寸改 long 推导后校验 int 上限 | `GifCodec.Decode.cs`、`GifFrameReader.cs` | 1×1 画布 + 500M 帧用例在默认 options 下被拒且不分配大缓冲 | S |
| T-G05 | GIF 动画编码语义：帧差前对前帧做确定性快照（独立缓冲）；含透明变化时强制 `disposal=2` 或写整画布 | `GifCodec.EncodeAnimation.cs` | 「先红后全透明」与「共享缓冲多帧」两用例往返逐像素一致 | M |
| T-G06 | ICO 32 位 alpha 全零回退 AND 掩码（掩码置位为透明、未置位为不透明） | `DibEntryDecoder.cs` | 32 位 alpha 全零 + AND 掩码用例：可见区域 alpha=255；含正常 alpha 图不回归 | S |
| T-G07 | 上界公式 long 化并与 `EncodeRequest.TryPrepare` 同口径（见 §4.2） | `TgaCodec.cs`、`BmpCodec.cs`、`QoiCodec.cs`、`PbmCodec.cs` | 2 亿像素尺寸调用 `GetMaxEncodedSize` 不回负；上界与编码限值对账用例 | S |
| T-G08 | VP8 首分区长度上限校验：`headerLength > 0x7FFFF` 返回 `EncodeError` | `Vp8Encoder.Setup.cs` | >512 KB 头分区图（≥6000×6000）编码产物可被独立解码器解开 | S |
| T-G09 | VP8 构造期平面两阶段构造（先全量校验再租平面）或构造内捕获归还 | `Vp8Decoder.cs` | 畸形分区表循环 100 次后 `BufferPool.OutstandingBytes` 无增长 | S |
| T-G10 | Imaging 硬编码 4 修复：Crop/Fit 偏移统一取 `BytesPerPixel`；UnsharpMask 灰度单通道特化 | `ImageOps.cs`、`Convolution.cs` | Rgb24/Bgr24/Gray8 × Crop/Fit/UnsharpMask 像素对拍用例（此前只有 Rgba32） | M |
| T-G11 | Blend alpha 改 source-over（`ao = as + ab*(1-as)`，颜色按预乘公式） | `Compositing.cs` | 半透明 base/top 数值用例（200/100 → 222）+ 下游合成一致 | S |

### 5.2 第 2 批：契约与口径统一

| 任务 | 内容 | 文件 | 验收 | 量 |
|---|---|---|---|---|
| T-G12 | float 域与 PNG16 分配路径补 `MaxWorkingSetBytes`（与 byte 域同一估算公式） | `DecodeRequest.cs`、`ImageCodec.Png16.cs` | float 域预算测试 + PNG16 预算测试 | S |
| T-G13 | `TryDecodeCoreFloat` 入口取消检查（与 byte 域对称） | `ImageCodec.cs` | 预取消令牌 float 解码返回 `Cancelled` | S |
| T-G14 | BufferPool 记账统一：命中/超限回滚/驱逐三路径同一权重；外来数组入池的 Release 行为登记（当前静默入池，见 P1-G01 说明） | `BufferPool.cs` | 并发借还压力探针：`TierOwned` 与实际块数逐档相等；`OverflowRentals` 不漂移 | M |
| T-G15 | 流式上限：不可 seek 扩容改 `min(limit, next)` 并允许读满判 EOF；限额在增长前校验 | `ImageCodec.Stream.cs` | 精确长度恰等于缓冲的不可 seek 流用例 + `MaxInputBytes=len-1` 用例 | S |
| T-G16 | 编码上界口径统一（与 T-G07 同批）：`GetMaxEncodedSize*` 与 `TryEncode*` 同一 `IsValid` 口径 | `ImageCodec.cs`、`EncodeRequest.cs` | 1 亿~5 亿像素区间对账用例 | S |
| T-G17 | `TryDecodePage` 非 RGBA 路径复用统一预检（16 位源拒绝与容量校验同 TryDecode 一致） | `ImageCodec.Pages.cs` | 16 位 TIFF 页的 Rgb24 解码返回 `UnsupportedFeature`（与主路径一致） | S |
| T-G18 | 输入超限错误分类统一：`IsInputLengthValid` 失败映射 `DimensionTooLarge`→ 依 `DecodeError` 语义区分资源/输入错误 | `DecodeRequest.cs`、门面各入口、§3.4 P2-G01/G02/G03/G04 | 错误分类矩阵测试（空输入/超限/尺寸三类） | M |
| T-G19 | `TryReadPageCount` 真正应用 `MaxEdge/MaxPixels`（传入解析或门面预检），注释与行为一致 | `ImageCodec.Pages.cs` | 超限 TIFF 页数查询返回对应错误码 | S |
| T-G20 | `LastEncodeWarnings` 在所有失败路径写入（门面入口统一赋值） | `ImageCodec.Encode.cs` | 早期参数失败后 `LastEncodeWarnings` 为本轮值 | S |
| T-G21 | `DecodeOptions` 等价性按生效值比较 | `DecodeOptions.cs` | `Default` 与显式等值实例 `Equals` 为真用例 | S |

### 5.3 第 3 批：结构与性能

| 任务 | 内容 | 文件 | 验收 | 量 |
|---|---|---|---|---|
| T-G22 | 单遍解码输出管线（§4.1 P1-1/P1-2 合并）：`TryDecode` 按布局分配直写；方向与布局转换融合单遍；EnrichInfo 改由 codec 填充（P2-G09 一并） | 门面、`FacadePost.cs`、各 codec 行写出 | 三入口（TryDecode/TryDecodeInto/Region）同输入输出逐字节一致；大图峰值内存对照；`DecodeOverwriteTests` 扩展矩阵 | L |
| T-G23 | Imaging 布局收敛（§4.1 P1-3）：单一 Layout + 能力表；12 滤镜泛型特化；Bgra32 专用路径 | `Imaging/` 全域 | Layout 等价矩阵；`filters-bgra` 键出带；四模式 (Stretch/Crop/Fit/Fill) × 三布局像素对拍 | L |
| T-G24 | 池体系统一（§4.1 共性）：三套池合并；`NormalizeSource` 统一走 BufferPool；与 12-04 P1-F07 同批 | `BufferPool.cs`、`Vp8lEncoder.cs`、`PngEncoder.cs`、`ImageCodec.SourceLayout.cs` | `OverflowRentals` 与 4K 分配基线对照；无 `LargePool` 残留符号 | M |
| T-G25 | TIFF TIFFFusion 方向按 §4.5 登记（不实施）；JPEG 编码直写（P1-1 的 JPEG 部分，依赖 T-G22 的 Ensure 约定稳定后并入） | — | — | — |
| T-G26 | GIF 编码三遍合并（§4.4 数据流重复行） | `GifCodec.Encode.cs`、`Quantizer.cs` | GIF 编码段级 A/B；产物哈希一致 | M |
| T-G27 | WuQuantizer LUT（§4.4 算法级行）：32³ 颜色 LUT 后 O(pixels) | `WuQuantizer.cs` | 大图量化计时出带；调色板逐字节一致可用语料须说明 | M |

### 5.4 第 4 批：诊断状态收敛

| 任务 | 内容 | 文件 | 验收 | 量 |
|---|---|---|---|---|
| T-G28 | 诊断开关三档收敛（§4.3）：纯计时类编译期门控；语义类改调用参数；新增架构门禁断言产品程序集无可变诊断静态 | 全 `src/` | 门禁脚本检出当前 65 处；收敛后归零（白名单登记） | L |

### 5.5 第 5 批：质量清理（先复核再立项）

| 任务 | 内容 | 文件 | 验收 | 量 |
|---|---|---|---|---|
| T-G29 | S4 逐条回源码复核后立项：G19（PBM 解析守卫）、G20（BMP RLE Slice）、G21（VP8 死状态/双份 Predict8）、G22（VP8 色度 TM 与 RD 口径）、G23（VP8 失败回填）、G24（Quantizer 少色、TGA 16 位 alpha、BMP Info、QOI RUN） | 对应文件 | 每条附复核结论（成立/不成立/已修）；成立者补缺陷任务，不成立者登记关闭 | M |

### 5.6 观察项（不立项，登记触发条件）

| 项 | 内容 | 触发条件 |
|---|---|---|
| O1 | Resampler strip 硬顶（当前可达数百 MB，见 P0-G15 同族的 R 系列） | 出现宽高比极端下采样的真实语料或探针命中 >64 MB strip |
| O2 | ThreadStatic scratch 驻留上限（Vp8lEncoder `_scratchCache`、PNG LUT 等） | 线程池长驻进程的内存剖面显示单线程 >128 MB 驻留 |
| O3 | VP8L 解码与 EXR 解码剩余深读（§1.2 覆盖外） | 下一轮审计或相关格式新增特性时补齐 |

## 6. 执行顺序与里程碑

| 批次 | 内容 | 依赖 | 提交形态 |
|---|---|---|---|
| 第 1 批（T-G01~T-G11） | S1 正确性收口 | 无（T-G10/T-G11 可与第 3 批 Layout 收敛合并，但先修正确性） | 按任务逐个提交，每提交含锁定测试 |
| 第 2 批（T-G12~T-G21） | 契约与口径统一 | 第 1 批（T-G16 依赖 T-G07） | 按任务逐个提交 |
| 第 3 批（T-G22~T-G27） | 结构与性能 | 第 1、2 批完成（T-G22 是 T-G01/T-G02 的结构性根治，T-G24 依赖 BufferPool 记账修正 T-G14） | T-G22 单独大提交；其余按任务 |
| 第 4 批（T-G28） | 诊断状态收敛 | 第 3 批（开关引用点随结构改动变化） | 单独大提交，含门禁 |
| 第 5 批（T-G29） | S4 复核与清理 | 第 1~3 批 | 逐条提交 |

里程碑：每批全仓验证（`verify` 九项门禁）全绿后打批标记；第 1 批完成后发布事实源更新（12-03 第 10 节与 12-04 第 11 节追加本文件任务状态指针，不改写旧结论）。

## 7. 验收与门禁

| 项 | 方法 |
|---|---|
| 像素正确性 | 每条 S1 附构造输入 + 预期错误码或像素一致性断言；大图类（P0-G08）附独立解码器往返 |
| 全写不变量 | `DecodeOverwriteTests` 按「格式 × 布局（Rgba32/Rgb24/Gray8 + 16 位）× ScaleDenom × Orientation」扩展矩阵；预填充哨兵 0xCC 与 0x00 双跑 |
| 分配面 | `BufferPool` 计数对照（借还平衡、驻留档位）；大图用例断言分配上限 |
| 内存安全回归 | 新增畸形语料目录（截断/超长/越界计数类）经 `Robustness` 路径不抛非预期异常（`ArgumentOutOfRangeException`/`IndexOutOfRangeException` 逃逸视为失败） |
| 性能 | 结构项（T-G22/T-G23/T-G26/T-G27）先沙盒判据（段级 ≥1.3× 且出噪声带）再接入；接入后同批 A/B 判定（沿用基线表口径，不引跨批绝对值） |
| 文档同步 | 本文件任务完成时回填状态；`perf-falsified-index.json` 与台账计数在本文件收尾时同步（若新增证伪） |

## 8. 风险与裁决点

| 项 | 风险 | 裁决 |
|---|---|---|
| T-G05（GIF disposal） | 改 disposal 语义影响既有用户对动画产物的字节预期 | 以解码端正确性为准（严格解码器行为），接受产物变化；在变更日志登记 |
| T-G11（source-over alpha） | 数值变化影响以旧公式为契约的下游合成调用方 | 以 source-over 标准公式为准；旧行为与注释矛盾是缺陷，按缺陷修复处理 |
| T-G22（单遍管线） | 触及全部格式行写出，回归面最大 | 分格式分批接入，每格式独立矩阵测试通过后提交；任一格式回退不阻塞其他格式 |
| T-G28（诊断收敛） | 探针/沙盒依赖现有开关名 | 先登记开关清单与替代参数，再迁移；门禁白名单只作过渡 |

## 9. 红队复核记录（第三轮）

| 复核点 | 结论 | 落点 |
|---|---|---|
| S1 是否含已在 HEAD 修复者 | 12-04 P0-F01/F02 已修复且本文件已剔除；其余 S1 逐条回源码确认仍在 `3a6dc0d` | §2.1、§6.1 同步注记 |
| Rgb48 越界误报 | 已撤销并与 12-04 第 1 节探针结论对齐 | §3.2 末行 |
| 台账证伪方向是否被重新立项 | inflate 融合、TIFF 单遍、VP8L 融合均未列入正文，仅 §4.5 登记 | §4.5 |
| 代理报告与主读结论冲突 | 以主读回源码为准；P1-G07/G08、G20~G24 标 [待核验] 或 [代理报告]，实施前复核 | §3 各表 |
| 行号漂移 | 行号为 `3a6dc0d` 快照；文首声明以符号名定位、修复前核对 HEAD | 文首锚点声明 |

## 10. 维护

- 本文件为第三轮审计的单一交付载体；后续实施状态回填到本节，不另起第四份「方案」文件（除非新一轮审计）。
- 新增证伪同步 `perf-falsified-index.json` 与台账计数；新增缺陷续号 `P0-G##` / `P1-G##` 顺延，不复用已撤销编号。
- 本轮结论的证据（构造输入、探针脚本）随任务提交同批入库，不单独保留临时产物。

## 11. 决策论证（最优方案的取舍依据）

本节给出 §5 任务背后的关键取舍。每条给出推荐、备选与一锤定音的判据；证据等级与文首一致。

### D1（T-G01）：缩放解码布局——当批门控 + 管线统一扩展，不立即扩 ScaledDecoder

现状：`JpegScaledDecoder` 恒写 RGBA8，而门面直写路径按 3/1 B/像素校验。备选有两条：(a) 立即给 ScaledDecoder 增加目标布局参数（Rgb24/Gray8 直写），(b) 当批门控回退中转（非 Rgba32 时走既有 RGBA 中转 + 转换），写出布局扩展随 T-G22 单遍管线统一做。

推荐 (b)。判据：ScaledDecoder 是低频路径（仅 ScaleDenom>1 请求），保持单一 RGBA 写出形态可避免在管线重构前再引入一套双布局维护面；当批门控的正确性成本为零（结果字节正确，只是多一次转换），而 (a) 的收益只在管线统一后才有意义。代价：Scalededon 非 RGBA 直写在管线合并前多一次转换往返，属可接受的过渡形态，T-G22 完成后消失。风险：门控条件必须同时覆盖 `TryDecodeInto` 的 Rgb24/Gray8 两条直写和 `TryDecode` 分配路径（分配路径已正确，无需改动）。

### D2（T-G02）：方向处理统一收口到直写入口，不在 codec 内各自支持 Orientation

推荐：所有直写入口统一加 `!ShouldApplyOrientation` 前置；方向变换只经门面单遍管线收口（T-G22）。判据：Orientation 语义是门面级能力（能力表已声明），下沉到各 codec 会在 9 个格式重复 5..8 互换逻辑，与 §4.1 的单点布局收敛方向相反。此决策的直接后果：直写快速路径在 ApplyOrientation 打开且方向非恒等时自动失效，这是正确性优先的显式取舍，性能路径保留在默认关闭场景。

### D3（T-G05）：GIF 动画透明语义——快照拷贝 + disposal=2 或全画布回退，不改帧差为增量编码

静态图编码路径（`GifCodec.Encode`）不涉及 disposal，问题只在动画帧差。推荐：帧差前对前帧做独立缓冲快照（拷贝一份），且差异矩形含「不透明变透明」像素时该帧强制写全画布或置 `disposal=2`。备选「帧差只跳过透明变化像素、其余保留」会改变已发产物字节且仍需逐像素回滚判断，复杂度更高、收益仅在体积。判据：动画正确性 > 体积；全画布回退只在透明翻转帧触发，常见不透明动画不受影响。

### D4（T-G07/T-G16 与 §4.2）：尺寸口径统一到 `Options.IsValid`，不保留 5 亿像素的解析层口径

推荐统一：所有入口以 `Options.IsValid`（默认 1 亿，显式放宽时 `MaxPixels`/5 亿）为生效上限；`GetMaxEncodedSize*` 与 `TryEncode*` 同口径；帧/页/token 的子尺寸校验复用同一函数。动机：12-04 P1-F07、P0-G04、P0-G15 是同一病灶（口径分裂）的三处表现，逐点补上限只会继续漂移。代价：接纳 1 亿~5 亿像素输入的旧用法会被拒——但该用法当前在 `TryEncode*` 已被拒（`IsValid`），统一口径只是把上界 API 的误导一并纠正，无兼容性回退。

### D5（T-G24）：池体系统一保留大缓冲档，不简单退役 LargePool

12-04 P1-F07 已登记「4K 上界约 66 MB 超出 16 MB 档导致直分配」，结论为统一增大档位而非维持双轨。推荐：BufferPool 增加 64 MB 档并保留 128 MB 直分配上限，Vp8lEncoder/PngEncoder 的 `LargePool` 退役，并入 BufferPool。判据：双轨池的代价是容量不可观测、跨格式复用为零；统一后 4K 载荷命中池档直接消除 P1-F07 的 66 MB/轮分配。须与 T-G14 记账统一同批（同文件），否则新档位会继承漂移。

### D6（T-G28）：诊断状态收敛分三档，纯计时类编译期门控而非线程静态保留

全量保留 ThreadStatic 的替代方案否决：语义可变开关（`SkipQuantize`、`ForcedYMode*`、`IgnoreCoeffProbUpdates`）在任何线程模型下都存在遗漏复位污染，ThreadStatic 只缩小爆炸半径。推荐：纯计时类（`Profile*`、`PhaseTrace`、`Trace`）改为 `#if DEBUG`/`[Conditional]`，Release 物理不存在；语义类改调用参数（集中到一个只读配置对象）；仅真正需要跨调用复用的缓冲保留 ThreadStatic 并登记硬顶。65 处开关的逐条登记表是 T-G28 的前置交付物，白名单只是过渡期豁免，不作终态。

## 12. 最优执行路径与任务清单（执行权威）

执行顺序的唯一权威是本节；§5 是条目级验收细节。排序原则：先堵漏（S1 单点，低风险），再统一口径（低风险、可回退），最后结构收口（高收益、高回归面，单独立项）。每项保持可勾选状态，完成后就地划销并在提交信息引用编号。

### 里程碑 M1：S1 正确性收口（对应 §5.1，低风险单点修复）

- [ ] T-G01 ScaleDenom 直写门控回退（§11 D1）：`JpegScaledDecoder`/`JpegCodec`/`ImageCodec`
- [ ] T-G02 非 Rgba32 直写方向前置门控（§11 D2）：门面与 `ImageCodec.Png16`
- [ ] T-G03 GIF LZW 尾段回写改判失败：`LzwDecoder`
- [ ] T-G04 GIF 帧尺寸口径 + int 乘法 long 化：`GifCodec.Decode`、`GifFrameReader`
- [ ] T-G05 GIF 动画快照 + disposal 语义（§11 D3）：`GifCodec.EncodeAnimation`
- [ ] T-G06 ICO 32 位全零 alpha 回退 AND 掩码：`DibEntryDecoder`
- [ ] T-G08 VP8 首分区 19 位上限校验：`Vp8Encoder.Setup`
- [ ] T-G09 VP8 构造期两阶段构造/捕获归还：`Vp8Decoder`
- [ ] T-G10 Imaging 硬编码 4 修复（Crop/Fit/UnsharpMask 特化）：`ImageOps`、`Convolution`
- [ ] T-G11 Blend alpha 改 source-over 数值用例同批：`Compositing`
- [ ] T-G12 float 域 + PNG16 补 `MaxWorkingSetBytes`：`DecodeRequest`、`ImageCodec.Png16`

退出判据：上述构造输入的参数化用例全绿；`DecodeOverwriteTests` 新增矩阵（布局 × 方向 × ScaleDenom）通过；无非预期异常逃逸。

### 里程碑 M2：数值与口径统一（对应 §5.2 低风险批）

- [ ] T-G07 上界公式 long 化 + 与 `TryPrepare` 同口径（§11 D4，§4.2）
- [ ] T-G13 `TryDecodeCoreFloat` 入口取消检查
- [ ] T-G15 流式限额在增长前校验（与 P1-G02 同批）
- [ ] T-G16 编码上界口径统一（依赖 T-G07）
- [ ] T-G17 `TryDecodePage` 非 RGBA 路径复用统一预检
- [ ] T-G19 `TryReadPageCount` 真正应用 MaxEdge/MaxPixels
- [ ] T-G20 `LastEncodeWarnings` 全路径写入
- [ ] T-G21 `DecodeOptions` 按生效值等价
- [ ] T-G18 输入超限错误分类统一（依赖错误码语义裁决，先行登记再改）

### 里程碑 M3：记账与池体系（对应 T-G14、T-G24，须同批）

- [ ] T-G14 BufferPool 记账统一（三路径同权重）+ 并发借还压力探针
- [ ] T-G24 池统一：新增 64 MB 档，退役 Vp8l/Png 两处 `LargePool`，`NormalizeSource` 统一走 BufferPool（与 12-04 P1-F07 同批）

退出判据：`TierOwned` 逐档与实际块数相等；`OverflowRentals` 不漂移；4K 分配基线对照 12-04 P1-F07 改善。

### 里程碑 M4：单遍解码管线（对应 T-G22，单独大提交）

- [ ] T-G22-a `TryDecode` 按布局分配直写（分配路径不再固定 RGBA8）
- [ ] T-G22-b 方向与布局转换融合单遍（替 `ApplyOrientation` + `ConvertAllocate` 两次整图）
- [ ] T-G22-c EnrichInfo 改由 codec 填充 Orientation/HasIccProfile，`Detect` 一次传递（P2-G09）
- [ ] T-G22-d ScaledDecoder 目标布局接入（在 T-G01 门控之上，替换为真直写）

约束：分格式分批接入，每格式矩阵测试（布局 × 方向 × ScaleDenom）通过后提交；任一格式回退不阻塞其他格式。退出判据：三入口同输入输出逐字节一致；峰值内存较基线下降可测。

### 里程碑 M5：Imaging 布局收敛（对应 T-G23）

- [ ] T-G23-a 单一 `Layout` 贯穿（消除五处分散与硬编码）
- [ ] T-G23-b 12 滤镜泛型布局特化一份源码，删快/慢双实现
- [ ] T-G23-c 旋转/仿射补尺寸门禁（与 §4.2 同口径）

退出判据：四模式 × 三布局像素对拍全绿；`filters-bgra` 键出带。

### 里程碑 M6：诊断收敛与性能结构项（对应 T-G28、T-G26、T-G27）

- [ ] T-G28-a 开关登记表（65 处，§11 D6 终态）与三档分类
- [ ] T-G28-b 纯计时类编译期门控 + 语义类改调用参数
- [ ] T-G28-c 架构门禁：产品程序集无可变诊断静态（白名单过渡）
- [ ] T-G26 GIF 编码三遍合并（一次扫描带早退）
- [ ] T-G27 WuQuantizer LUT（O(pixels×colors) → O(pixels)）

### 里程碑 M7：S4 复核收尾（对应 T-G29）

- [ ] T-G29-a 逐条回源码定性（成立/不成立/已修，只登记不预设）
- [ ] T-G29-b 成立项补缺陷任务并实施；不成立项登记关闭并回填本节

### 顺序说明

| 序 | 批次 | 为何在此位置 |
|---|---|---|
| 1 | M1 | S1 是静默错误与内存安全，必须先堵；全部为低风险单点，不依赖结构重构 |
| 2 | M2 | 口径统一成本低、可回退，且为 M4 的预检与错误分类铺路 |
| 3 | M3 | 记账与池体系须同批（T-G14 是 T-G24 前提）；放在管线之前避免新档位继承漂移 |
| 4 | M4 | 收益最大、回归面最大，依赖 M1 的正确性地基与 M2 的口径收敛 |
| 5 | M5 | 与 M4 无代码冲突，可并行；依赖 Layout 概念先行，避免在 M4 中重复引入布局分发 |
| 6 | M6/M7 | 诊断收敛依赖结构改动后的最终形态；S4 复核依赖前几批落地后的代码现状 |

并行约束：M4 与 M5 可并行（文件域不重叠：M4 改门面与 codec 行写出，M5 改 Imaging）；M3 必须在 M4 之前完成，因为管线统一会新增池借还点，记账漂移会在新管线下放大为可观测的计数错误。T-G22 的 EnrichInfo 收口（T-G22-c）依赖 codec 填充字段，属于 M4 内部任务，不前置到 M2（M2 只做判定标准与分类，不动数据流）。

## 13. 逐项复核与最优方案修订（2026-12-14）

本节对 §12 的 27 个任务项逐项裁决：必须保留、条件保留、删除、补强。裁决依据为回源码锚点与台账记录，不以代理估计为准。

### 13.1 逐项裁决表

| 任务 | 裁决 | 理由（锚点与判据） |
|---|---|---|
| T-G01 | 必须，维持门控方案 | `JpegScaledDecoder` 全文无 `OutputBytesPerPixel` 引用，扩双布局需改签名与三处写行位置，低频路径不值得此维护面。门控回退正确性成本为零 |
| T-G02 | 必须 | 门面四处直写绕过方向，属静默错图。修复成本为一行判定，收益为消除一整类错误输出 |
| T-G03 | 必须 | 尾段回写判成功的根因明确，改判失败为单行语义修正，无性能代价 |
| T-G04 | 必须 | 帧尺寸与画布局分裂是可触发的超大分配向量，long 化为机械修正 |
| T-G05 | 必须 | disposal 与共享缓冲同根因，GIF 动画正确性依赖此项。快照.加 disposal 触发条件为已定方案 |
| T-G06 | 必须 | 合法 ICO 被判全透明是确定性错图，修复为整图判定一次，成本极低 |
| T-G07 | 必须（与 T-G16 合并实施） | 上界公式 int 回绕是可构造的。合并后是一次改动覆盖两个任务，T-G16 不单独排期 |
| T-G08 | 必须 | 19 位字段写入无上限校验，修复为一行显式返回。触发尺寸需构造验证，但不以未实测为由搁置 |
| T-G09 | 必须 | 构造期泄漏是可循环触发的资源向量，两阶段构造为标准收口形态 |
| T-G10 | 必须 | 硬编码 4 是三布局下确定错色，改 `BytesPerPixel` 为机械修正 |
| T-G11 | 必须 | source-over 数值对拍一行可锁定，改公式为单行 |
| T-G12 | 必须 | float 域 16 B/像素与 PNG16 8 B/像素绕过预算，判定为按 §3.3 同款补齐 |
| T-G13 | 必须 | 与 byte 域对称的一行判定，无理由保留不对称 |
| T-G14 | 必须 | 三路径权重不一致是记账权威缺失，M4 前提条件 |
| T-G15 | 必须 | 边界误拒可精确构造（长度等于当前缓冲），且修复与 §3.4 P2-G05 同批 |
| T-G16 | 合并入 T-G07（删除单列） | 与 T-G07 同为尺寸判定横切，拆两任务只会增加对账面。§12 中删除 T-G16 单列，并入 T-G07 验收 |
| T-G17 | 必须 | 与主路径不一致属契约分裂，复用预检为机械接线 |
| T-G18 | 必须但需先裁决错误码语义 | 需先在门面定义资源错误与输入错误的映射表，再统一改映射。排在 M2 末尾，依赖 T-G19/T-G20 等单点先行 |
| T-G19 | 必须 | 注释与行为不一致，补校验为接线成本 |
| T-G20 | 条件保留，降级为观察项观察两批后决定 | 影响仅诊断可观察性。改为随 T-G28 诊断收敛一并处理（同一文件、同一主题），不单独排期 |
| T-G21 | 必须，极低成本 | 生效值比较为纯函数修正，随 T-G28 顺带完成亦可，但单列成本低于并入后的协调成本，保留单列 |
| T-G22 | 必须（收益最大项） | `FacadePost.CrwLayout` 与直写双轨是 S1-1/S1-2 的共同根因（见 §3.1），不修则同族缺陷会在每个新格式重现。EnrichInfo 四处调用（`ImageCodec.cs:43,73,122,172`）重扫锚点确证，T-G22-c 同步收益成立 |
| T-G23 | 必须 | 布局五处分散是 P0-G10/G11、S2-13 的共同发生源；12 滤镜双实现是漂移源。不收敛则三布局缺陷在每个新滤镜重现 |
| T-G24 | 必须（与 T-G14 同批） | 双轨池是 P1-F07（12-04）与本轮 LargePool 双轨的共同根因。须在记账统一后做，顺序不可颠倒 |
| T-G25 | 删除 | 原条目为登记项无实施内容。删除以保持任务清单纯实施形态；其方向（TIFF 单遍）已在 §4.5 登记证伪 |
| T-G26 | 条件保留（改探针先行） | 三遍扫描合并不改变输出，但 10%~20% 为代理估计、无实测。裁决：先用 `--kernel gif-enc` 段级探针量化三段占比，探针未出带则不实施。由估值转数据驱动 |
| T-G27 | 条件保留（改探针先行） | `Nearest` 两处线性扫描（`WuQuantizer.cs:153,347`）属实，但 LUT 收益需实测。先沙盒：LUT 段级 ≥1.3× 且出噪声带才接入；接入时以 256 色上限图标定 LUT 规模，避免 32³ 主表在小色数图上反噬 |
| T-G28 | 必须 | 65 处可变诊断静态总量已实测计数。语义类开关是潜在污染源，不收敛则 T-G22/T-G23 的新开关点继续累积 |
| T-G29 | 必须（只复核不预设） | S4 条目均为代理报告原样登记。逐条定性是立项前置条件：成立者补任务，不成立者登记关闭，避免本文件把未核实条目固化为既成事实 |

### 13.2 补强项（§12 未覆盖、本轮新增）

| 编号 | 补强内容 | 理由 |
|---|---|---|
| B1 | `DecodeOverwriteTests` 矩阵须在 M1 前就扩到「布局 × 方向 × ScaleDenom」全组合，而非 M4 后 | S1 的回归门禁应先于修复存在，否则 M1 批的「修复」无锁定测试可证。把测试扩充提前到 M1 第一批任务之前，与 T-G01/T-G02 同批提交 |
| B2 | M4 分格式接入时，PNG 与 JPEG 先行，WebP 与 TIFF/EXR 后行；每格式独立提交+独立回退点 | 收益排序：PNG/JPEG 是使用频次最高的格式，直写已半成型（RowWriter/Gray8 已有）；VP8L 与浮点域结构特殊（预测链、float 域），最后接入以控制回归面 |
| B3 | T-G24 实施前先产出三套池的容量与命中基线（`BufferPool` 两档 + 两处 LargePool 的租借计数快照） | 无基线则合并后的收益不可证。基线采集是 T-G24 的前置子任务，成本为一次探针运行 |
| B4 | `perf-falsified-index.json` 与本文件 §4.5 的对应行须在 M6 收尾时交叉核对一次 | 防止「已证伪方向在后续轮次被重新提议」在本文档活化。核对动作本身成本极低 |

### 13.3 最优方案（修订后执行序）

| 序 | 里程碑 | 内容 | 相对 §12 的变化 |
|---|---|---|---|
| 1 | M0 门禁先行 | B1：扩 `DecodeOverwriteTests` 矩阵到全组合（红） | 新增。S1 修复须有锁定测试在先，否则「修好」不可证 |
| 2 | M1 | T-G01~T-G06、T-G08~T-G12（11 项，维持） | 不变 |
| 3 | M2 | T-G07+T-G16 合并、T-G13、T-G15、T-G17、T-G19、T-G21、T-G18（末尾） | T-G16 并入 T-G07；T-G20 移至 M6 |
| 4 | M3 | T-G14 记账，随后 B3 基线采集与 T-G24 池合并（64 MB 档） | 新增 B3 为前置子任务 |
| 5 | M4 | T-G22（PNG/JPEG 先行，WebP/TIFF 后行；EnrichInfo 收口在内） | 按 B2 分段接入 |
| 6 | M5 | T-G23（与 M4 并行，文件域不重叠） | 不变 |
| 7 | M6 | T-G28（含并入 T-G20）、探针先行后裁决 T-G26 与 T-G27、B4 交叉核对 | T-G20 并入；T-G26/T-G27 改数据驱动 |
| 8 | M7 | T-G29 逐条复核（只登记结论，成立者补任务） | 不变 |

删除项汇总：T-G16 单列（并入 T-G07）、T-G20 单列（并入 T-G28）、T-G25（无实施内容）。补强项汇总：B1~B4。保留 24 项、条件保留 2 项（探针先行）、新增强制前置 1 项（M0）。

## 14. 优化后任务清单（唯一执行表，§5/§6/§12/§13 仅存证据）

> **取代关系**：本节行内执行顺序取代 §5 批次表、§12 里程碑序与 §13.3 顺序表；§11 的决策论证与 §5 的文件、验收细节仍有效，但不再另行排期。旧节保留为审计证据，不逐项改写。执行时只按本节勾选、只按本节排序。
>
> 编号处理：TP01 起为本节的新执行编号（避免与上节重排后的 M/T-G 混淆）；每项括号内保留原任务编号与缺陷编号，可回溯 §3/§4/§5。无对应关系的条目在末段「登记但不排期」集中处理，不再散落在正文批次中。

### 14.1 评审结论（原清单的六个问题与改法）

| 问题 | 现状证据 | 改法（本节落点） |
|---|---|---|
| 有缺陷无任务 | P1-G03、P1-G07、P1-G08、P2-G04、P2-G06、P2-G10~G13 只有缺陷条目、无实施任务（Grep 全文均无对应 `T-G`） | 补 TP03、TP07、TP09、TP14、TP15、TP16，逐条闭环；文档型 P2-G12 并入 TP16，观察型 P2-G13 登记不排期 |
| 编号断档 | §3.2 补充说明引用「P0-G15（§3.3）」，而 §3.3 无 P0-G15；P0-G12~G14 缺号；S2-13/S2-14 旧编号混入 §3.2 末条 | 本节在 TP05 备注中补记 float 预算的真实编号归属（见 §3.3 的 P2-G06 与 T-G12 的覆盖范围），并在 TP16 统一收口旧编号引用；不再新造编号解释断档 |
| 同一文件多任务重复改 | `ImageCodec.cs` 被 T-G01/G02/G13/G18/G22 五次触碰；`ImageOps.cs` 被 T-G10/T-G23 两次；`BufferPool.cs` 被 T-G14/T-G24 两次 | 按文件域合并：TP01（门面判定，含原 G01/G02/G13）、TP10（Imaging 一次改完单点+收敛的判定层）、TP12（池一次改完记账+档位）。结构项（行写出、泛型化）仍独立立项，不与判定层混批 |
| 结构任务被拆成四步串行 | T-G22a/b/c/d 本质是同一管线改造的人为切分，按步提交必出现中间态不一致 | 合并为 TP17 一项：一次改造、一次全矩阵测试，只在单格式内分提交（PNG/JPEG 先，WebP 后），但任务数不再拆分 |
| §5/§6/§12/§13 四套顺序并存 | §6 与 §12 顺序不一致（T-G10 位置、M0 位置），执行者无法确定唯一序 | 本节声明为唯一执行表，其余章节只作证据 |
| 探针任务没有明确退出动作 | T-G26/T-G27 只写「先探针」，未写未出带时的关闭动作与登记位置 | TP20/TP21 写死二选一：出带→实施；未出带→登记 BL 并关闭，不再保留悬空任务 |

### 14.2 唯一执行表（按依赖排序，组内可并行）

| 序 | 执行项 | 覆盖（原编号） | 文件域 | 验收（可执行） | 依赖 |
|---|---|---|---|---|---|
| TP01 | 门面判定收口：ScaleDenom 非 Rgba32 回退中转、非 Rgba32 直写方向门控、float 入口取消检查 | T-G01、T-G02、T-G13；P0-G01、P0-G02、P2-G03 | `ImageCodec.cs`、`ImageCodec.Png16.cs`、`JpegCodec.cs` | Rgb24/Gray8×ScaleDenom∈{2,4,8} 与 Orientation∈5..8×非 Rgba32 两组参数化用例逐字节一致；预取消 float 解码返回 `Cancelled` | 无（首批） |
| TP02 | 测试门禁先行：扩 `DecodeOverwriteTests` 为「格式×布局×方向×ScaleDenom」矩阵（允许先红） | B1；P0-G01、P0-G02 的锁定测试 | `tests/` | 矩阵在 TP01 提交后全绿；未绿则 TP01 不得登记完成 | 与 TP01 同批（先红后绿同一提交序列） |
| TP03 | ICO 源布局与 stride 归一化修复（原无任务） | P1-G03；T-G06 同模块 | `ImageCodec.Icon.cs` | Bgra32 带填充源与三布局源两用例通过；与 T-G06 同批提交（同文件） | 无 |
| TP04 | GIF/JPEG 数值边界收口：LZW 尾段改判失败、帧尺寸同口径、VP8 首分区上限、VP8 构造两阶段 | T-G03、T-G04、T-G08、T-G09 | `LzwDecoder.cs`、`GifCodec.Decode.cs`、`GifFrameReader.cs`、`Vp8Encoder.Setup.cs`、`Vp8Decoder.cs` | 超长 LZW 返回失败码；1×1 画布+500M 帧被拒；≥6000×6000 编码产物可被独立解码器往返；畸形分区循环 100 次 `OutstandingBytes` 不增 | 无 |
| TP05 | GIF 动画语义：前帧快照、透明翻转时 disposal=2/全画布、帧几何一致性校验 | T-G05；P2-G04 | `GifCodec.EncodeAnimation.cs`、`ImageCodec.Encode.cs` | 「先红后全透明」与「共享缓冲多帧」往返逐像素一致；`AnimationFrame.Width/Height` 与画布不一致显式拒绝 | 无 |
| TP06 | 图标 alpha 回退 AND 掩码 | T-G06；P0-G06 | `DibEntryDecoder.cs` | 32 位全零 alpha+掩码用例可见区 alpha=255；正常 alpha 图不回归 | 与 TP03 同批 |
| TP07 | VP8 融合路径钳位对齐（补任务） | P1-G07 | `Vp8Decoder.Reconstruct.cs`、`Vp8Decoder.Predict.cs` | 融合路径与标量回退逐块对拍；极端系数用例不溢出环绕 | 无；先回源码确认行号再改 |
| TP08 | GIF 帧枚举失败回滚（补任务） | P1-G08 | `GifFrameReader.cs` | 中途失败后集合无半成品帧（回滚或契约测试锁定其一） | 无；实现前先定契约（二选一登记） |
| TP09 | Imaging 判定层一次收口：Crop/Fit 的 BytesPerPixel、UnsharpMask 灰度单通道、Blend source-over、Resampler strip 硬顶、旋转尺寸门禁、代理判据与错误码 | T-G10、T-G11；P0-G10、P0-G11；P2-G11；O1 | `ImageOps*.cs`、`Convolution.cs`、`Compositing.cs`、`Resampler.cs`、`Rotator.cs` | 三布局×Crop/Fit/UnsharpMask 像素对拍；半透明 200/100→222 数值用例；极端宽高比 strip ≤ 硬顶；旋转输出 ≤1 亿像素上限 | 无（与 TP17 无文件冲突，可并行） |
| TP10 | 尺寸判定标准一次对齐：上界公式 long 化、门面 5 亿与编码 1 亿同标准、float/PNG16 工作集、页查询参数、DecodeOptions 等价性 | T-G07（含原 T-G16）、T-G12、T-G19、T-G21；P0-G07、P1-G04、P1-G05、P2-G02、P2-G06 | `TgaCodec.cs`、`BmpCodec.cs`、`QoiCodec.cs`、`PbmCodec.cs`、`ImageCodec.cs`、`EncodeRequest.cs`、`DecodeRequest.cs`、`ImageCodec.Png16.cs`、`ImageCodec.Pages.cs` | 2 亿像素 `GetMaxEncodedSize` 不回负；1 亿至 5 亿区间对账用例；float 域与 PNG16 预算拒绝用例；16 位页 Rgb24 返回 `UnsupportedFeature` | 无；P1-G05 依赖 TP10 内统一预检，不再单列 |
| TP11 | 流式限额前置：扩容改 `min(limit,next)`、读满判 EOF、限额在增长前校验 | T-G15；P1-G02、P2-G05 | `ImageCodec.Stream.cs` | 恰填满缓冲与 `MaxInputBytes=len-1` 两用例 | 无 |
| TP12 | 池一次改完：记账三路径同权重、新增 64 MB 档、退役两处 `LargePool`、`NormalizeSource` 统一走 BufferPool；实施前先采三套池基线（B3） | T-G14、T-G24；12-04 P1-F07 | `BufferPool.cs`、`Vp8lEncoder.cs`、`PngEncoder.cs`、`ImageCodec.SourceLayout.cs` | 并发借还探针逐档相等；`OverflowRentals` 不漂移；基线对照后 4K 分配下降可证；无 `LargePool` 残留 | TP12 内先 T-G14 后 T-G24；是 TP13 的前提（新借还点） |
| TP13 | 单遍管线（一次项）：按布局分配直写、方向与布局融合单遍、EnrichInfo 归 codec、ScaledDecoder 目标布局接入 | T-G22（含 G22a~d）、P2-G09 | 门面、`FacadePost.cs`、各 codec 行写出 | 三入口逐字节一致；分格式分批（PNG/JPEG 先，WebP/TIFF 后）；峰值内存对照基线 | TP01、TP10、TP12 |
| TP14 | Imaging 结构收敛：单一 Layout、筛选能力表、12 滤镜泛型一份、旋转/仿射尺寸门禁并入 TP09 的实现 | T-G23 | `Imaging/` 全域 | 四模式×三布局对拍；`filters-bgra` 出带 | TP09 之后（同文件，串行） |
| TP15 | 错误分类与警告收口：输入错误映射表、错误码按语义分类、`LastEncodeWarnings` 全路径写入 | T-G18、T-G20；P2-G01、P2-G07 | `DecodeRequest.cs`、门面各入口、`ImageCodec.Encode.cs` | 空输入/超限/尺寸三类错误矩阵；早期失败后警告为本轮值 | TP10（判定标准稳定后） |
| TP16 | 文档与边角常量收口：TIFF 重复标签拒、BigTIFF next 截断、遮罩文档与代码对齐、OrientationTransform 原位承诺删除（或加 Overlaps 拒绝） | P2-G10、P2-G12、P2-G13 | `TiffParser.cs`、`Compositing.cs`、`OrientationTransform.cs` | 重复标签用例被拒；文档与行为一致测试 | 无（可与任意批并行，独立小提交） |
| TP17 | 诊断状态收敛分三档 + 架构门禁 | T-G28（含并入的 T-G20 中与诊断同文件的部分） | 全 `src/` | 门禁检出 65 处→归零白名单；两线程不同开关互不干扰 | TP13、TP14 之后（开关引用点稳定） |
| TP18 | GIF 编码三遍合并（探针先行） | T-G26 | `GifCodec.Encode.cs`、`Quantizer.cs` | 先出 `--kernel gif-enc` 三段占比：≥1.3× 且出噪声带→实施；否则登记 BL 关闭 | 无依赖；探针是准入条件 |
| TP19 | WuQuantizer 索引 LUT（探针先行） | T-G27 | `WuQuantizer.cs` | 同 TP18：未出带即关闭；接入时按像素数设门槛防小图反噬 | 无依赖；探针是准入条件 |
| TP20 | S4 逐条复核（处理 P1-G07/P1-G08/G19~G24 的未核实部分） | T-G29；G19~G24 | 对应文件 | 每条附结论：成立→补 TP 项实施；不成立/已修→登记关闭并回填本行 | TP07/TP08 之后（同文件不重叠时可提前） |

### 14.3 登记但不排期（关闭悬空项）

| 项 | 处置 | 理由 |
|---|---|---|
| 原 T-G25（TIFF 单遍登记项） | 删除 | 无实施内容；方向已在 §4.5 登记 BL-140 证伪结论，保留登记行即可 |
| Tr-G26/Tr-G27 未出带时 | 转 BL 登记并关闭任务 | 探针未过判据即无实施必要，悬空保留只会稀释清单可信度 |
| P2-G13（OrientationTransform 原位承诺） | 随 TP16 改注释/拒绝二选一 | 当前调用方均传独立缓冲，风险为潜在契约而非现行缺陷；修文档成本最低，不单独立项 |
| O1/O2/O3（§5.6 观察项） | TP09 已把 strip 硬顶做成正式项；O2（驻留上限）、O3（未深读区域补审）保留观察，触发条件不变 | O1 已升级为 TP09 的一部分，观察项只剩 O2/O3，避免重复登记 |

### 14.4 优化后总览（对比原 27 项）

| 维度 | 原清单 | 优化后 |
|---|---|---|
| 执行任务数 | 27（含 3 项不在正文的观察/登记混排） | 20 项 TP 全部为可执行实施项；探针项 TP18/TP19 自带关闭出路 |
| 三套顺序并存（§5/§6/§12/§13） | 有 | 本节为唯一执行表，前文只作证据 |
| 无任务缺陷 | 9 条（P1-G03/G07/G08、P2-G04/G06/G10~G13） | 全部补任务（TP03/TP07/TP08/TP05/TP13/TP16）或登记关闭（P2-G13） |
| 同文件重复改 | `ImageCodec.cs` 5 次、`BufferPool.cs` 2 次、`ImageOps.cs` 2 次 | 按文件域合并为 TP01、TP12、TP09+TP14 两段（判定层一次、结构层一次） |
| 结构任务拆步 | T-G22 拆 a/b/c/d 四步串行 | TP13 一次项，分格式分批提交但单任务验收 |
| 探针悬空 | T-G26/T-G27 只写「先探针」 | TP18/TP19 写死出带实施、未出带关 BL 两个出口 |

### 14.5 实施状态回填（2026-12-14，分支 `feat/optimization-2026-12-14`）

全仓 `--fast` 验证 19/19 全绿后登记如下：完成项给出提交；未完成项给出剩余范围与复活条件，不捏造完成度。

| 项 | 状态 | 依据提交/证据 |
|---|---|---|
| TP01 | 完成 | `98d11f0`（门面门控 + ScaledDecoder 防御 + float 取消） |
| TP02 | 完成 | `98d11f0`（缩放/方向/float/16 位矩阵全绿 24 例） |
| TP03+TP06 | 完成 | `3879ad3`（归一化 stride 复用 + 三布局放行 + 全零 alpha 回退掩码） |
| TP04 | 完成 | `a442164` + `29c2f26`（LZW 改判失败、GIF 同口径、VP8 首分区上限、构造两阶段；6000×6000 PhotoLike 经独立解码器往返，10000×10000 对抗图以 DimensionTooLarge 拒绝） |
| TP05 | 完成 | `6555b80`（独立快照、透明翻转 disposal 回填上一帧、几何校验；严格解码器锁定） |
| TP07 | 完成 | `700f0b7`（融合 Min/Max int16 对齐） |
| TP08 | 完成 | `700f0b7`（GIF/WebP/APNG 失败回滚契约） |
| TP09 | 完成 | `e479316`（Crop/Fit bpp、Unsharp 灰度、Blend source-over、Resampler 判据/strip 64 MB 硬顶、旋转/仿射门禁；Blend 221 为截断值，222 为四舍五入口径） |
| TP10 | 完成 | `d2bcf54`（门面/编码/上界统一 `IsValid` 默认 1 亿、五公式 long 化、float/PNG16 预算、页查询校验、Options 生效值等价；解析层 5 亿兜底保留为放宽通道） |
| TP11 | 完成 | `5b0f667`（`min(limit,next)` + 读满探针） |
| TP12 | 完成 | `383025b`（记账统一口径、64 MB 档、两处 LargePool 退役、NormalizeSource 统一走池、并发探针） |
| TP13 | 主体完成，方向管线剩余登记 | `a6d0a98` ScaledDecoder 布局直写、`1b50fbe` EnrichInfo 归 codec、`8c042ae` 首批布局分配直写（JPEG Rgb24/Gray8、PNG Gray8）；16 位无损方向转正与 WebP/TIFF 等其余格式直写未做，按 B2 后续批次；16 位方向仍显式拒绝 |
| TP14 | 子集完成，泛型化剩余登记 | `b5bd606`（Fill 按源布局 bpp 分配、几何入口统一 Describe 取得）；12 滤镜泛型化与单一 Layout 全面贯穿未做，保留双形态性能路径（复活触发：`filters-bgra` 键出带或新滤镜需求） |
| TP15 | 完成（口径锁定，不改契约） | `a11e14f` 警告全路径 + `64cd4b4` 枚举注释收口；现行映射：空输入 Truncated、未知魔数 InvalidSignature、超限/输入长度/工作集 DimensionTooLarge，由 Taxonomy/ErrorSemantics/Classification/Limits 共 74 例锁定 |
| TP16 | 完成 | `a11e14f`（重复标签拒绝、BigTIFF 超界拒绝、遮罩注释与实现对齐、原位承诺改为禁止原地） |
| TP17 | 子集冻结，迁移剩余登记 | `61befcc`（36 诊断字段上限、[ThreadStatic] 计时结果白名单、坏样本验证能失败）；编译期门控与语义开关参数化未做（探针开关名即兼容面）。复活触发：探针迁移到参数对象或新增语义开关 |
| TP18 | 探针裁决关闭 | `--kernel gif-enc-dec` 实测三段和与总耗时比 0.99–1.00，合并理论上限 1.03–1.06× 未达 1.3× 沙盒线，按 §14.3 转 BL 登记关闭 |
| TP19 | 探针裁决关闭 | Wu 仅 PNG 有损调色板低频调用；32³ LUT 建表成本对小图反噬且无 ≥1.3× 段级实测，按 §14.3 关闭 |
| TP20 | 主体完成，G22 登记探针 | `a11e14f` G19/G21/G23 + `431d86d` G24 四项与 G20 行切片；G22 色度 TM/RD 口径需段级 A/B 探针后定（当前三模式预筛 + 两候选 RD，无证据表明漏选最优） |

