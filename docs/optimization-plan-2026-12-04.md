# 2026-12-04 第二轮全库审计：优化方案与任务清单

> 定位：本文件承接 `docs/optimization-plan-2026-12-03.md`（下称 12-03 方案）。12-03 的第 10 节是逐项实施状态的单一事实源，本文件只登记该轮未覆盖或未证伪的新增项，不重复其任务编号。
> 行号锚点：2026-12-04 HEAD `b4c3b05`，审计时工作树干净。修复前先 `git log -1` 核对锚点，行号漂移以符号名定位。
> 证据等级：`[事实]` 源码可直接证明；`[推断]` 需实测或外部行为确认；`[更正]` 修正本会话早前报告中的错误数字。
> 任务前缀：`T-F`（follow-up），与 12-03 的 `T-A/T-C/T-O/T-R/T-V` 不重号。

## 1. 审计方法与覆盖

| 项 | 内容 |
|---|---|
| 范围 | `src/` 全部 175 个文件 32.8K 行；`tests/` 关键用例；`bench/` 入口与判定口径文档 |
| 方法 | 自底向上逐层通读（Abstractions、Primitives、Core、门面、九个格式域、Imaging），不采样；对疑点写独立探针实证 |
| 与 12-03 的关系 | 12-03 的 P0 族 A/B/C 已大多由 `T-C01` 至 `T-C12` 处置（见其第 10 节）。本轮对已修项做复核确认，只对残余与新发现立项 |
| 已排除的误报 | `RgbaToRgb48Vector` 的 `hi.GetLower()` 在 .NET 11 返回 `Vector64<ushort>`（8 字节），写入长度恰好等于有效数据，不越界。独立探针 `capacity=24, sentinel overwritten=0` 实证 |
| 更正 | 本会话早前报告称「1920×1080 PNG 编码每轮约 25 MB 分配」，复算后不成立：上界 16,592,821 B 小于 16 MiB（16,777,216 B），输出缓冲命中 16 MB 池档。实际失效项见 F06 与 F07 |

## 2. 复核结论

| 项 | 结论 |
|---|---|
| 12-03 P0 族 A（容器守卫） | 已在 `94c012a`/`1c55938`/`4de1340` 等提交处置；本轮通读确认 PLTE 索引、帧尺寸、条带数、VP8L 耗尽守卫均在 |
| 12-03 P0 族 B（全写） | BMP RLE 清零、VP8L `AtEnd` 检查、WebP 环路滤波接入均在 |
| 12-03 P0 族 C（组合语义） | OVER 合成已改分离 alpha 公式；JPEG 采样倍率按各分量判断；ScaleDenom 与 Region 组合已修 |
| 12-03 性能任务 | `T-O07`（缩放除法）判 BL-139 证伪；`T-R03`（TIFF 平铺单遍）判 BL-140 证伪；`T-R04`（VP8L 零中转）判 BL-143 证伪；`T-R01`（装载原语）判 BL-142 证伪；`T-O01` 16 位 LUT 判 BL-144。本方案不重开这些方向 |
| 本轮新增 | 2 项正确性/安全、4 项分配面、7 项结构性能候选、3 项质量清理 |

## 3. 新增缺陷与优化点

### 3.1 正确性与安全

| ID | 位置 | 机制 | 影响 | 证据 |
|---|---|---|---|---|
| P0-F01 | `Vp8lDecoder.Entropy.cs:57-75`、`:105-113` | `ReadGroup` 在 `group[1..4]` 任一张表非法时返回该组，调用方只检查 `group[0] is null`；主循环 `group[i]?.Decode(...) ?? 0` 把缺失通道当符号 0 | 非首张表损坏的码流解码成功，产出一幅绿通道正确、其余通道全 0 的图。与 12-03 `P0-B03`（EOF 静默 0）同族但机制不同，`AtEnd` 检查覆盖不到 | [事实] |
| P0-F02 | `Vp8lDecoder.Entropy.cs:47-62` | `maxCode` 取自 meta 熵图的 16 位字段（上限 65535），`groups = new Vp8lHuffman?[maxCode+1][]` 逐组读表，无组数上限 | 约 164 KB 构造输入可触发 65536 组 × 5 表 ≈ 430 MB 分配，发生在像素上限校验之后。属解码侧内存耗尽向量 | [事实] 机制；[推断] 分配量按每表 1.3 KB 估算 |

### 3.2 分配面（池与零拷贝）

| ID | 位置 | 机制 | 规模 | 证据 |
|---|---|---|---|---|
| P1-F03 | `JpegProgressiveDecoder.cs:81` | 系数平面用 `ArrayPool<int>.Shared.Rent`，1080p 4:2:0 约 12.4 MB；`ArrayPool<int>.Shared` 最大桶为 1 MB 元素，每轮新分配并丢弃，另加 `Array.Clear` | 每轮 12.4 MB GC 分配 | [事实] |
| P1-F04 | `TiffCodec.cs:270`、`:144` | 条带与浮点编码的 raw 用 `ArrayPool<byte>.Shared.Rent`（6.2 MB / 12.4 MB），同样超过 1 MB 桶 | 每轮 6.2 MB 或 12.4 MB | [事实] |
| P1-F05 | `ExrCompression.cs:137` | 每块 inflate 先 `input.ToArray()` 再包 `MemoryStream` | 每块一次压缩块拷贝分配，1080p 约 68 块 | [事实] |
| P1-F06 | `PngEncoder.cs:93` | 滤波后 raw 用 `ArrayPool<byte>.Shared.Rent(rawBytes)`，1920×1080 为 8.3 MB，超过 1 MB 桶 | 每轮 8.3 MB（输出缓冲已命中 16 MB 档） | [事实] |
| P1-F07 | `BufferPool.cs:17` | 自管池只有 4 MB 与 16 MB 两档。4K PNG 编码上界约 66.4 MB、4K WebP 无损上界约 66.4 MB，均落入直分配 | 4K 每轮 66 MB 级 | [事实] 上界计算；[推断] 实际产物远小于上界但池按上界租 |

### 3.3 结构性能候选

| ID | 位置 | 现状 | 候选改动 | 证据 |
|---|---|---|---|---|
| P2-F08 | `Vp8lDecoder.Entropy.cs:94-95` | 有 meta 熵图时每 literal 与 cache 命中执行 `position % width` 与 `position / width` | 维护 `x`/`y`/`entropyRowBase` 行游标，copy 路径按 `min(length, width-x)` 分段推进 | [事实] |
| P2-F09 | `Vp8lEncoder.Core.cs:48-51` | 调色板打包每像素 `px / bundle` 与 `px % bundle`，bundle 为 1/2/4/8 变量 | 按 bundle 分四条循环，bundle==1 直接赋值，其余位或 | [事实] |
| P2-F10 | `WebpCodec.cs:145-150`、`Vp8lDecoder.Alpha.cs:72` | alpha 写入与绿通道提取均逐像素 | 提取用移位与饱和打包批量成字节，写入用 16 像素批交错 | [事实] |
| P2-F11 | `Resampler.cs:190-226`、`Convolution.cs:229-281` | 垂直趟按 tap 跨行读 4 字节，每个 64 字节 cache line 只用 4 字节 | 改为源行累加到目标行的散射形态，读写都顺序化 | [事实] 访问模式；[推断] 放大场景收益 |
| P2-F12 | `TiffDecoder.cs:432-447` | 每条带 `stackalloc` 5 张 4096 项表并初始化 256 项；GIF 侧已是线程静态复用 | 与 `Gif/LzwDecoder.cs:16` 同形态改线程静态 | [事实] |
| P2-F13 | `Vp8lHuffman.cs:42-49`、`:69-77` | 快表对 256 个 raw 各跑一次 `DecodeUpTo8`；符号排序为 15×N 双层遍历 | 按码长直接填快表；符号收集改计数排序 | [事实] |
| P2-F14 | `Vp8Decoder.Frame.cs:206` | 每个 B_PRED 宏块 `new byte[16]`，1080p 最多 8160 次 | `_mbSubModes` 改扁平 `byte[_mbCount*16]` | [事实] |

### 3.4 质量清理

| ID | 位置 | 问题 | 处理 |
|---|---|---|---|
| P3-F15 | `PngParser.cs:59` | 每次解析 `new byte[8]` 签名数组 | 改 `ReadOnlySpan<byte>` 静态属性，消每帧 8 B 分配 |
| P3-F16 | `Vp8LoopFilter.cs:82-84` | 条件 `A && B && C \|\| D` 中 `B && C` 被 `D` 短路，是死条件 | 简化为 `_segmentationEnabled ? ... : _filterLevel`，行为不变 |
| P3-F17 | `PngFrameReader.cs:279-281`、`WebpFrameReader.cs:206-210` | 分离 alpha 公式中 `targetAlpha * inverse / 255` 先截断再参与分子 | 先与对拍基线比较，确认差异后再决定是否改一次舍入；不改则登记口径 |

## 4. 优化方案

### 4.1 原则

1. 合法输入产物不变优先。凡是可能改变产物的改动，先出对拍证据再接入。
2. 分层验证。分配面改动用分配门禁与产物哈希；性能改动用 `ab-verify` 同批交替，段级先过 1.3× 门槛。
3. 不重开已证伪方向。`BL-139/140/142/143/144` 对应的候选一律不列入实施。
4. 大图池上限属于 ADR 级决策，单列为 gated，不在无裁决时改 `BufferPool` 档位。

### 4.2 批次划分

| 批次 | 目标 | 内容 | 产物影响 | 门禁 |
|---|---|---|---|---|
| 第 1 批 | 正确性收口 | F01、F02 | 合法流不变；非法流从「成功」变「失败」 | 畸形样本用例 + 全量测试 |
| 第 2 批 | 分配面 | F03、F04、F05、F06 | 无（产物逐字节一致） | 分配断言 + 产物哈希 |
| 第 3 批 | 结构性能 | F08、F09、F10、F11、F12、F13 | 无损格式必须逐字节一致 | `ab-verify` 段级 ≥1.3× 才接入 |
| 第 4 批 | 质量清理 | F14、F15、F16 | 无 | 全量测试 |
| gated | 需裁决 | F07（池档扩展）、F17（OVER 精度对拍口径） | F07 无产物影响；F17 可能改产物 | ADR-003 修订、对拍基线重登记 |

### 4.3 明确不做

| 候选 | 依据 |
|---|---|
| JPEG 缩放 `FillRow` 除法改分支 | `T-O07` 已测 1.11×，低于 1.3× 门槛，登记 BL-139 |
| TIFF 平铺单遍压缩 | `T-R03` 已测 1.0064，噪声带内，登记 BL-140 |
| VP8L 减绿与换序融合 | `T-R04` 已测 1.0160，噪声带内，登记 BL-143 |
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
| T-F01 | VP8L 码表完整性：`ReadGroup` 要求五张表全部非空；`DecodeImage` 进主循环前把 `group` 解构为 5 个局部变量 | `Vp8lDecoder.Entropy.cs` | 新增用例：构造 `group[1]` 为非法码表的流，必须返回 `InvalidData`；五语料与 PngSuite/WebP 对拍逐字节一致；全量测试全绿 | 无 | S |
| T-F02 | VP8L meta 组数上限：按像素规模设上限（建议 `min(maxCode+1, ceil(pixels/64)+1)`，取值写入 `format-scope.md` 与 `Vp8lDecoder` 注释），超限返回 `InvalidData` | `Vp8lDecoder.Entropy.cs`、`docs/format-scope.md` | 新增用例：构造 65535 组的 meta 流，解码在分配前失败；合法多组流（现有 WebP 语料）仍成功；分配峰值有上界断言 | 无 | S |

### 5.2 第 2 批：分配面

| ID | 任务 | 涉及文件 | 验收标准 | 依赖 | 规模 |
|---|---|---|---|---|---|
| T-F03 | JPEG 渐进式系数平面池化：改 `BufferPool.Rent(bytes)` + `MemoryMarshal.Cast<byte,int>`，或给 `BufferPool` 加 `RentInts` | `JpegProgressiveDecoder.cs`、`BufferPool.cs` | 渐进 1920 解码 GC 分配从 12.4 MB 降到 16 KB 以内；产物逐字节一致；`DecodeAllocationTests` 增渐进用例 | 无 | S |
| T-F04 | TIFF 编码 raw 池化：条带与浮点 raw 改 `BufferPool` | `TiffCodec.cs` | TIFF 1920 编码分配降到门禁值；产物哈希不变；TIFF 全量用例绿 | 无 | S |
| T-F05 | EXR 块 inflate 零拷贝：改用 `ZLibDecoder` 跨度入口 | `ExrCompression.cs` | EXR 全量用例逐值一致；每块分配从块长降到 0；`--kernel` 不退化 | 无 | S |
| T-F06 | PNG 编码 raw 池化：滤波后 raw 改 `BufferPool`（16 MB 档对 1920 命中） | `PngEncoder.cs` | PNG 编码 1920 分配从 8.3 MB 降到门禁值；产物逐字节一致；白噪与 Gradient 用例绿 | 无 | S |

### 5.3 第 3 批：结构性能

| ID | 任务 | 涉及文件 | 验收标准 | 依赖 | 规模 |
|---|---|---|---|---|---|
| T-F08 | VP8L meta 行游标：去 `position % width` 与 `position / width`，copy 按跨行分段推进 | `Vp8lDecoder.Entropy.cs` | 新增 `--kernel webp-ll-meta` 同进程交替；判定流段级 ≥1.3× 且出噪声带才接入；五语料产物逐字节一致；`ab-verify --kernel` 复核 | 无 | M |
| T-F09 | VP8L 调色板打包去除法：按 bundle 分支 | `Vp8lEncoder.Core.cs` | 调色板流段级 ≥1.3× 才接入；产物逐字节一致 | 无 | S |
| T-F10 | WebP alpha 批处理：绿通道提取与 alpha 写入批量化 | `WebpCodec.cs`、`Vp8lDecoder.Alpha.cs` | `--kernel` 段级 ≥1.3×；带 alpha 有损样例产物逐字节一致 | 无 | M |
| T-F11 | 垂直趟行累加重写：Resampler 与 Convolution 的垂直趟改散射形态 | `Resampler.cs`、`Convolution.cs` | 六处逐值对拍；`--kernel` 放大场景 ≥1.5× 才接入；现有 Resize/Blur/Unsharp 用例全绿 | 无 | L |
| T-F12 | TIFF LZW 表线程静态复用：与 GIF 同形态 | `TiffDecoder.cs` | 多条带 TIFF 解码段级可观测改善；逐值一致；全量测试绿 | 无 | S |
| T-F13 | VP8L Huffman 构建：快表直填与符号计数排序 | `Vp8lHuffman.cs` | 多组 meta 流构建段 ≥1.3× 才接入；解码产物逐字节一致 | 无 | M |

### 5.4 第 4 批：质量清理

| ID | 任务 | 涉及文件 | 验收标准 | 依赖 | 规模 |
|---|---|---|---|---|---|
| T-F14 | `PngParser` 签名改静态 span | `PngParser.cs` | PNG 解码分配断言降 8 B；全量测试绿 | 无 | S |
| T-F15 | VP8 子模式扁平化与宏块行列游标：`_mbSubModes` 改扁平数组，`mbIndex % _mbColumns` 改行内游标 | `Vp8Decoder.cs`、`Vp8Decoder.Frame.cs` | 有损样例逐像素一致；每帧分配减少；全量测试绿 | 无 | S |
| T-F16 | `Vp8LoopFilter` 死条件清理 | `Vp8LoopFilter.cs` | 行为不变（同输入同产物）；有损 PSNR 用例绿 | 无 | S |

### 5.5 gated

| ID | 任务 | 门槛 | 验收标准 | 规模 |
|---|---|---|---|---|
| T-F07 | `BufferPool` 增 32 MB / 64 MB 档，覆盖 4K 编码上界 | 需修订 ADR-003 档位表并获用户裁决 | 4K PNG/WebP 编码分配进入池复用；档位上限与溢出计数有测试；全量测试绿 | M |
| T-F17 | APNG/ANMF OVER 合成舍入口径对拍 | 需对照黑盒对拍基线；差异确认后再决定是否改 | 差异样例逐通道记录；若改，基线重登记并同步 `docs/compliance.md` 口径 | S |

## 6. 执行顺序与里程碑

| 里程碑 | 内容 | 出口判据 |
|---|---|---|
| M1 | T-F01、T-F02 | 两个畸形样本从「成功」变「失败」；全量测试与 `verify.sh --fast` 绿 |
| M2 | T-F03 至 T-F06 | 四格式分配断言达标；产物哈希不变；判定批两批无退化 |
| M3 | T-F08、T-F09、T-F12、T-F13 | 每项先出 `--kernel` 段级数据，达门槛才接入；未达门槛登记证伪 |
| M4 | T-F10、T-F11 | 同上，T-F11 需逐值对拍 |
| M5 | T-F14 至 T-F16 | 全量测试绿，产物不变 |
| G | T-F07、T-F17 | 用户裁决后启动 |

依赖关系：M2 可与 M3 并行，但 M3 的改动不得与 M2 同提交（项目规则：架构级与微形态不同提交）。T-F08 与 T-F13 同处 WebP 无损熵路径，建议同会话串行，避免互相污染 A/B 读数。

## 7. 验收与门禁

| 层级 | 命令 | 判据 |
|---|---|---|
| 构建与测试 | `bash tools/verify.sh --fast` | 退出码 0；测试计数行可引用 |
| 全量门禁 | `bash tools/verify.sh` | 20 步全绿（AOT 缺环境记 SKIP） |
| 产物不变 | 判定批 `dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix --all-sizes` | 无损格式 decode exact、encode 读回成功；产物哈希与改动前同批一致 |
| 单点性能 | `node tools/ab-verify.mjs --kernel <名称> --baseline <ref>` | 24 轮交替末 6 轮中位、出噪声带、段级 ≥1.3×（T-F11 为 1.5×） |
| 分配 | `DecodeAllocationTests` 与新增编码分配断言 | 目标布局与各编码入口在门禁值内 |
| 判定影响 | 判定批两批 | 同一键两批同向且比值区间不跨 1.00，才写入 `perf-thresholds.md` |

## 8. 风险与裁决点

| 风险 | 说明 | 处理 |
|---|---|---|
| F01 改变可解集合 | 非首表为空的流从「成功」变「失败」 | 属正确性收口；在 `format-scope.md` 的错误语义节登记 |
| F02 上限取值 | 过严会拒掉合法多组流 | 先统计现有语料与 PngSuite/WebP 样本的组数分布，再定阈值；阈值写入文档 |
| F07 改 ADR-003 | 档位表是既有裁决 | 无用户裁决不实施；替代是接受 4K 直分配并登记为结构上限 |
| F11 改输出路径 | 触及 Resize/Blur 三条公开能力 | 必须逐值对拍 + 沙盒门槛；未达标回退，不保留「为改而改」 |
| F17 改产物 | 可能改变 APNG/动画 WebP 输出 | 先对拍取证；改动需重登记基线并说明 |

## 9. 维护

- 本文件的任务状态在下一次审计或每批完成后追加为第 10 节，12-03 第 10 节继续作为其任务的状态源。
- 新增证伪登记到 `perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 3，本文件只引用编号。
- 判定口径变化时同步 `perf-thresholds.md` 与 `perf-budgets.md`，不在本文件复制阈值。
