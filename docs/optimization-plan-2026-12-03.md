# 2026-12-03 全库审计优化方案与任务清单

> 定位：本轮审计（全库重新通读）产出的缺陷清单与执行计划。不替代 `docs/performance-plan.md`（性能路线）、`perf-thresholds.md`（逐项验收线）、`.ai/perf-ledger.md`（已用特性与勿重开）、`docs/task-plan.md`（M0 计划），只承载本轮新增的修复与优化任务。
> 行号锚点：2026-12-03 HEAD `04c15f5`，工作树干净。修复前先 `git log -1` 核对锚点，行号漂移时以符号名定位。
> 证据等级：`[事实]` 源码可直接证明；`[推断]` 需实测或外部行为确认；`[冲突]` 与既有台账/裁决不一致，需先复测再决定。
> 版本：v2（2026-12-03）。按红队论证修订六处：收益边界、产品缺陷与流程缺陷拆分、最小样本与合法边界约定、任务规模、执行顺序、低优先项复活条件。

## 1. 审计方法与覆盖

| 项 | 内容 |
|---|---|
| 范围 | `src/` 全部 175 个文件 32.4K 行；`tests/` 97 个文件 14.9K 行；`bench/` 52 个文件 10.4K 行；`tools/` 关键门禁脚本 |
| 方法 | 门面、Core、Primitives、Abstractions 由主审计逐行通读；11 个格式域、Imaging、测试与基准设施由 7 个只读审计并行逐行通读，主审计对每条 P0 与高风险 P1 抽查源码确认 |
| 交叉验证 | 有外部 oracle 的格式（EXR、JPEG 有损、无损 PNG）先用 oracle 用例反证审计结论；与既有台账冲突的候选先查台账再决定是否纳入 |
| 不覆盖 | ARM64 运行环境、AOT 产物实测、真实外部语料的完整回归；这些列入任务清单的门禁项 |

## 2. 结论

1. 微形态优化已到硬件上限。熵段、反滤波、调色板展开、布尔解码均有实测下界（`perf-ledger` 表 4），继续在指令级找收益的回报接近零。
2. 当前风险最高的是正确性与安全欠账。容器边界缺尺寸与偏移守卫、若干解码器在未写满目标时返回成功、两处动画合成公式错误、WebP 缺规范环路滤波。这些均可由畸形输入触发。
3. 验收体系存在结构性空洞。基准判定不带产物校验，每批哨兵从未执行，已建门禁不在 `verify.sh` 主入口。性能判定批只证明耗时，未证明产物正确。
4. 剩余性能空间集中在三类结构性位置：数据流边界（整图中转与整图驻留）、AOT 发布形态、算法层替换（查表结构、SIMD 装载统一）。这三类之外不建议再投点。
5. 本方案不承诺判定键改善。五个慢键（progressive dec、JPEG enc、444 enc、WebP 无损 dec、WebP 有损 dec）的剩余差距已在串行下界，方案内性能项对它们的贡献上限是个位数百分比；WebP 环路滤波接入后 lossy 会按新基线登记，预期变差。方案收益在正确性、真实图口径、非判定键与 AOT 形态，不应用来期待判定翻盘。

## 3. 缺陷清单

### 3.1 产品 P0（按根因三族）

分级定义：可远程触发的崩溃、信息泄露、静默错像素为 P0；需要极端输入、未取证或仅影响非默认路径为 P1；内部契约与统计口径为 P2。族 D 是验收体系问题，单列 3.2，不计入产品缺陷分级。

#### 族 A：容器偏移与尺寸守卫缺失

| ID | 位置 | 机制 | 触发与影响 | 证据 |
|---|---|---|---|---|
| P0-A01 | `PngParser.cs:122`、`PngDecoder.cs:436` | PLTE 只校验长度 3..768 与整除 3，不校验条目数覆盖索引域 | 索引色 PNG 声明 1 条目、像素索引 255，`palette[765]` 越界，`TryDecode` 无 catch，异常直达调用方 | [事实] |
| P0-A02 | `GifCodec.Decode.cs:89` | 索引平面用图像描述符宽高，未过 `ImageSizeLimits` | 画布 1×1 加描述符 65535×65535，`BufferPool.Rent` 收到溢出后的负值抛异常 | [事实] |
| P0-A03 | `GifFrameReader.cs:109` | 帧缓冲 `new byte[frameWidth*frameHeight]` 未过上限 | 同上，`OverflowException` 逃出 `TryEnumerateFrames` | [事实] |
| P0-A04 | `PngFrameReader.cs:103-104` | fcTL 帧宽高来自 4 字节，只校验大于 0 | 负值或超大值进入 `EmitFrame`，分配溢出或越界 | [事实] |
| P0-A05 | `WebpFrameReader.cs:70` | VP8X 画布 24 位尺寸只校验大于 0 | 画布乘积溢出，随后 `AsSpan` 抛 `ArgumentOutOfRangeException` 或巨额分配 | [事实] |
| P0-A06 | `WebpFrameReader.cs:159-160` | 子帧偏移按 ANMF 声明宽高计算，不校验子图实际宽高 | 声明 1000×1000 内嵌 2×2 码流，`subPixels[sourceOffset+3]` 越界 | [事实] |
| P0-A07 | `WebpFrameReader.cs:225-230` | `size + (size & 1)` 在 int 域溢出 | 子块 size=0x7FFFFFFF 时 `padded` 变负，`Slice` 抛异常或 `Rent` 收到负值 | [事实] |
| P0-A08 | `TiffParser.cs:259-263`、`TiffDecoder.cs:70-122` | 条带数量不校验覆盖 `ceil(height/RowsPerStrip)` | 声明 10000 行只给 1 条带，解码成功且底部保持未初始化 | [事实] |
| P0-A09 | `TiffParser.cs:115-160` | BigTIFF 64 位 IFD 偏移与 entryCount 在加乘、负值判定处缺守卫 | 畸形 BigTIFF 使 `(int)` 转换得到负偏移，`ReadInt64` 负索引抛异常 | [事实] |
| P0-A10 | `ImageCodec.Pages.cs:32-36`、`TiffParser.cs:118-138` | 页链无环检测，计数逐页重走 | 环状 IFD 使 `TryReadPageCount` 无界循环，每次 O(页数) | [事实] |
| P0-A11 | `ExrParser.cs:77` | `position + size` 是 int 加法 | 属性 size=0x7FFFFFFF 时和为负，长度检查被绕过，随后负数索引抛异常 | [事实] |
| P0-A12 | `ExrParser.cs:197-203` | `offset + 8` 是 long 加法 | 偏移表项近 `long.MaxValue` 时溢出为负，检查通过后 `(int)` 得负偏移 | [事实] |
| P0-A13 | `ExrDecoder.cs:17-70` | 块表 y 覆盖与唯一性不校验 | 重复或跳空的块 y 使部分行未写，仍返回成功 | [事实] |
| P0-A14 | `ExifReader.cs:34` | `ifd + 2 > tiff.Length` 是 int 加法 | IFD 偏移 0x7FFFFFFF 时和为负绕过守卫，越界读抛异常，JPEG/PNG/WebP 元数据入口均可触发 | [事实] |
| P0-A15 | `JpegMetadata.cs:63-67` | ICC 分支要求 `payload.Length > 12`，随后取 `payload[14..]` | APP2 载荷恰 13 字节时切片越界，`TryReadMetadata` 抛异常 | [事实] |
| P0-A16 | `JpegParser.cs` 的 SOF 分支与 `JpegProgressiveDecoder.cs:160,179` | 第二个 SOF 整体替换 frame，已收集的 Scans 仍持旧 `ComponentIndex` | 3 分量 SOF 后接 1 分量 SOF，`frame.Components[2]` 越界 | [事实] |
| P0-A17 | `JpegParser.cs:44,490-500` | 空熵段时 `position = entropyEnd` 不推进 | 构造 SOS 后紧跟 SOS，解析器在同一位置无限循环 | [事实] |

#### 族 B：目标全写不成立

| ID | 位置 | 机制 | 触发与影响 | 证据 |
|---|---|---|---|---|
| P0-B01 | `BmpCodec.cs:409-464` | RLE4/RLE8 流结束或跳过块时直接成功，未写满目标；`DecodeAllocate` 用 `AllocateUninitializedArray` | 未覆盖像素是堆残留，输出不确定并泄露进程内存 | [事实] |
| P0-B02 | 同 P0-A08 | 缺条带的行保持未初始化或池缓冲旧内容 | 与 P0-A08 同一根因，修复时一并覆盖 | [事实] |
| P0-B03 | `Vp8lBitReader.cs:83,110-125`、`Vp8lDecoder.Entropy.cs:85-243` | `ReadBits`/`ReadBit` 在 EOF 返回 0，解码结束不检查位流耗尽 | 截断点落在码表之后时，剩余像素按 0 符号填充，`TryDecodeInto` 仍返回 true；ALPH 路径同理 | [事实] |
| P0-B04 | `Vp8Decoder.Frame.cs:155`、`Vp8LoopFilter.cs:6` | `LoopFilterFrame` 从未被调用 | 有损解码缺规范后处理，实测最大误差 10 LSB，超过需求 2.4 的 3 LSB | [事实] |

#### 族 C：边界组合语义错误

| ID | 位置 | 机制 | 触发与影响 | 证据 |
|---|---|---|---|---|
| P0-C01 | `PngFrameReader.cs:247-262` | OVER 合成对 RGBA 四通道统一做 `dst+(src-dst)*srcA/255` | dstA=0 时 alpha 变成 `srcA²/255`、颜色被乘 `srcA`，APNG 半透明叠加系统性错误 | [事实] |
| P0-C02 | `WebpFrameReader.cs:170-178` | 同一公式用于动画 WebP 混合 | 半透明帧叠加到半透明画布时 RGB 被压暗 | [事实] |
| P0-C03 | `JpegRowWriter.cs:22-60` | 色度行缓冲固定 `Width+16`，水平上采样只按 `MaxH != Cb.H` 做固定 2 倍，Cb/Cr 不对称时也对两个分量都做 | T.81 允许 Y=4、色度 H=1 时需 4 倍上采样，代码只做 2 倍后按 `Width` 切片越界；不对称采样向不需上采样的分量写入 2 倍数据，越界写 | [事实] |
| P0-C04 | `ImageCodec.Region.cs:49-123`、`ResolveOutputInfo` | 输出坐标系不应用 `ScaleDenom`；池路径的 stride 用源宽，裁剪用缩放后宽 | `ScaleDenom` 与 `TryDecodeRegion` 组合时静默错像素或 `Slice` 越界 | [事实] |
| P0-C05 | `TgaCodec.cs:82-90` | 18 字节头只写 0/1/2/12..17，字节 3..11 从不写 | 复用目标缓冲时产物含旧内容，违反 NFR-06 确定性并泄露调用方缓冲 | [事实] |
| P0-C06 | `Convolution.cs:104-105` | UnsharpMask 垂直趟 `BlurVertical(blurred, ..., blurred, ...)` 就地读写 | 顶部 radius 行之外全部用已模糊值再模糊，锐化结果随行递进过模糊 | [事实] |
| P0-C07 | `ImageOps.cs:75-83` | Crop 用 `x + width > sourceWidth` 做 int 校验 | x 接近 `int.MaxValue` 时回绕放行，静默读错像素或抛异常 | [事实] |
| P0-C08 | `Vp8Encoder.cs:57`、`Vp8RangeEncoder.cs:58` | token 缓冲按每宏块 256 字节预算，`WriteBit` 裸写无边界检查 | 每宏块最坏约 550 字节，高熵高质量大图使合法输入抛 `IndexOutOfRangeException` | [事实] 结构 / [推断] 触发阈值 |
| P0-C09 | `Vp8Decoder.Idct.cs:106-111` | 反量化系数未 clamp 到 16 位，乘 35468 用 int32 | 恶意流给大系数时溢出，IDCT 静默错像素 | [推断]，需先按 RFC 6386 14.1 造样本取证 |
| P0-C10 | `JpegScaledDecoder.cs:42-57,112-135` | 缩放路径只校验分量数/表，忽略单扫描渐进文件的 Ah/Al/Ss/Se，直接按顺序块解码 | 单扫描渐进文件（Ah>0 或 Ss>0）返回成功但像素错误 | [事实] |
| P0-C11 | `JpegProgressiveDecoder.cs:221-259` | 渐进路径不拒绝 Ss=0 且 Se>0 的扫描，AC 解码从 k=0 起 | T.81 G.1.1.1.1 要求 DC 与 AC 分离；此类扫描使 block[0] 被 AC 覆盖，后续块位流失步，静默错像素 | [事实] |

#### P0 最小样本与合法边界约定

每条 P0 的验收必须包含两类样本：一个能触发缺陷的最小畸形样本，一个同格式的合法边界样本且必须成功。畸形样本按族构造如下，合法反例在同一行给出。

| 族 | 畸形样本构造 | 合法边界反例（必须成功） |
|---|---|---|
| A | PNG：PLTE 仅 1 条目、像素索引 255；GIF：逻辑画布 1×1 加描述符 65535×65535；APNG：fcTL 声明 1000×1000 但 fdAT 只有 2×2 数据；TIFF：高 10000、RowsPerStrip=1、只给 1 条带；EXR：属性 size=int.MaxValue、块偏移表项 long.MaxValue-4；JPEG：SOS 后紧跟 SOS、APP2 载荷 13 字节 | GIF 帧矩形超出画布按裁剪成功；TIFF 条带数多于所需不报错；APNG 帧预算按画布乘帧数推导而非固定值；合法 RLE 跳过块仍成功 |
| B | BMP：RLE8 只编码左上 1 像素后写 EOI；VP8L：码表完成后截断 1 字节且像素未满 | TIFF 完整条带仍成功；VP8L 完整流逐字节不变；BMP 全像素覆盖的 RLE 仍成功 |
| C | APNG：不透明画布叠半透明 OVER 帧（dstA=0）；JPEG：Y=4/C=1 与 Cb≠Cr；ScaleDenom=2 加列区域；TGA：复用脏缓冲连续编码两次；USM：纵向梯度图配 3×3 核；Crop：x=int.MaxValue；VP8：每宏块 25 块全 16 非零系数 | TGA 无调色板且原点为 0 的文件；APNG 全不透明 OVER；ScaleDenom 全图请求；Crop 边界等于宽高；VP8 常规 q75 图产物可被独立实现读回 |

样本一律由代码构造（不放二进制到仓库），构造函数与用例同文件，命名 `Build<缺陷名>Sample`。合法反例与畸形样本成对出现，防止守卫过严造成兼容性回归。

### 3.2 流程 P0（验收体系，不计入产品缺陷分级）

本节条目不是产品缺陷，但会让“快了且没做错”不可证明，按 P0 优先级排期。

| ID | 位置 | 机制 | 后果 | 证据 |
|---|---|---|---|---|
| P0-D01 | `MatrixRunner.cs:415-421,505-535` | 解码侧丢弃产物，编码侧只取 `Length`；JSON 无产物哈希 | 快但解错像素、编出非法码流的实现可通过全部判定 | [事实] |
| P0-D02 | `OracleKit.cs:27`、`SelfChecks.cs:41-59` | `Sentinel.Validate` 只在合成自检调用 | ADR-004 决策 3 的每批哨兵从未执行 | [事实] |
| P0-D03 | `FormatCases.cs:109-110` | 产物切片只在 `Length` 变化时重建 | 同长度内容变化不可见，哨兵哈希会被缓存掩盖 | [事实] |
| P0-D04 | `verify.sh` | 不调用 mutation-replay、compare-batches、ab-verify、fuzz | 已建门禁不在主入口；防回潮线没有机械执行者 | [事实] |
| P0-D05 | `WebpLossyTests.cs:31`、`RoundTripInvariantTests.cs:73-74` | 有损判据只断言 PSNR，断言名却含误差界 | 需求 2.4 的 maxErr ≤3 实际未执行 | [事实] |
| P0-D07 | `TiffTests.cs:200-240` | `BuildMinimalTiff` 丢弃 `nextIfdOffset`，orientation 写进 next-IFD 字段 | 多页与 Orientation 两个用例实际测同一条件（实现本身正确，测试名不副实） | [事实] |
| P0-D08 | `StreamIoTests.cs:100-107`、`HighDepthOutputTests.cs:118-132` | 计数窗口内含 `MemoryStream` 构造；Rgb48 只断长度与值域 | 恒真断言，无法证明流入口分配与通道顺序 | [事实] |

P0-D06 的 NFR-02 冲突不是产品缺陷，已移入第 8 节裁决表；二选一后同步需求与门禁。

### 3.3 P1（按域选列，完整项见各域审计记录）

| 域 | 条目 |
|---|---|
| PNG | ancillary chunk 强制 CRC 且与元数据路径相反；块顺序与未知 critical chunk 不校验；解压超长静默截断；zTXt/iTXt 先解压后限流；帧枚举不收 `DecodeOptions`；Auto 从不选 CT4；`Crc32.Compute(first,second)` 先拼接数组 |
| GIF/QOI/BMP/TGA/PBM/Icon | 无图像块 GIF 两条入口语义相反；disposal=2 清透明而非背景色；LZW 截断倒写链尾仍成功；QOI 不校验结束标记、3 通道流接受 RGBA 操作码；BMP 16bpp 位域 alpha 掩码偏移、5-6-5 固定按 5-5-5、32bpp alpha 元数据与像素矛盾；TGA 按 `ColorMapLength` 而非 `ColorMapType` 跳调色板、16bpp 属性位丢失、RLE 快慢路径 alpha 不一致；ICO 32bpp alpha 全 0 无回退、单条坏条目使整文件失败、DIB 高度严格加倍；PBM 编码先写后失败 |
| Imaging/Core/Primitives | `PixelFormatInfo.Describe` 不覆盖 16 位；几何族不查 `MaxEdge`/`MaxPixels`；`OrientationTransform` 注释声称可原地而实现不可；`ZlibCompressor.Compress` 异常时池泄漏；`BufferPool` 档位满时记账漂移；`DestinationGuard` 对 `height<=0` 放行；`ImageMetadata` 哈希只用长度；`DecodeOptions` 显式默认值与 `default` 不等 |
| TIFF/EXR | BigTIFF 标量一律按 8 字节读；`TiffValues` 8 字节项 `(int)` 截断；无压缩路径忽略 `StripByteCounts`；必需标签缺失时 `error=None`；SHORT count=1 只写 2 字节；`TiffMetadata` 只认魔数 42；浮点 TIFF 先分配后拒绝；associated alpha 无反预乘；`PhaseTrace` 非 `ThreadStatic`；EXR 混合通道位深取 32；平铺编码双遍压缩 |
| JPEG | 末遍重建用量化表末态而非扫描期快照；每个 SOS 新建扫描与四张表且无上限（10 MB 输入可放大到约 1 GB 分配）；16 位 DQT、零量化值、AC size 15 无校验；RST 前合法 `0xFF` 填充不跳过；不识别 APP14 Adobe transform，3 分量 RGB 按 YCbCr 静默错色；不强制交错扫描 ΣH·V≤10；缩放 IDCT 矩阵用 `Math.Cos` 运行时生成；`PairSums` 直调 `Ssse3.HorizontalAdd` 无门控，ARM64 必抛 |
| WebP | 空码表被静默当成 0 或距离 1（本库编码器自己写空 distance 表）；`ReadGroup` 置错后成功路径不回滚；Huffman 不校验 Kraft 完备性；meta 组数可达 65536，小输入放大到约 400 MB；`MapDistance` 把非法距离夹到 1 而非拒绝；`Vp8BoolDecoder` range=0 时下溢；构造抛异常时池泄漏两处；有损编码不读 alpha 不写 ALPH；VP8X flags 不解析；`WebpMetadata` 边界 `>6` 应为 `>=6`；`SkipMacroblockFastPath` 两个诊断开关组合读到残留系数；无损编码稀疏遍 `step=2` 时 `leftPixel` 未按采样列更新 |
| 测试与基准 | 截断与畸形矩阵不足（多格式仅 1 个截断、QOI/ANI/CUR 为零）；无 GIF disposal、APNG、ANMF 合成用例；元数据只测 PNG/JPEG；Orientation 仅 6 逐像素；Region 无组合覆盖；TIFF 16 位阶梯缺失；多页无环样本；EXR 拒绝清单不全；有损产物无独立解码；PngSuite 176 张已入库未引用；GIF 大图、PBM ASCII、ICO 多尺寸不验像素；17 项滤镜未覆盖 5 布局；并发确定性缺 8 个格式；`CaseRunner` 对大于 20 ms 的键只预热 3 次；`MeasurePaired` 两侧轮数不等时 ABBA 失效；`mutation-replay` 仅 6 个变异且任何非零退出都记 killed |

### 3.4 已排除的误报（交叉验证记录）

| 审计结论 | 反证 | 处置 |
|---|---|---|
| EXR RLE 缺 even/odd 重排与水平差分，合规文件会解出噪声 | `ExrTests.cs:57-67` 对 RLE 产物用外部 EXR 真值工具读取并逐像素比较，当前绿 | 不成立。EXR RLE 互操作已被外部 oracle 覆盖 |
| EXR 按 chlist 顺序取像素而规范要求字母序 | 本库 chlist 写出顺序即 `A,B,G,R`；同一 oracle 用例对四种压缩逐值通过 | 不成立 |
| JPEG 熵读取器 `Position` 重扫是 O(n²) | 每次重启重建切片，重扫范围限于当前段，总体 O(n) | 不成立 |
| WebP 无损 `MapDistance` 返回 0 导致读未写像素 | `ReadPrefixValue` 保证前缀值 ≥1，`MapDistance` 再夹到 ≥1 | 不成立 |
| 渐进式系数组改 int16 存储可省 25-35% | 既有实测记录：系数存储 int16 已判净负 | 不进方案，除非重做全量取证 |

## 4. 性能方案

### 4.1 判断依据

`perf-ledger.md` 表 4 已登记的下界覆盖：JPEG 熵段（符号级串行，0.6 周期/符号，IPC≈5）、WebP 有损布尔解码（每系数 15.8M 次读位，四路并行 0.48×）、PNG 反滤波（4 通道依赖链，14 周期/像素）、GIF/TIFF LZW（符号级串行）、WebP 无损熵段（快表全覆盖）。在这些段上继续做指令级改造，实测均低于 1.3× 准入线。剩余可取收益只在数据流边界与发布形态。

### 4.2 分档方案

#### 第 0 档：验收可信（先做，不碰 `src/`）

判定 KPI：本档不直接改善耗时，作用是让后续所有 KPI 可测、可回滚。

| 项 | 内容 | 预期 | 验证 |
|---|---|---|---|
| 产物校验进判定 | 每个解码键对 ours/ref 逐像素比较；每个编码键记录 SHA-256 并验证可被独立实现读回；失败整批作废 | 判定从“耗时可信”变为“耗时与产物同时可信” | 注入“快但错”的变异，判定必须红 |
| 哨兵接入每批 | 两个固定键，比值 2% 与产物哈希双判据 | 机器漂移与坏批可被机械拒绝 | 注入 10% 漂移，批次判无效 |
| 门禁接主入口 | `verify.sh` 调用 `mutation-replay` 与 `compare-batches`，失败退出非零；变异清单补熵解码、IDCT、边界判断 | 防回潮线与测试强度进入主验证 | `verify.sh` 在注入变异时退出非零 |
| 恒真断言替换 | TiffTests、StreamIoTests、Rgb48、Resampler 溢出断言改为具体值或结构判据 | 消除一批假绿 | 修复前红、修复后绿 |

#### 第 1 档：结构性低风险收益（1 到 2 周）

判定 KPI：无直接影响，PNG 两个键已 stop。收益在真实图口径、内存契约与非判定键。

| 项 | 机制与证据 | 预期 | 验证 |
|---|---|---|---|
| PNG 解码展开层统一 | `PngDecoder.cs:391-486` 逐样本 switch 与逐像素 4 次字节写，`PixelOps.cs:362-429,456-496` 已有 SIMD 内核未被调用；CT3 加 256×4 LUT；16 位归一化向量化 | 8 位 RGB/灰度/调色板与 16 位展开 2 到 3×；1080p 展开段 6 到 8 ms | `--kernel png-dec` 段级 + 五语料像素对拍 |
| CRC 与 inflate 融合 | `PngParser.cs:86-100` 在 inflate 前整遍算 IDAT CRC；InfoOnly 也付全流成本；`Crc32.cs:167-197` 单累加器 16B/轮 | InfoOnly 从 O(文件) 降到 O(头部)；热态省约 2.3 ms（ledger 口径） | `--kernel crc-fold` 等价对拍 + PNG 判定两批 |
| PNG 编码直写与行流式 | `PngEncoder.cs:62-81` 先租 2×raw 再整产物拷到目标；`92-95,143-159` filtered raw 全图驻留 | 省一次全产物拷贝；1080p 省 8.3 MB 驻留，4K 避开池档上限 | `--kernel png-enc-idat-ab` + 产物字节不变 |
| 门面池化 | `ImageCodec.cs:66`、`Region.cs:119` 非 Rgba32 与方向重排走整图 GC 分配；`FacadePost.cs:139-142` Rgba32 方向路径两遍整图写 | `TryDecodeInto` 任意布局回到池租借，NFR-02 的整图分配消失 | 分配门禁补布局矩阵（Bgra32/Bgr24/Rgba64/Rgb48/Gray16） |
| 16 位升位向量化 | `PixelOps.cs:566-612` 逐字节 ushort 写 | 4 到 8×（16 位布局解码） | 逐值对拍 + `--kernel pixelops` |
| JPEG 量化表向量缓存 | `ForwardDct.cs:251-265` 单槽按引用比较，亮/色表交替必重建，4:2:0 每 MCU 两次 64 项 | 编码 5 到 10% 段级 [推断] | `--kernel jpeg-fdct-ab` + 产物字节不变 |
| JPEG 缩放去除法 | `JpegScaledDecoder.cs:195-200` 每输出像素一次整数除法，1/2 档 12 MP 约 900 万次 | 15 到 25 ms/12MP [推断] | `--kernel` 缩放段 + 像素对拍 |

#### 第 2 档：数据流重构（2 到 4 周）

判定 KPI：JPEG-baseline enc 与 444 enc 可能小幅改善（端到端 1 到 6%，[推断]），其余判定键不变；WebP 有损因环路滤波按新基线登记，预期比值上升。

| 项 | 机制与证据 | 预期 | 验证 |
|---|---|---|---|
| strip 执行器统一 | `Resampler.cs:63-80` 整幅中间缓冲（4000×3000→8000×6000 约 96 MB）、`Convolution.cs:70-79`、`ImageOps.cs:341,373` 各自发明 | 峰值降到 O(strip)；同时消除 UnsharpMask 就地污染 | 现有 Imaging 用例 + 大图峰值探针 |
| 重采样/卷积装载统一 | 六处同构的 `Vector128.Create(4 个带边界检查字节)` 改为装载加宽加 Q16 乘加原语 | 六处同收益，2 到 4× [推断] | 各滤镜逐值对拍 |
| EXR 块管线融合 | `ExrDecoder.cs:59-64,88-149` 每块 5 到 6 遍往返；`ExrCompression.cs:123-149` 去重排回拷 | 降到 2 到 3 遍 | EXR 四种压缩 × 两种像素类型 + oracle 对拍 |
| TIFF 平铺单遍 | `TiffCodec.cs:388-392,432-444` 双遍压缩；`457-481` 内部 tile 也逐像素裁剪 | 平铺 Deflate/LZW 的 CPU 约减半 [推断] | 平铺产物逐字节一致 + 段级计时 |
| VP8L 解码零中转 | `Vp8lDecoder.cs:197,271` 整帧 work 缓冲加末尾独立换序 | 省 1 到 2 遍整帧读写（1080p 约 16 到 32 MB） | `--kernel webp-pred-ab` + oracle 逐字节 |
| JPEG 444 FDCT 交错 | `JpegEncoder.cs:190-198` 三块顺序调用，方法间无 ILP | 段级 10 到 20%，端到端 3 到 6% [推断]，未测候选 | `--kernel jpeg-fdct-ab`，未达 1.3× 不接入 |
| EXR 编码单遍直写 | `ExrEncoder.cs:46,84-88,117-129` 每块 `new byte[8+payload]` 进 List 再整块拷进目标，NONE 档两次全图拷贝 | 省两次全图拷贝与每块分配 [推断]，非判定键 | 四种压缩 × 两种像素类型产物逐字节一致 |
| WuQuantizer 最近色 LUT | `WuQuantizer.cs:385-402` 每像素线性扫 ≤256 色；`75-79` 每次新建 4×1.15 MB long[] | 10 到 30×（PNG 有损调色板，非判定键）[推断] | 产物颜色数不超上限 + 逐值对拍 |

#### 第 3 档：体系级（需裁决）

判定 KPI：AOT 形态独立计算，不与 JIT 判定混用；工具先行，优化项待工具产出数据后再定。

| 项 | 内容 | 前提 |
|---|---|---|
| AOT A/B 工具 | 扩展 `aot-probe --timing` 为逐键、同程序前后交替，形成 AOT 侧可比数据 | 裁决“AOT 是否为性能第一形态” |
| AOT 定向优化 | 针对台账已记录的 ILC 弱项（PNG enc 慢 50%、TGA dec 慢 2.4×、循环整体弱 1.85×）做 Span 化与手写展开 | 上一项就位；无对照基线时只做前后 A/B |

### 4.3 明确不做

| 项 | 依据 |
|---|---|
| 熵段与算术解码指令级改造 | `perf-ledger` BL-68/79/119/120 等实测低于门槛 |
| 渐进系数 int16 存储 | 既有实测净负 |
| 4:2:0 行写出融合 | 台账已评估为净负 |
| AVX-512 | BL-136，Zen4 双泵无收益 |
| 自研 zlib | BL-135，跨度入口慢 6.4× 且产物不同 |
| 多线程 | C-13 |
| 按图像内容生成量化表 | 专利排除清单 |

## 5. 任务清单

规模约定（[推断]）：S 不超过 0.5 人日，M 为 1 到 2 人日，L 为 3 到 5 人日。规模只用于排期，不作为承诺。

### 5.1 S0 验收可信（不碰 `src/`）

| ID | 任务 | 涉及文件 | 验收标准 | 依赖 |
|---|---|---|---|---|
| T-V01 | 基准产物校验：解码逐像素、编码哈希加独立可解性 | `bench/ImgCs.Benchmarks/MatrixRunner.cs`、`FormatCases.cs` | 注入“快但错”的编码器变异，判定必须整批作废 | 无 |
| T-V02 | 哨兵接入每批 | `OracleKit.cs`、`MatrixRunner.cs` | 注入 10% 漂移，批次判无效；正常批不误红 | T-V01 |
| T-V03 | 门禁接主入口 | `tools/verify.sh`、`tools/mutation-replay.mjs`、`tools/compare-batches.mjs` | 变异清单命中时 `verify.sh` 退出非零；正常时代码 0 且耗时不显著增加 | 无 |
| T-V04 | 变异清单扩充 | `tools/mutation-replay.json` | 覆盖熵解码符号、IDCT 输出、反滤波选择、条带/块边界四类，任一变异必须 killed | T-V03 |
| T-V05 | 恒真断言替换 | `TiffTests.cs`、`StreamIoTests.cs`、`HighDepthOutputTests.cs`、`ResamplerSimdEquivalenceTests.cs` | 四个用例在对应实现改坏时转红 | 无 |
| T-V06 | 缺失判据补齐 | `WebpLossyTests.cs`、`RoundTripInvariantTests.cs`、`AnimationTests.cs` | 有损路径断言 maxErr ≤3；APNG/GIF/ANMF 合成逐像素；当前实现下 APNG OVER 用例先红 | 无 |

规模（[推断]）：T-V01 M、T-V02 S、T-V03 M、T-V04 M、T-V05 S、T-V06 M。

分段：T-V01 分两期，V01a 观察批（只记录不阻塞，S）再转 V01b 门禁（M）；T-V03 与 V01b 同批；T-A01 在 M-A 并行启动，不等 M-D。

### 5.2 S1 正确性修复（按族批量，逐项锁定测试）

| ID | 任务 | 覆盖缺陷 | 验收标准 |
|---|---|---|---|
| T-C01 | 尺寸守卫单一入口 | P0-A02 至 A06 | 帧枚举与容器路径全部复用 `ImageSizeLimits`；四类超大/负尺寸样本返回 `DimensionTooLarge` 或 `InvalidData`，无异常逃逸 |
| T-C02 | 偏移守卫单一入口（long 双判据后收窄） | P0-A01、A09、A11、A12、A14、A15 | 各格式构造最大偏移样本返回失败；`Try*` 全路径无越界异常 |
| T-C03 | 容器推进断言 | P0-A17、A10 | 空熵段样本快速返回 `InvalidData`；环状 IFD 的页计数在有限步内失败 |
| T-C04 | 目标全写保证 | P0-B01、B02、B03 | RLE 跳过块、缺条带、截断 VP8L 三类样本要么写默认值要么失败；`DecodeOverwriteTests` 补三类样本 |
| T-C05 | 动画合成公式 | P0-C01、C02 | APNG/ANMF 半透明叠加与手工期望逐像素一致；现有实现先红 |
| T-C06 | JPEG 采样倍率与不对称 | P0-C03 | Y=4/C=1 与 Cb≠Cr 样本逐像素与全解一致或显式拒绝；不再越界 |
| T-C07 | ScaleDenom 与 Region 组合 | P0-C04 | `ResolveOutputInfo` 应用缩放；区域坐标按输出坐标系校验；组合样本逐像素一致 |
| T-C08 | 确定性修复 | P0-C05、P1 的 TIFF 内联值 | TGA 头 18 字节全写；TIFF SHORT 内联写满 4 字节；复用脏缓冲两次编码产物哈希相同 |
| T-C09 | UnsharpMask 与 Crop 边界 | P0-C06、C07 | 纵向有变化的边缘图锐化与参考一致；Crop 超大坐标返回 `InvalidArgument` 不静默 |
| T-C10 | WebP 环路滤波 | P0-B04 | 接入后五语料 PSNR 与 maxErr 同时达标；判定批与产物哈希按新基线登记 |
| T-C11 | VP8 编码上界 | P0-C08 | 高熵 1920×1080 编码不抛异常；产物可被独立实现读回；上界公式补文档 |
| T-C12 | VP8 IDCT clamp | P0-C09 | 先按 RFC 6386 14.1 构造大系数样本取证，再决定 clamp 或拒绝 |

规模（[推断]）：T-C01 L、T-C02 L、T-C03 M、T-C04 M、T-C05 M、T-C06 M、T-C07 M、T-C08 S、T-C09 S、T-C10 M、T-C11 S、T-C12 S。

分段：T-C01 与 T-C02 先止血（逐点守卫，各 S）再收敛（统一入口，各 L）。止血入口限定四个：PLTE 条目、三处帧尺寸、TIFF 条带、VP8L 位流耗尽。收敛阶段每改一处必须跑同格式合法边界反例。

### 5.3 S2 结构性收益

| ID | 任务 | 验收标准 |
|---|---|---|
| T-O01 | PNG 解码展开层统一 | 五语料与 PngSuite 抽样逐像素一致；`--kernel png-dec` 展开段 ≥1.3×；判定批两批同向 |
| T-O02 | PNG CRC/inflate 融合 | InfoOnly 耗时与文件长度脱钩；CRC 等价对拍零失配；PNG 判定不退化 |
| T-O03 | PNG 编码直写与行流式 | 产物逐字节一致；1080p 编码分配与峰值下降；`--kernel` 不退化 |
| T-O04 | 门面池化 | 五种非 Rgba32 布局与方向重排的 `TryDecodeInto` 分配进入分配门禁；零整图 GC 分配 |
| T-O05 | 16 位升位向量化 | 逐值对拍；`--kernel pixelops` ≥2× |
| T-O06 | JPEG 量化表缓存 | 产物字节不变；`--kernel jpeg-fdct-ab` 有方向且出噪声带才接入 |
| T-O07 | JPEG 缩放去除法 | 缩放像素逐字节一致；缩放键段级 ≥1.3× |
| T-O08 | Imaging strip 执行器 | UnsharpMask 与 Convolution 现有用例全绿；大图峰值下降；六处内核逐值一致 |

规模（[推断]）：T-O01 L、T-O02 M、T-O03 M、T-O04 M、T-O05 S、T-O06 S、T-O07 M、T-O08 L。

### 5.4 S3 数据流重构

| ID | 任务 | 验收标准 |
|---|---|---|
| T-R01 | 重采样/卷积装载原语 | 六处逐值对拍；段级 ≥1.5× 才接入 |
| T-R02 | EXR 块管线融合 | 四种压缩 × 两种像素类型逐值一致；块段往返次数下降可观测 |
| T-R03 | TIFF 平铺单遍 | 平铺产物逐字节一致；Deflate/LZW 平铺段级 ≥1.3× |
| T-R04 | VP8L 解码零中转 | oracle 逐字节一致；`--kernel webp-pred-ab` 出带 |
| T-R05 | JPEG 444 FDCT 交错 | 产物字节不变；段级 ≥1.3× 才接入，否则登记证伪 |

规模（[推断]）：T-R01 L、T-R02 L、T-R03 M、T-R04 L、T-R05 M。

### 5.5 S4 体系级（gated）

| ID | 任务 | 门槛 |
|---|---|---|
| T-A01 | AOT 逐键 A/B 工具 | 用户裁决 AOT 为第一形态 |
| T-A02 | AOT 定向优化 | T-A01 就位且至少一个键有可复现的前后差异 |

规模（[推断]）：T-A01 M，在 M-A1 并行启动；T-A02 L，gated，不依赖 M-D 完成，只依赖 T-A01 的逐键数据。

## 6. 执行顺序与里程碑

| 里程碑 | 内容 | 出口判据 |
|---|---|---|
| M-A1 | T-V01a、T-V03、T-V05、T-V06；T-A01 并行启动 | 观察批跑通并产出报告；`verify.sh` 接入 mutation 与 compare-batches；恒真用例转红；AOT 逐键 A/B 工具可出数。本阶段不改 `src/` |
| M-A2 | T-C01 止血、T-C02 止血、T-C03、T-C04、T-C08；T-V01b | 四个止血入口的畸形样本失败、合法反例成功；全写与容器推进样本全绿；判定批转阻塞后仍可运行 |
| M-B | 其余 T-C、T-O01 至 T-O04 | 产品 P0 清零；PNG 判定两批不退化；分配门禁覆盖布局矩阵 |
| M-C | T-O05 至 T-O08、T-R01 至 T-R05 | 各性能项按“段级 ≥1.3× 且判定两批同向”逐项裁决，未达门槛登记证伪 |
| M-D | T-A02 | T-A01 数据支持下按键推进；不与 JIT 判定混用 |

拆 M-A 的原因：验收与止血是两个独立可交付单元，混在一起会让出口判据互相阻塞。止血阶段只做四个入口，不做全库统一改造。

出口补充：M-A2 起每个里程碑的出口都包含一次完整 fuzz 运行（FR-D-07 的 30 分钟口径），否则 P0 修复只覆盖已知样本。

每完成一个里程碑做一次 `checkpoint:` 提交；`src/` 改动与 `bench/tests/tools` 改动分开提交，架构级改动与微形态改动不得同提交。

## 7. 验收与门禁

| 层 | 规则 |
|---|---|
| P0 修复 | 先写红测试再修；每个 P0 至少一个锁定用例，修复前红修复后绿；三态验证（修复前、修复后、回退因子后） |
| 性能项 | `node tools/ab-verify.mjs` 段级 ≥1.3× 且往返 24 轮末 6 轮出噪声带；判定批两批同向；产物字节或哈希不变；全量测试与 `verify.sh` 全绿 |
| 产物变更 | 任何预期会改变产物的修复（TGA 头、TIFF 内联、WebP 滤波）先登记新基线，再更新 `perf-budgets.md` 防回潮锚 |
| 文档同步 | 新增或改变行为同步 `docs/format-scope.md`、`docs/requirements.md` 对应条目；能力位变化同步 `CodecCapabilityTable` 与 `capability-matrix.md` |
| 台账 | 新证伪登记 `perf-falsified-index.json` 与 `perf-ledger.md` 表 3；判定翻转更新表 4 |

## 8. 风险与裁决点

| 项 | 说明 | 建议 |
|---|---|---|
| NFR-02 与分配门禁冲突 | 需求写 1 KB/次，门禁基线为实测值加 10%（PNG 10.4 KB、JPEG 12.1 KB、WebP 27.6 KB） | 二选一并同步文档：改需求为“无整图分配、稳态不随尺寸增长”，同时更新 `perf-budgets.md` 第 1 节与分配门禁的判据注释；或按 T-O04 把解析对象图与行缓冲池化到 1 KB，此时 T-O04 扩为全部九格式 |
| WebP 环路滤波接入 | 会让 WebP 有损判定比值再退约 20%，但需求 2.4 要求 maxErr ≤3 | 正确性优先，接入并把滤波 SIMD 化列为后续独立性能项 |
| WebP 有损编码的 alpha | 当前静默丢弃透明像素 | 在 `WebpLossyEncodeOptions` 入口拒绝含透明像素输入，或补 ALPH 编码后恢复接受 |
| AOT 是否第一形态 | 判定体系目前用 JIT，发布形态是 AOT | 若确认，启动 T-A01/T-A02，并在 AOT 下重测 JPEG 跨程序集内联这类既有相反结论 |

## 9. 维护

- 本文件随任务推进更新状态列，不复制 `perf-thresholds.md` 的阈值与 `.ai/perf-ledger.md` 的明细。
- 每条任务完成后在对应缺陷行标注 `已修复（提交哈希）`；未完成项保留 ID，禁止静默删除。
- 季度复核时把本文件与 `docs/performance-plan.md` 第 5 节的阶段划分对齐，避免两套路线。

## 附录 A：各域审计建议全表与处置

正文只纳入结构性、可验证、与既有台账不冲突的项。本附录保留其余建议与处置，避免审计记录丢失。处置四类：已纳入（给任务 ID 或节号）、待取证（需实测或外部行为确认）、低优先（非判定键、收益低于门槛或已停投）、不重开（与既有台账或裁决冲突）、范围外。

低优先项的复活条件按三类触发器：①判定 worst 切换到该项覆盖的语料；②外部语料或 fuzz 出现该项相关失败；③所在格式进入优化轮或判定键翻转。命中任一即从附录移入正文任务表，未命中不排期。

### A.1 PNG

| 建议 | 处置 |
|---|---|
| 反滤波 filter 1/3/4 与 bpp≠4 走标量 | 待取证：判定语料全为 Paeth，需外部语料统计滤波分布 |
| 编码 `BuildRow` 与 `current→previous` 整行双拷贝 | 并入 T-O03 |
| 4K 编码上界越过 16 MB 池档后直分配 | 并入 T-O03 |
| 显式 ColorType 仍先跑全图扫描、`ContainsKey` 双哈希 | 低优先 |
| 五种滤波整行算完才比较，无 early-out | 低优先（上限约 2.7%） |
| 解码 inflate 写满整幅 raw 后再反滤波，可改行环 | 低优先（速度中性，内存项） |
| APNG 每帧压缩数据两次拷贝、重建合成 PNG、整画布 `ToArray` | 并入 T-C01 与 T-C05 的后续清理 |
| APNG 帧数与总字节无预算 | 并入 T-C01 |
| dispose/blend 越界值静默按 none/source、fdAT 序号不校验 | 待取证（规范边界） |
| delay 用 `Math.Round` 转毫秒造成累计漂移 | 低优先 |
| zlib 试压探针在回退路径重复执行 | 低优先 |

### A.2 GIF / QOI / BMP / TGA / PBM / Icon

| 建议 | 处置 |
|---|---|
| GIF 编码 alpha 扫描与量化统计两次全图读，可单遍化 | 低优先（GIF enc 判定已 stop） |
| MedianCut 用 `Comparer<int>.Create` 委托排序、每轮全量 `LargestRange` | 低优先（同上） |
| GIF 产物直写、LZW 输出缓冲从 2N 收到 1.5N、minCodeSize 自适应 | 低优先 |
| 调色板展开统一 256 项 LUT 加单次 32 位写（BMP 1/4/8bpp、RLE、ICO、TGA） | 低优先（BMP/TGA 已到内存带宽级） |
| BMP 16bpp 65536 项 LUT、RLE 整段 `Fill` | 低优先 |
| PBM `ScaleToByte` 每样本真实除法、ASCII 每样本切片 | 低优先 |
| QOI 每次解码 `new (byte,byte,byte,byte)[64]` | 低优先 |
| TGA `SamePixel` 每像素 2 到 3 次比较、24bpp 短段回退标量 | 低优先 |
| GIF 帧枚举每帧三次分配、`paletteTable` 死代码 | 并入 T-C01 修复时清理 |
| ICO 编码每帧 PNG 独立数组再拷贝 | 低优先 |
| BMP `Extract` 对重叠位域无校验、ICO 调色板索引越界整图失败、AND 掩码缺失静默跳过 | 待取证（需先按规范确认期望行为） |

### A.3 Imaging / Core / Primitives

| 建议 | 处置 |
|---|---|
| WuQuantizer 改 32³ 最近色 LUT | 已纳入第 2 档候选 |
| 卷积利用高斯核对称性（tap 减半） | 并入 T-O08 |
| Pad 先整幅填背景、Fit/Fill 额外整图 pass | 并入 T-O08 |
| Hue/Colorize 每像素 double HSV 往返 | 低优先（非判定键） |
| Compositing 每像素每通道 switch | 低优先 |
| Rotator/Affine 逐像素乘改增量步进、90/180/270 未短路 | 低优先 |
| BufferPool 档位上限、锁竞争与分档重设 | 待立项（需先改分配门禁口径） |
| `Filters.Layout` 对 a0=-1 无防御、`PooledBuffer` 释放后抛 NullReference、`AnimationFrame` 负尺寸不归一、`ZlibCompressor` 失败分支部分写入、Wu 尺寸校验 | 低优先（内部契约） |
| 16 位布局进入 Imaging | 范围外（ADR-017 只声明 5 种 8 位布局） |

### A.4 TIFF / EXR

| 建议 | 处置 |
|---|---|
| EXR 编码单遍直写 | 已纳入第 2 档 |
| TIFF 16 位与灰度按 (Photometric, SamplesPerPixel, 端序) 分层专用行循环 | 待立项（非判定键） |
| Predictor 16 位按端序双循环、TiffLzw 改开放寻址、Deflate 条带行级融合、LZW 二级前缀跳表 | 低优先 |
| TIFF 单条带导致解码整图条带缓冲、浮点编码整图 raw、流式入口整读 | 低优先（内存项，判定键不涉及） |
| TIFF 条带区间重叠/唯一性、标签数组计数上限、TileLength 校验、平铺与条带双标签优先级 | 待取证 |
| EXR 通道数无上限、混合 HALF/FLOAT 位深取 32、编码上界 int.Max 与 0 不一致、`TryEncodeFloat` 不校验 span 长度 | 低优先（非判定键，含一处契约不一致） |

### A.5 JPEG

| 建议 | 处置 |
|---|---|
| 缩放路径忽略扫描参数 | 已纳入 P0-C10 |
| 不拒绝 Ss=0 且 Se>0 | 已纳入 P0-C11 |
| 直写上界 6 B/px 的最坏余量约 18% | 待取证（若不足是堆破坏，优先于大多数性能项） |
| DHT 接受短码全 1（两个 1 位码） | 低优先（规范边界） |
| 每块先 Clear 64 个 int | 低优先（3 到 5%） |
| 系数条带先写 int 数组再读回做 IDCT、缩放仍反量化全部 64 系数、解析期与解码期各扫一遍熵段 | 低优先（非判定键或收益低于门槛） |
| SIMD 内核每次调用重建常量索引向量 | 低优先 |
| 约 120 行不可达的色度分支死代码 | 清理项，随下次拆分 |
| 两段式容量查询按 6 B/px 租缓冲，100 MP 约 600 MB | 低优先（大图两段式） |

### A.6 WebP

| 建议 | 处置 |
|---|---|
| `ConfigureDequant` 在 skip 判定前执行 | 并入 T-C10 同批（零风险小收益） |
| meta 组每符号两次整数除法、码表构建 15×N 排序、ColorIndex 与 SubtractGreen 标量、熵循环内读诊断开关 | 待立项（非判定键或外部流专属） |
| payload 全量拷贝、`_mbSubModes` 小数组、行缓冲每次租借、token 缓冲池化、编码两次全量拷贝、CodeTable 委托排序、BitWriter 合并写、hashHead 每遍 Fill、调色板也按 6 B/px 租缓冲、Predict16 的 V/H/TM 标量、距离 2 到 7 批量 | 低优先（判定键已到串行下界） |
| 有损编码不读 alpha | 裁决点，见第 8 节 |

### A.7 测试与基准设施

| 建议 | 处置 |
|---|---|
| capability-matrix 只查非空、可单向少行 | 并入 T-V03 |
| `ab-verify` 不跑正确性、band>5% 仍 exit 0、quick 档与判定档共用退出码、校准锚硬编码 | 并入 T-V03 |
| GC 屏障位于两侧之间而非每样本前、`MeasurePaired` 两侧轮数不等、`LastWarmupCount` 跨用例累积 | 并入 T-V01/T-V02 |
| JSON 缺 warmup/iteration/产物哈希/分配/ tier 证据 | 并入 T-V01 |
| `BufferTooSmall` 时双倍编码、`MemoryProbe` 忽略返回值、`ProductHashProbe` 缺四格式、有损 parity 测试内计时 | 并入 T-V01 |
| threshold-tally 未接、compare-batches 无退出码、verify 无超时 | 并入 T-V03 |
| BufferPool 守卫用例在 `#if DEBUG`、验证以 Release 跑 | 并入 T-V05 |
| WebP 测试全局开关不复位、xunit 无并行/超时配置、fuzz 无迭代超时与分配上限、ExternalCorpus 缺目录静默跳过、DependencyDirection 的 SIMD 判据可被 private 豁免、AnimationTests 用 0x2C 计数、mutation 任何非零退出都记 killed | 附录待办，随 T-V03 至 T-V06 分批处理 |

## 附录 B：冲突项与待取证清单

| 项 | 现状 | 需要的证据 |
|---|---|---|
| JPEG 渐进系数 int16 存储 | 与既有实测冲突，已判净负 | 若要重开，按既有口径复测并说明旧数据失效条件 |
| 4:2:0 行写出融合 | 台账已评估为净负 | AOT 形态下重测，或色彩转换批宽提升到 16 |
| JPEG 直写上界 6 B/px | 模拟最坏约 5.08 B/px，余量 18% | 用真实极端图构造超界样本，确认是否可能堆破坏 |
| JPEG 缩放忽略扫描参数、Ss/Se 组合 | 已列为 P0，未构造样本 | 单扫描渐进文件与 Ss=0/Se>0 两个最小样本 |
| VP8 IDCT 反量化溢出 | [推断]，未构造大系数流 | 按 RFC 6386 14.1 造样本，确认静默错像素或需 clamp |
| EXR RLE 与通道顺序 | 审计提出，外部 oracle 用例已反证为误报 | 无需动作；保留记录防止重复提案 |
| WebP 无损 m12 的 `Sse2.AndNot` 语义 | 审计认为与提交记录矛盾 | 汇编级复核或针对性 lane0 用例；产物对拍当前为一致 |
| NFR-02 的 1 KB 上限 | 需求与门禁基线冲突 | 用户裁决，见第 8 节 |

## 10. 实施状态（2026-12-04）

| 任务 | 状态 | 提交 / 证据 |
|---|---|---|
| T-V01a 产物校验（观察批） | done | `3c768e4`；256 批 15/15 无损 exact、12/12 编码读回成功，见 `docs/product-check-2026-12-03.md` |
| T-V01b 产物校验（阻塞批） | done | `MATRIX_PRODUCT_OBSERVE=1` 可退回观察；默认 decode 无损 exact、有损跨实现口径、encode 读回失败即整批非零 |
| T-V02 哨兵接入每批 | done | `9839553`；判定批（≥1920×1080 非 quick）批末对 PNG-noninterlaced/JPEG-baseline dec 在固定语料 Profiles[0] 上连续两次测量，Sentinel.Validate 比对同批漂移 ≤2% + 产物哈希；小尺寸/quick 跳过（亚毫秒键噪声）。selfcheck 注入 10% 判红、1920 PNG/JPEG 批哨兵 OK |
| T-V03 门禁接主入口 | done | `3c768e4`：verify.sh 第 19/20 步（mutation-replay + compare-batches --check-latest） |
| T-V04 变异清单扩充 | done | 熵解码符号、IDCT 输出、反滤波选择、条带边界四类，10/10 killed |
| T-V05 恒真断言替换 | done | `01dcffe`：TIFF 多页/Orientation、流式分配窗口、Rgb48 具体值、Resampler 真实表上界 |
| T-V06 缺失判据 | 部分 | APNG/ANMF 合成逐像素 done（`01dcffe`）；GIF 合成逐像素未做（disposal=2 语义属 P1 待取证）；有损 maxErr 断言按实测口径补齐 |
| T-C01 尺寸守卫止血 | done | `94c012a`/`1c55938`：PLTE 索引、GIF/APNG/WebP 帧尺寸、TIFF 条带数、VP8L 耗尽 |
| T-C02 偏移守卫止血 | 部分 | A11/A12/A14/A15 done（EXR/Exif/JPEG ICC）；A09 复核确认 BigTIFF 偏移已由 long 双判据覆盖 |
| T-C03 容器推进 | done | A10 环状 IFD `4de1340`；A17 空熵 SOS 不可复现无限循环，已加有限步失败回归用例（`39f761a`） |
| T-C04 目标全写 | done | `4de1340`/`39f761a`：BMP RLE 提前结束清空目标；B02/B03 由 T-C01 覆盖 |
| T-C08 确定性 | done | `4de1340`：TGA 头 18 字节全写、TIFF SHORT 内联写满 4 字节 |
| 额外修复（T-V01a 发现） | done | `496dd00`：WebP 无损调色板子图 distance 空码表（全部产物不可互操作）、APNG 子图重建 CRC 起点与池长度、两处动画 OVER 合成 |
| T-C05 动画合成 | done | `496dd00`（APNG/动画 WebP OVER 直通 alpha）+ 本轮锁定用例；GIF disposal 逐像素仍属 P1 待取证 |
| T-C06 JPEG 采样倍率 | done | 4× 采样显式拒绝、Cb/Cr 独立上采样（提交 `e723052` 后续） |
| T-C07 ScaleDenom 与 Region | done | 窗口条件改用输出宽；实测 TryReadInfo 已应用缩放，组合用例逐像素一致 |
| T-C09 UnsharpMask 与 Crop | done | 垂直趟独立缓冲（P0-C06）+ Crop 边界安全（P0-C07） |
| T-C10 WebP 环路滤波 | done | `LoopFilterFrame` 接入（对照流 FilterStats.Active>0 断言）；1920 批 31 键产物门禁全过，WebP-lossy dec 1.448（新锚）、产物 PSNR 57.2 |
| T-C11 VP8 编码上界 | done | token 预算 256→768 B/宏块 + RangeEncoder 写满保护 |
| T-C12 VP8 IDCT clamp | done | 反量化后钳到 int16；cat6 大系数样本两次解码一致 |
| T-O05 16 位升位向量化 | done | `ea5d770`；`--kernel pixelops` Rgba64 5.05×/Rgb48 5.60×（Rgb48 先字节域 Shuffle 压 alpha；Gray16 为步长 4 gather 实测 0.20× 保留纯标量）；956 测试全绿 |
| T-O06 JPEG 量化表 4 槽缓存 | done | `ea5d770`；`--kernel jpeg-quant-cache` 4 槽/1 槽 1.81×（段内省 44.6%，真实 4:2:0 切换更稀疏约 1/3）；产物不变 |
| T-O01 PNG 展开层统一 | 部分 | `0c58152` CT2/CT0 接入 PixelOps SIMD（RGB 展开 8.03→1.95 ms，4.1×）；`817559c` CT3 帧级 256×4 LUT（调色板展开 7.515→3.140 ms，2.39×，ThreadStatic 复用零分配）；16 位 LUT 实测 1.0610 不可判定（瓶颈在逐字节 ReadSample 与 4 通道写），BL-144 |
| T-O02 CRC/inflate 融合 | 完成 | `292588e` InfoOnly 首个 IDAT 停止（O(文件)→O(头部)）；`7c02870` 完整解码的 IDAT CRC 与 inflate 融合（inflate 提前结束后仍遍历剩余 IDAT 校验，等价性由 CRC 损坏/截断用例锁定）；实测总耗时 0.9996 不可判定（2.3 ms 预期未复现，CRC 与 inflate 各自顺序读），保留因语义等价且不退化 |
| T-O03 PNG 编码直写 | 待续 | .NET 无把 Span\<byte\> 包成可写 Stream 的公开 API（Span 不能作非 ref struct 类的字段、取底层数组无公开 API），06dc70a 直写与 SpanWritableStream 尝试均编译不可行，已回退；需压缩层改用 Unsafe 取数组或重写压缩流，风险高，暂不投入。filtered raw 行流式同待 zlib 流式接口 |
| T-O07 JPEG 缩放去除法 | 证伪 | `6bb8620` 新增 `--kernel jpeg-scaled`；FillRow 除法→右移段级 11.437→10.294 ms（1.11×，出 ±3.89% 噪声带但低于 1.3× 门槛），按门槛不接入，登记 BL-139 |
| T-O04 门面池化 | 完成 | `7ab56e8` 非 Rgba32 池化 + 分配门禁 7 布局 16 KB；`ba17eaa` Orientation 也统一池租借（ArrayPool 对 307200 级保留多块，双整图同时存活时两次 Rent 均命中，O-20 通过），中转路径零整图 GC 分配 |
| T-R03 TIFF 平铺单遍 | 证伪 | `0f7675a` 新增 `--kernel tiff-tiled-enc`；双遍 31.196 ms vs 单遍 31.395 ms（1.0064，噪声带 ±2.55% 内不可判定），产物逐字节一致但未达 1.3× 门槛，回退并登记 BL-140（FillTile 与 Deflate 不是该段瓶颈） |
| T-O08 Imaging strip | 部分 | `153c110` Resampler 滑动窗口 strip（96 MB→O(窗口×destWidth)）；`31cb54a` Blur/UnsharpMask strip 化（UnsharpMask 融合合成省两块整幅）；`9eca4af` FitBox 缩放直写目标中央区域（省整幅临时）。FillBox 需 Resize 子区域输出（含 Nearest 分支），保留 fill 尺寸临时，未做 |
| T-R05 JPEG 444 FDCT 交错 | 不立项 | BL-141（分析级）：三块 8 列并行需 24 个 Vector256 同时驻留，超 Zen4 的 16 个 YMM（必 spill），与 BL-134（8 列并行蝶形慢 14.5×）同族；方案自身预期 10-20% 段级低于 1.3× 门槛 |
| T-R01 重采样/卷积装载原语 | 证伪 | 共享 4 字节装载原语（uint + 两次 WidenLower）段级 GaussianBlur 1.0045 / UnsharpMask 0.9885（噪声带内不可判定），低于 T-R01 的 1.5× 门槛；JIT 已合并标量字节装载，回退并登记 BL-142 |
| T-R02 EXR 块管线融合 | 部分 | `a46856b`：ZIP 反变换免回拷，ScatterBlock 直读重排缓冲（每块省一遍 rawSize 写），24 EXR 测试逐值全绿；解压/反重排/反差分/散射的完整 2-3 遍融合待续 |
| T-R04 VP8L 零中转 | 证伪 | `25ba064` 新增 `--kernel webp-lossless-dec`；SubtractGreen 与末尾换序融合段级 9.449→9.601 ms（1.0160，噪声带内不可判定），标量散写抵消 SIMD 批量写，回退并登记 BL-143 |
| T-A01 AOT 逐键工具 | 完成 | `aot-probe --timing-keys`（9 格式 × dec/enc × 5 语料，同程序两轮交替）；AOT 发布成功并产出 1920 逐键数据（90 键，`bench/logs/aot-timing-keys-1920.log`） |
| T-A02 AOT 定向优化 | 数据结论 | AOT 数据：PNG enc WhiteNoise 207.9 ms（JIT 约 20 ms）根因在 BCL zlib 的 ILC 编译形态（自研 zlib 已被 BL-135 否决）；其余键 AOT 与 JIT 相当（TGA dec 0.24~4.45 ms 等），无本库可行的定向优化 |


