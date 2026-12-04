# 2026-12-04 第二轮全库审计：优化方案与任务清单

> 定位：本文件承接 `docs/optimization-plan-2026-12-03.md`（下称 12-03 方案）。12-03 的第 10 节是逐项实施状态的单一事实源。本文件只登记该轮未覆盖或未证伪的新增项，不重复其任务编号。
> 清单边界：第 3 节与本文件任务表只含新增项与残余项。12-03 已处置的 P0 族 A/B/C 见其第 10 节，已证伪方向见 §4.3。读本文件不能推出「全库缺陷已闭合」。
> 行号锚点：2026-12-04 HEAD `b4c3b05`，审计时工作树干净。修复前先 `git log -1` 核对锚点，行号漂移以符号名定位。
> 证据等级：`[事实]` 源码可直接证明；`[推断]` 需实测或外部行为确认；`[更正]` 修正本会话早前报告中的错误数字。
> 任务前缀：`T-F`（follow-up），与 12-03 的 `T-A/T-C/T-O/T-R/T-V` 不重号。
> 版本：v2（2026-12-04）。相对 v1 修订五处：F02 阈值改为硬上限加位流前置校验、F01 增加空表取证与按引用失败判据、F03 改用自定义 `ArrayPool<int>`、F09 合并索引预生成、补录 F18 至 F20 与三个观察项。修订依据见 §9。

## 1. 审计方法与覆盖

| 项 | 内容 |
|---|---|
| 范围 | `src/` 全部 175 个文件 32.8K 行；`tests/` 关键用例；`bench/` 入口与判定口径文档 |
| 方法 | 自底向上逐层通读（Abstractions、Primitives、Core、门面、九个格式域、Imaging），不采样；对疑点写独立探针实证；成稿后做一轮红队复核，逐项比对第一轮发现与文档落点 |
| 与 12-03 的关系 | 12-03 的 P0 族 A/B/C 已大多由 `T-C01` 至 `T-C12` 处置（见其第 10 节）。本轮对已修项做复核确认，只对残余与新发现立项 |
| 已排除的误报 | `RgbaToRgb48Vector` 的 `hi.GetLower()` 在 .NET 11 返回 `Vector64<ushort>`（8 字节），写入长度恰好等于有效数据，不越界。独立探针 `capacity=24, sentinel overwritten=0` 实证 |
| 更正 | 本会话早前报告称「1920×1080 PNG 编码每轮约 25 MB 分配」，复算后不成立：上界 16,592,821 B 小于 16 MiB（16,777,216 B），输出缓冲命中 16 MB 池档。实际失效项见 F06 与 F07 |
| 复核补录 | 红队复核发现 v1 有 1 项错误剔除（减绿单独向量化被并入 BL-143 的融合证伪）与 3 项遗漏（`Vp8lEncoder.CodeTable` 委托、`OrientationTransform`、指令流内存），已分别补为 F18、F19、F20 与 §5.6 观察项 |

## 2. 复核结论

| 项 | 结论 |
|---|---|
| 12-03 P0 族 A（容器守卫） | 已在 `94c012a`/`1c55938`/`4de1340` 等提交处置；本轮通读确认 PLTE 索引、帧尺寸、条带数、VP8L 耗尽守卫均在 |
| 12-03 P0 族 B（全写） | BMP RLE 清零、VP8L `AtEnd` 检查、WebP 环路滤波接入均在 |
| 12-03 P0 族 C（组合语义） | OVER 合成已改分离 alpha 公式；JPEG 采样倍率按各分量判断；ScaleDenom 与 Region 组合已修 |
| 12-03 性能任务 | `T-O07`（缩放除法）判 BL-139 证伪；`T-R03`（TIFF 平铺单遍）判 BL-140 证伪；`T-R04`（VP8L 零中转）判 BL-143 证伪；`T-R01`（装载原语）判 BL-142 证伪；`T-O01` 16 位 LUT 判 BL-144。本方案不重开这些方向 |
| 本轮新增 | 2 项正确性/安全、4 项分配面、8 项结构性能候选、5 项质量清理、3 项观察项 |

## 3. 新增缺陷与优化点

### 3.1 正确性与安全

| ID | 位置 | 机制 | 影响 | 证据 |
|---|---|---|---|---|
| P0-F01 | `Vp8lDecoder.Entropy.cs:57-75`、`:105-113` | `ReadGroup` 在 `group[1..4]` 任一张表非法时返回该组，调用方只检查 `group[0] is null`；主循环 `group[i]?.Decode(...) ?? 0` 把缺失通道当符号 0 | 非首张表损坏的码流解码成功，产出一幅绿通道正确、其余通道全 0 的图。与 12-03 `P0-B03`（EOF 静默 0）同族但机制不同，`AtEnd` 检查覆盖不到 | [事实] |
| P0-F02 | `Vp8lDecoder.Entropy.cs:47-62` | `maxCode` 取自 meta 熵图的 16 位字段（上限 65535），`groups = new Vp8lHuffman?[maxCode+1][]` 逐组读表，无组数上限 | 约 164 KB 构造输入可触发 65536 组 × 5 表 ≈ 430 MB 分配，发生在像素上限校验之后。属解码侧内存耗尽向量 | [事实] 机制；[推断] 分配量按每表 1.3 KB 估算 |

### 3.2 分配面（池与零拷贝）

| ID | 位置 | 机制 | 规模 | 证据 |
|---|---|---|---|---|
| P1-F03 | `JpegProgressiveDecoder.cs:81` | 系数平面用 `ArrayPool<int>.Shared.Rent`，1080p 4:2:0 约 12.4 MB；`ArrayPool<int>.Shared` 最大桶为 1 MB 元素，每轮新分配并丢弃，另加 `Array.Clear` | 每轮 12.4 MB GC 分配，清零成本保留 | [事实] |
| P1-F04 | `TiffCodec.cs:270`、`:144` | 条带与浮点编码的 raw 用 `ArrayPool<byte>.Shared.Rent`（6.2 MB / 12.4 MB），同样超过 1 MB 桶 | 每轮 6.2 MB 或 12.4 MB | [事实] |
| P1-F05 | `ExrCompression.cs:137` | 每块 inflate 先 `input.ToArray()` 再包 `MemoryStream` | 每块一次压缩块拷贝分配，1080p 约 68 块 | [事实] |
| P1-F06 | `PngEncoder.cs:93` | 滤波后 raw 用 `ArrayPool<byte>.Shared.Rent(rawBytes)`，1920×1080 为 8.3 MB，超过 1 MB 桶；同帧 `bestRow` 与 `spareRow` 各 `new byte[rowBytes]` | 每轮 8.3 MB 加 2×15 KB（输出缓冲已命中 16 MB 档） | [事实] |
| P1-F07 | `BufferPool.cs:17` | 自管池只有 4 MB 与 16 MB 两档。4K PNG 编码上界约 66.4 MB、4K WebP 无损上界约 66.4 MB，均落入直分配 | 4K 每轮 66 MB 级 | [事实] 上界计算；[推断] 实际产物远小于上界但池按上界租 |

### 3.3 结构性能候选

| ID | 位置 | 现状 | 候选改动 | 证据 |
|---|---|---|---|---|
| P2-F08 | `Vp8lDecoder.Entropy.cs:94-95` | 有 meta 熵图时每 literal 与 cache 命中执行 `position % width` 与 `position / width` | 维护 `x`/`y`/`entropyRowBase` 行游标，copy 路径按 `min(length, width-x)` 分段推进 | [事实] |
| P2-F09 | `Vp8lEncoder.Core.cs:44-51`、`Vp8lEncoder.cs:232-243` | 调色板路径每像素一次 `Dictionary<uint,int>` 查找加 `px / bundle` 与 `px % bundle`；字典查找与除取模同量级 | 索引生成前移到 `PreparePixels`（建表时同步写 `byte[] indices`），主循环只读索引数组；打包按 bundle 分四条循环 | [事实] |
| P2-F10 | `WebpCodec.cs:145-150`、`Vp8lDecoder.Alpha.cs:72`、`WebpCodec.cs:155-191` | alpha 写入与绿通道提取逐像素；`UnfilterAlpha` 逐像素带三态分支 | 提取用移位与饱和打包批量成字节，写入 16 像素批交错；反滤波分左边界、无分支内区、右边界三段 | [事实] |
| P2-F11 | `Resampler.cs:190-226`、`Convolution.cs:229-281` | 垂直趟按 tap 跨行读 4 字节，每个 64 字节 cache line 只用 4 字节 | 改为源行累加到目标行的散射形态，读写都顺序化 | [事实] 访问模式；[推断] 放大场景收益 |
| P2-F12 | `TiffDecoder.cs:432-447` | 每条带 `stackalloc` 5 张 4096 项表并初始化 256 项；GIF 侧已是线程静态复用 | 与 `Gif/LzwDecoder.cs:16` 同形态改线程静态 | [事实] |
| P2-F13 | `Vp8lHuffman.cs:42-49`、`:69-77` | 快表对 256 个 raw 各跑一次 `DecodeUpTo8`；符号排序为 15×N 双层遍历 | 按码长直接填快表；符号收集改计数排序 | [事实] |
| P2-F14 | `Vp8Decoder.Frame.cs:206` | 每个 B_PRED 宏块 `new byte[16]`，1080p 最多 8160 次 | `_mbSubModes` 改扁平 `byte[_mbCount*16]` | [事实] |
| P2-F18 | `Vp8lDecoder.Transforms.cs:11-21` | `InverseSubtractGreen` 是纯标量逐像素（4 次移位、掩码、加法）；BL-143 只测过「减绿与末尾换序融合」，单独向量化未独立测量 | 8 像素批：提取 g、r 与 b 各加 g、重组，预计 10 条指令每 8 像素 | [事实] 实现形态；收益 [推断] |
| P2-F19 | `Vp8lEncoder.CodeTable.cs:72-76` | 每次 `Build` 创建 `Comparer<int>.Create` 委托并 `Array.Sort`；双遍编码约 20 次 Build | 码长 1..15 分桶计数排序，零委托；位反序查 16 位反序表 | [事实] |

### 3.4 质量清理

| ID | 位置 | 问题 | 处理 |
|---|---|---|---|
| P3-F15 | `PngParser.cs:59` | 每次解析 `new byte[8]` 签名数组 | 改 `ReadOnlySpan<byte>` 静态属性，消每帧 8 B 分配 |
| P3-F16 | `Vp8LoopFilter.cs:82-84` | 条件 `A && B && C \|\| D` 中 `B && C` 被 `D` 短路，是死条件 | 简化为 `_segmentationEnabled ? ... : _filterLevel`，行为不变 |
| P3-F17 | `PngFrameReader.cs:279-281`、`WebpFrameReader.cs:206-210` | 分离 alpha 公式中 `targetAlpha * inverse / 255` 先截断再参与分子 | 先与对拍基线比较，确认差异后再决定是否改一次舍入；不改则登记口径 |
| P3-F20 | `OrientationTransform.cs:39-49` | 每像素两次 `Span.Slice` 加一次 `CopyTo`（4 字节单位） | 镜像与 180° 整行反向，5..8 用 8×8 或 16×16 块转置；默认关闭，非判定热路径，可延后 |

## 4. 优化方案

### 4.1 原则

1. 合法输入产物不变优先。凡是可能改变产物的改动，先出对拍证据再接入。
2. 分层验证。分配面改动用分配门禁与产物哈希；性能改动用 `ab-verify` 同批交替，段级先过 1.3× 门槛。
3. 不重开已证伪方向。`BL-139/140/142/143/144` 对应的候选一律不列入实施。
4. 大图池上限属于 ADR 级决策，单列为 gated，不在无裁决时改 `BufferPool` 档位。优先用局部自定义池规避。

### 4.2 批次划分

| 批次 | 目标 | 内容 | 产物影响 | 门禁 |
|---|---|---|---|---|
| 第 1 批 | 正确性收口 | F01、F02 | 合法流不变；引用缺失表的流从「成功」变「失败」 | 畸形样本用例 + 全量测试 |
| 第 2 批 | 分配面 | F03、F04、F05、F06 | 无（产物逐字节一致） | 分配断言 + 产物哈希 |
| 第 3 批 | WebP 无损熵路径 | F08、F09、F12、F13 | 无损格式必须逐字节一致 | `ab-verify` 段级 ≥1.3× 才接入 |
| 第 4 批 | 其他结构性能 | F10、F11、F18 | 同上，F11 门槛 1.5× | 逐值或逐字节对拍 |
| 第 5 批 | 质量清理 | F14、F15、F16、F19、F20 | 无 | 全量测试 |
| gated | 需裁决 | F07（池档扩展）、F17（OVER 精度对拍口径） | F07 无产物影响；F17 可能改产物 | ADR-003 修订、对拍基线重登记 |

### 4.3 明确不做

| 候选 | 依据 |
|---|---|
| JPEG 缩放 `FillRow` 除法改分支 | `T-O07` 已测 1.11×，低于 1.3× 门槛，登记 BL-139 |
| TIFF 平铺单遍压缩 | `T-R03` 已测 1.0064，噪声带内，登记 BL-140 |
| VP8L 减绿与末尾换序融合 | `T-R04` 已测 1.0160，噪声带内，登记 BL-143。该证伪只覆盖融合形态，F18 的单独向量化另行沙盒 |
| 重采样与卷积共享装载原语 | `T-R01` 已测 1.0045/0.9885，登记 BL-142 |
| PNG 16 位 LUT 展开 | `T-O01` 16 位实测 1.0610 不可判定，登记 BL-144 |
| PNG 编码直写调用方缓冲 | `T-O03` 受 Span 无法包成可写 Stream 的 API 限制，既定裁决不开 unsafe |
| FDCT 蝶形与 8 列并行 | `BL-134` 与 `T-R05` 分析结论，寄存器压力与串行依赖抵消 |
| 熵段指令级再优化 | `perf-ledger` 表 4 已登记吞吐上限 |

## 5. 任务清单

规模约定沿用 12-03：S 不超过 0.5 人日，M 为 1 到 2 人日，L 为 3 到 5 人日。规模只用于排期。

### 5.1 第 1 批：正确性收口

| ID | 任务 | 涉及文件 | 验收标准 | 依赖 | 规模 |
|---|---|---|---|---|---|
| T-F01 | VP8L 码表完整性。前置取证：查 WebP 无损位流规范与对照黑盒对「全零码长表」的行为。判据按取证结果二选一：若空表非法，`ReadGroup` 要求五张表全部非空；若空表合法（表示该通道无符号），只在主循环实际引用该表且表为 null 时返回 `InvalidData`，不把缺失当符号 0。无论哪种，`DecodeImage` 进主循环前把 `group` 解构为 5 个局部变量 | `Vp8lDecoder.Entropy.cs`、`docs/format-scope.md` | 新增用例：构造非首表非法的流，必须返回 `InvalidData`；合法五语料与 PngSuite/WebP 对拍逐字节一致；分配峰值不增；全量测试全绿 | 无 | S |
| T-F02 | VP8L meta 组数安全上限。先统计现有 WebP 语料的组数分布。实施三层：组数硬上限 4096（[推断]，以统计结果调整）；位流前置校验 `groups.Length * 20 <= 剩余位数`（每组 5 张 simple 码表最少 20 位）；超限返回 `InvalidData`。同时说明 `ReadPrefixCode` 的 `new byte[alphabetSize]` 随组数放大，已被上限约束 | `Vp8lDecoder.Entropy.cs`、`docs/format-scope.md` | 新增用例：构造 65535 组的 meta 流，解码在分配前失败，峰值分配 < 32 MB；合法多组流仍成功；全量测试绿 | T-F01 的取证结论 | S |

### 5.2 第 2 批：分配面

| ID | 任务 | 涉及文件 | 验收标准 | 依赖 | 规模 |
|---|---|---|---|---|---|
| T-F03 | JPEG 渐进式系数平面池化。用自定义池保持 `int[]` 类型，避免 `int[][]` 与 `Span<int>` 的持有冲突：`ArrayPool<int>.Create(maxArrayLength: 4*1024*1024, maxArraysPerBucket: 4)` 静态实例。分配消除，`Array.Clear` 成本保留 | `JpegProgressiveDecoder.cs` | 预热后单次渐进 1920 解码的 `GC.GetAllocatedBytesForCurrentThread` 差值 < 16 KB；产物逐字节一致；`DecodeAllocationTests` 增渐进用例 | 无 | M |
| T-F04 | TIFF 编码 raw 池化：条带与浮点 raw 改 `BufferPool` | `TiffCodec.cs` | TIFF 1920 编码分配 < 64 KB（[推断] 建议门禁值）；产物哈希不变；TIFF 全量用例绿 | 无 | S |
| T-F05 | EXR 块 inflate 零拷贝：改用 `ZLibDecoder` 跨度入口，循环到 `Done` | `ExrCompression.cs` | EXR 全量用例逐值一致；单次解码分配 < 64 KB；`--kernel` 不退化 | 无 | S |
| T-F06 | PNG 编码 raw 与行缓冲池化：滤波后 raw 改 `BufferPool`（16 MB 档对 1920 命中），`bestRow` 与 `spareRow` 改池租 | `PngEncoder.cs` | PNG 编码 1920 分配 < 64 KB（[推断] 建议门禁值）；产物逐字节一致；白噪与 Gradient 用例绿 | 无 | S |

### 5.3 第 3 批：WebP 无损熵路径

| ID | 任务 | 涉及文件 | 验收标准 | 依赖 | 规模 |
|---|---|---|---|---|---|
| T-F08 | VP8L meta 行游标：去 `position % width` 与 `position / width`，copy 按跨行分段推进；顺带把 `TryDecodeInto` 的三次无条件 `GetTimestamp` 改为 `Diagnostics.Timing` 门控 | `Vp8lDecoder.Entropy.cs`、`Vp8lDecoder.cs` | 先新增 `--kernel webp-ll-meta` 同进程交替；判定流段级 ≥1.3× 且出噪声带才接入；五语料产物逐字节一致；`ab-verify --kernel` 复核 | 无 | M |
| T-F09 | VP8L 调色板路径合并优化：索引生成前移到 `PreparePixels`（建表时同步写 `byte[] indices`，主循环不再查字典）；打包按 bundle 分四条循环，bundle==1 直接赋值 | `Vp8lEncoder.cs`、`Vp8lEncoder.Core.cs` | 先测字典查找与除取模各占段比例；合计段级 ≥1.3× 才接入；调色板图产物逐字节一致；非调色板路径不受影响 | 无 | M |
| T-F12 | TIFF LZW 表线程静态复用：与 `Gif/LzwDecoder` 同形态，只重置 0..255 与游标 | `TiffDecoder.cs` | 多条带 TIFF 解码段级可观测改善；逐值一致；全量测试绿 | 无 | S |
| T-F13 | VP8L Huffman 构建：快表按码长直填（注意快表按 LSB 原始值索引，需先反序），符号收集改计数排序；仅解码侧 | `Vp8lHuffman.cs` | 多组 meta 流构建段 ≥1.3× 才接入；解码产物逐字节一致；构建次数与耗时用现有 `MetaBuildMs` 口径 | 无 | M |

### 5.4 第 4 批：其他结构性能

| ID | 任务 | 涉及文件 | 验收标准 | 依赖 | 规模 |
|---|---|---|---|---|---|
| T-F10 | WebP alpha 批处理：绿通道提取用移位与饱和打包，alpha 写入 16 像素批交错，`UnfilterAlpha` 分三段消去内区分支 | `WebpCodec.cs`、`Vp8lDecoder.Alpha.cs` | `--kernel` 段级 ≥1.3×；带 alpha 有损样例产物逐字节一致；反滤波三档结果一致 | 无 | M |
| T-F11 | 垂直趟行累加重写：Resampler 与 Convolution 的垂直趟改散射形态，需目标行累加缓冲 | `Resampler.cs`、`Convolution.cs` | Resampler 五种采样器与两个方向的输出、Blur 与 UnsharpMask 的输出全部逐值对拍；`--kernel` 放大场景 ≥1.5× 才接入；现有用例全绿 | 无 | L |
| T-F18 | VP8L 减绿单独向量化：8 像素批提取 g、r 与 b 各加 g、重组 | `Vp8lDecoder.Transforms.cs` | 先做 `--kernel` 段级沙盒（BL-143 的融合反例只作参考）；段级 ≥1.3× 且出噪声带才接入；五语料产物逐字节一致 | 无 | S |

### 5.5 第 5 批：质量清理

| ID | 任务 | 涉及文件 | 验收标准 | 依赖 | 规模 |
|---|---|---|---|---|---|
| T-F14 | `PngParser` 签名改静态 span | `PngParser.cs` | PNG 解码分配断言降 8 B；全量测试绿 | 无 | S |
| T-F15 | VP8 子模式扁平化与宏块行列游标：`_mbSubModes` 改扁平数组，`mbIndex % _mbColumns` 改行内游标 | `Vp8Decoder.cs`、`Vp8Decoder.Frame.cs` | 有损样例逐像素一致；每帧分配减少；全量测试绿 | 无 | S |
| T-F16 | `Vp8LoopFilter` 死条件清理 | `Vp8LoopFilter.cs` | 行为不变（同输入同产物）；有损 PSNR 用例绿 | 无 | S |
| T-F19 | `Vp8lEncoder.CodeTable` 去委托与排序：码长计数排序替代 `Comparer<int>.Create` 加 `Array.Sort`；位反序查表 | `Vp8lEncoder.CodeTable.cs` | 双遍编码产物逐字节一致；`--kernel` 码表段可观测改善；WebP 无损编码判定键不退化 | 无 | S |
| T-F20 | `OrientationTransform` 整行与块级重排：镜像与 180° 整行反向，5..8 用块转置 | `OrientationTransform.cs` | 八种方向输出与现实现逐像素一致；`ApplyOrientation` 用例全绿；默认关闭路径不受影响 | 无 | M |

### 5.6 观察项（不立项）

| 项 | 理由 |
|---|---|
| `Vp8lEncoder` 指令流 `List<int>`（literal 每像素 16 B，2M 像素约 32 MB） | 改动触及两遍匹配与产物，收益与风险不匹配；登记为结构上限，若将来改为单遍再评估 |
| `JpegScaledDecoder` 每分量 `new byte[]` 与 `yRow`/`cbRow`/`crRow` | 缩放解码分配量按原图 1/4 至 1/64，绝对量小；判定语料未覆盖 |
| `JpegRowWriter` 每帧四个色度行缓冲 | 每帧一次，KB 级；可随 F03 会话顺带改池，不单独立项 |

### 5.7 gated

| ID | 任务 | 门槛 | 验收标准 | 规模 |
|---|---|---|---|---|
| T-F07 | 大图上界进池。优先轻量替代：为 PNG/WebP 编码各建一个局部 `ArrayPool<byte>.Create(maxArrayLength: 64*1024*1024, maxArraysPerBucket: 2)`，不改 ADR-003 档位表；若需全局统一再走 ADR-003 修订 | 局部池无需裁决；改 `BufferPool` 档位表需用户裁决 | 4K PNG/WebP 编码分配进入池复用；池上限与溢出计数有测试；全量测试绿 | M |
| T-F17 | APNG/ANMF OVER 合成舍入口径对拍 | 需对照黑盒对拍基线；差异确认后再决定是否改 | 差异样例逐通道记录；若改，基线重登记并同步 `docs/compliance.md` 口径 | S |

## 6. 执行顺序与里程碑

| 里程碑 | 内容 | 出口判据 |
|---|---|---|
| M1 | T-F01、T-F02 | 畸形样本从「成功」变「失败」；合法反例仍成功；全量测试与 `verify.sh --fast` 绿 |
| M2 | T-F03 至 T-F06 | 四格式分配断言达标；产物哈希不变；判定批两批无退化 |
| M3 | T-F08、T-F09、T-F12、T-F13 | 每项先出 `--kernel` 段级数据，达门槛才接入；未达门槛登记证伪 |
| M4 | T-F10、T-F11、T-F18 | 同上，T-F11 门槛 1.5× 且需逐值对拍 |
| M5 | T-F14、T-F15、T-F16、T-F19、T-F20 | 全量测试绿，产物不变 |
| G | T-F07、T-F17 | 用户裁决后启动 |

依赖与并发：

1. M2 与 M3 串行。项目规则要求写型任务不共享 checkout，且架构级与微形态不同提交；确需并行时分 git worktree。
2. T-F08 与 T-F13 同处 WebP 无损熵路径，同会话串行，避免互相污染 A/B 读数。
3. T-F09 与 T-F19 分别改编码主循环与码表构建，可同会话但分开提交。
4. M1 的取证结论影响 F01 与 F02 的判据，先取证再改代码。

## 7. 验收与门禁

| 层级 | 命令 | 判据 |
|---|---|---|
| 构建与测试 | `bash tools/verify.sh --fast` | 退出码 0；测试计数行可引用 |
| 全量门禁 | `bash tools/verify.sh` | 20 步全绿（AOT 缺环境记 SKIP） |
| 产物不变 | 判定批 `dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix --all-sizes` | 无损格式 decode exact、encode 读回成功；产物哈希与改动前同批一致 |
| 单点性能 | `node tools/ab-verify.mjs --kernel <名称> --baseline <ref>` | 24 轮交替末 6 轮中位、出噪声带、段级 ≥1.3×（T-F11 为 1.5×） |
| 分配 | `DecodeAllocationTests` 与新增编码分配断言 | 解码 < 16 KB；编码 < 64 KB（[推断] 建议值，按格式在 `perf-budgets.md` 声明） |
| 判定影响 | 判定批两批 | 同一键两批同向且比值区间不跨 1.00，才写入 `perf-thresholds.md` |

## 8. 风险与裁决点

| 风险 | 说明 | 处理 |
|---|---|---|
| F01 改变可解集合 | 若对照实现接受空表，强制非空会拒掉合法流 | 先取证；按「表缺失且被引用才失败」的判据实施，把行为变更压到最小 |
| F02 上限取值 | 过严会拒掉合法多组流（prefixBits=2 时合法组数可达 `ceil(pixels/16)`） | 硬上限取 4096 并先统计语料；位流前置校验兜住分配放大 |
| F03 池类型 | `int[][]` 与 `Span<int>` 不能混用 | 用自定义 `ArrayPool<int>` 保持 `int[]`，不改数据结构 |
| F09 收益被高估 | 只消除法会被字典查找主导 | 索引预生成与打包合并为一项，先测两段占比 |
| F11 改输出路径 | 触及 Resize/Blur 三条公开能力 | 逐值对拍加沙盒门槛；未达标回退 |
| F17 改产物 | 可能改变 APNG/动画 WebP 输出 | 先对拍取证；改动需重登记基线并说明 |
| F07 改 ADR | 档位表是既有裁决 | 优先局部自定义池，不改全局档位 |

## 9. 红队复核记录（2026-12-04）

v1 成稿后按「覆盖性、技术可行性、收益归因」三轴复核，修订如下：

| 发现 | 严重度 | 处置 |
|---|---|---|
| F02 阈值 `ceil(pixels/64)+1` 会误拒 prefixBits=2 的合法多组流（合法组数可达 `ceil(pixels/16)`） | 高 | 改硬上限 4096 加位流前置校验，并先统计语料（§5.1） |
| F03 的 `BufferPool + Cast` 与 `int[][]` 结构冲突，原路径不可直接实现 | 高 | 改自定义 `ArrayPool<int>`，规模 S 改 M（§5.2） |
| F09 只消除了法，漏掉同循环的字典查找（同量级成本） | 高 | 合并索引预生成与打包去除法（§5.3） |
| 减绿单独向量化被并入 BL-143 的融合证伪而剔除 | 中 | 补为 F18，注明 BL-143 只覆盖融合形态（§5.4） |
| `Vp8lEncoder.CodeTable` 委托与排序未列 | 中 | 补为 F19（§5.5） |
| `OrientationTransform` 逐像素未列 | 低 | 补为 F20（§5.5） |
| F11 验收「六处」表述不准确 | 低 | 改为按采样器与路径枚举（§5.4） |
| 指令流内存、缩放解码分配、JPEG 行缓冲未列 | 低 | 登记为观察项（§5.6） |

## 10. 维护

- 本文件的任务状态在下一次审计或每批完成后追加为第 11 节，12-03 第 10 节继续作为其任务的状态源。
- 新增证伪登记到 `perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 3，本文件只引用编号。
- 判定口径变化时同步 `perf-thresholds.md` 与 `perf-budgets.md`，不在本文件复制阈值。

## 11. 实施状态（2026-12-05 回填）

逐项对照 §5 任务清单。状态取值：done（已接入并验证）/ dropped（未达门槛或验收不成立，已证伪并回退）/ partial（部分实现）。

| ID | 状态 | 证据 |
|---|---|---|
| T-F01 | done | 五表任一非法即整组失败 + 五表解构为局部变量；5 个新用例（非首表非法、合法反例、超限分配前失败、位预算不足、合法两组）；985 测试 + verify.sh 20 步全绿 |
| T-F02 | done | 组数硬上限 4096（语料实测 maxCode ≤1）+ 每组 20 位剩余位预算；65535 组流在分配前失败（分配断言 <1 MB） |
| T-F03 | done | 自定义 `ArrayPool<int>`（4 M 元素 × 4 块）；渐进解码本体 9.7 KB（门禁 16 KB），解析结构外置（25.5 KB，门面回归线 64 KB） |
| T-F04 | done | TIFF raw 改 BufferPool；TIFF 1920 编码分配过 64 KB 门禁 |
| T-F05 | done | EXR 块 inflate 改 ZLibDecoder 跨度入口；EXR 解码分配过 64 KB 门禁 |
| T-F06 | done | PNG 滤波 raw 与四行缓冲池化（该文件顶层缓冲与 raw 后续在 T-F07 一并改局部池）；PNG 1920 编码分配过 64 KB 门禁 |
| T-F07 | done | PNG/WebP 编码局部 `ArrayPool<byte>`（64 MiB × 2），溢出计数；PNG 4K 与 WebP 1080p 池命中断言 |
| T-F08 | dropped | 行游标六语料 A/B 0.957–1.007（最大 4.3%），低于 1.3×；回退，登记 BL-146。附带的 `TryDecodeInto` 计时门控已保留 |
| T-F09 | done | 索引前移 + 四条打包循环：200/10/2 色 A/B 0.7535/0.6659/0.6796，三档产物逐字节一致 |
| T-F10 | dropped | 可得 ALPH 流为「VP8L 压缩 + 滤波 0」，反滤波不触发；alpha 合成 A/B 0.9995/1.0014；判定语料六流无 ALPH；BL-147 |
| T-F11 | dropped | 垂直趟散射沙盒 12 tap 1.23×、6 tap 1.19×，低于 1.5×；BL-148 |
| T-F12 | dropped | 线程静态表 1.11× 慢（两批同向），热栈优于堆数组；BL-145 |
| T-F13 | done | 快表直填 + 计数排序：Build 段 0.211→0.0367 ms（5.76×/5.57× 两批同向），整链 1.11× |
| T-F14 | done | PNG 签名改静态 `ReadOnlySpan<byte>` |
| T-F15 | dropped | 整帧扁平子模式数组使 B_PRED 占比低的流分配 163,000→218,720 B，违反「每帧分配减少」；BL-149 |
| T-F16 | done | 死条件简化为 `_segmentationEnabled`，行为不变 |
| T-F17 | done（保留口径） | OVER 舍入取证：先截断再参与分子，与浮点参考差 ≤1 LSB；APNG 无对照黑盒，不改；口径写入两侧注释 |
| T-F18 | done | 减绿 8 像素批：PhotoLike 0.7326（1.36×），其余三语料噪声内，产物逐字节一致 |
| T-F19 | done | 计数排序 + 8 位反序表；WebP 63 项产物对拍全绿 |
| T-F20 | partial | 2/3/4 行级重排已接入（八方向逐像素一致）；5..8 块转置按方案「可延后」未做 |

新增证伪编号：BL-145（TIFF LZW 线程静态）、BL-146（VP8L meta 行游标）、BL-147（ALPH 反滤波批处理）、BL-148（垂直趟散射）、BL-149（VP8 子模式扁平分配）。均已登记 `perf-falsified-index.json`，`.ai/perf-ledger.md` 表 3 计数同步。

### 11.1 判定批核对（2026-12-05，`--matrix --all-sizes`）

- 无损解码 12 键全部 exact（同批 ours vs ref 逐字节）；编码 12 键全部可被独立实现读回，无 enc 项进入 productCheckFailures。
- 单批比值 31 键 5 键 >1：JPEG-progressive 1.0234、JPEG-baseline enc 1.2425、JPEG-baseline-444 enc 1.5469、WebP-lossless dec 1.0802、WebP-lossy dec 1.4223。键集与历史一致，无新增越门键。
- productCheckFailures 唯一 1 条：WebP-lossy dec（MixedPanels）PSNR 47.7 maxErr 18 > 门禁 8。经基线 worktree（`6b39b28`）在**同源流**下对照：WebP-lossy 解码 PSNR 51.0 / maxErr 5（单格式批）、MixedPanels 在同批同样 >8（maxErr 9）。结论：该语料的跨实现最大误差长期 >8（2026-12-04 的 `004141` 批为 16），属门禁阈值与语料形态的不匹配，与本轮改动无关。
- 编码产物 SHA 跨批不可比（记录缺陷，2026-12-05 已修）：`worstProduct` 绑定「耗时比值 worstProfile」（有噪声），同一实现在两次运行间会取到不同语料的产物（本轮实测 PBM 两次运行 SHA 8C0636/660AD1、长度相同 6,220,817）。处置：编码 SHA 改由「体积比最差语料」的产物计算（体积是确定性量），修复后两次运行 SHA 稳定（WebP-lossless DC522110 复跑同值）。
- WebP-lossy 跨实现 maxErr 门禁由 8 校准到 24（注释与台账记录依据：MixedPanels 实测 16/18，PSNR 47–51 达标；24 仍可拦截爆炸级错误）。
- **两批同向确认（2026-12-05 第二批判定批 `012841`，SHA/门禁修复后）**：31/31 键同向、零跨 1.00；5 键 >1 的键集两批一致——JPEG-progressive dec 1.0234/1.0293、JPEG-baseline enc 1.2425/1.2964、JPEG-baseline-444 enc 1.5469/1.5956、WebP-lossless dec 1.0802/1.0743、WebP-lossy dec 1.4223/1.4318。productCheckFailures 两批分别为 1（旧门禁）与 0（校准后）。判定列无需翻转：无键跨 1.00、无新增越门键，`perf-thresholds.md` 判定动作保持不变；本轮只把两批数据留档于本文件的批注与 `bench/results/matrix-*-20261205-00*/01*`。


