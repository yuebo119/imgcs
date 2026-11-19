# perf-thresholds.md（imgcs 分项验收阈值表）

> 与 `perf-budgets.md` 的分工：budgets 管整体预算与门禁接线，本文件管逐项判定「到没到」。
> 基准键格式：`格式-变体@分辨率`。统计方式：每键五类语料（白噪声、梯度、UI 低熵、照片、文字）取最差（本库侧，2026-11-19 批）。
> 比值分母：`bench/baselines/baseline-2026-11-17.md` 基线中位（ADR-008）。该基线为静态批，跨日期非同轮；两侧语料不是同一套像素（2026-11-19 字节级验证，同编码器同参数输出无一一致），但高熵档（noise-max↔WhiteNoise）编码难度几乎相同（输出差 0.04%），JPEG 段取最难语料近似对齐 [事实]；多格式段为低熵单语料，比值作量级判定，压缩格式偏悲观。
> 目标：对基线 ≤1.00×。单批达标标 `continue` 待二批同向确认，确认后才可改 `stop`。
> 修订触发：新增格式、基线更新、判定动作翻转时同一次提交内更新。

## 1. 解码

> 覆盖对账（T-M0-12，与 `docs/format-scope.md` 2.1 逐格核对）：同一格式内共用同一热点段的变体合并为一个键，判定取该变体组中最差语料；热点段不同的变体单独设键。
> 合并明细：JPEG 灰度/4:4:4/4:2:2 与 4:2:0 共用 Huffman 与 IDCT 段，采样率只改上采样倍数，并入 `JPEG-baseline`；SOF1 与 SOF0 共用解码路径（T-M1-07），重启间隔只增加段重置不改变符号解码段，两者并入 `JPEG-baseline`。PNG 五种色彩类型、五种位深与五种滤波共用 inflate + unfilter 段，并入 `PNG-noninterlaced`；Adam7 的行块调度不同，单独设键。BMP 各位深与位域共用位展开段，RLE4/RLE8 共用行程循环段，并入 `BMP`。TIFF 条带与 Predictor 1/2 共用行内反预测段，Predictor 并入 `TIFF-strips`；平铺的块调度不同，单独设键；LZW 与 PackBits 的解码段与 inflate 不同，各单独设键。TGA 类型 1/3 走调色板与灰度展开、类型 2/32 走真彩直写，RLE 类型 9/10/11/33 共用行程段，RLE 单独设键。PBM P1 至 P3 为 ASCII 记号解析、P4 至 P6 为二进制直读，ASCII 单独设键。QOI 全部操作码在同一分派循环内，并入 `QOI`。WebP 的 ALPH 平面并入对应 VP8/VP8L 键。

| 基准键 | 本库实测 | 基线中位 ms | 对基线比值 | 判定动作 | 复核触发 |
|---|---|---|---|---|---|
| JPEG-baseline@1920x1080 | 25.26 ms（五语料最差） | 10.12（noise-max，近似对齐） | 2.50× | continue | 基线更新 / 新语料 |
| JPEG-progressive@1920x1080 | 33.86 ms（五语料最差） | 基线无渐进数据 | — | continue | 扫描重排变更 |
| JPEG-baseline@256x256 | 7.30 ms（五语料最差） | 基线无 256 数据 | — | continue | 固定开销段优化后 |
| PNG-noninterlaced@1920x1080 | 61.37 ms（五语料最差） | 5.30（低熵，未对齐） | 11.6× | continue | 基线更新 / inflate 复评 |
| PNG-adam7@1920x1080 | 77.74 ms（五语料最差） | 基线无交错数据 | — | continue | 交错路径变更 |
| PNG-noninterlaced@256x256 | 5.42 ms（五语料最差） | 基线无 256 数据 | — | continue | 固定开销段优化后 |
| GIF@1920x1080 | 7.55 ms（五语料最差） | 2.83 | 2.67× | continue | 调色板路径变更 |
| BMP@1920x1080 | 2.36 ms（五语料最差） | 0.43 | 5.49× | continue | 向量宽度变更 |
| TIFF-strips@1920x1080 | 7.07 ms（五语料最差） | 0.36 | 19.6× | continue | 条带调度变更 |
| TIFF-tiled@1920x1080 | 【待基线】 | 基线无平铺数据 | — | continue | 平铺块路径变更 |
| TIFF-deflate@1920x1080 | 3.61 ms（五语料最差） | 18.15 | **0.20×** | continue（达标待二批） | BCL inflate 换代 |
| TIFF-lzw@1920x1080 | 13.68 ms（五语料最差） | 基线无 LZW 数据 | — | continue | LZW 字典形态变更 |
| TIFF-packbits@1920x1080 | 【待基线】 | 基线无 PackBits 数据 | — | continue | 行程解码形态变更 |
| WebP-lossless@1920x1080 | 110.29 ms（五语料最差） | 8.90 | 12.4× | continue | 比特流形态变更 |
| WebP-lossy@1920x1080 | 38.80 ms（五语料最差） | 16.93 | 2.29× | continue | 熵解码形态变更 |
| QOI@1920x1080 | 6.07 ms（五语料最差） | 2.78 | 2.18× | continue | 操作码分派变更 |
| TGA@1920x1080 | 2.84 ms（五语料最差） | 0.24 | 11.8× | continue | RLE 路径变更 |
| TGA-rle@1920x1080 | 12.81 ms（五语料最差） | 5.60（最难语料对齐） | 2.29× | continue | 行程解码形态变更 |
| PBM@1920x1080 | 18.31 ms（五语料最差） | 0.32 | 57.2× | continue | 位展开路径变更 |
| PBM-ascii@1920x1080 | 【待基线】 | 基线无 ASCII 数据 | — | continue | 记号解析形态变更 |
| JPEG-baseline@64x64 | 【待基线】 | 基线无 64 数据 | — | continue | 门面开销变更 |
| PNG-noninterlaced@64x64 | 【待基线】 | 基线无 64 数据 | — | continue | 门面开销变更 |
| QOI@64x64 | 【待基线】 | 基线无 64 数据 | — | continue | 门面开销变更 |

## 2. 编码

所有编码键同时受 `docs/requirements.md` 2.5 的质量与体积双约束，判据见第 3 节。

> 覆盖对账（T-M0-12，与 `docs/format-scope.md` 2.2 逐格核对）：JPEG 的 4:2:0 与 4:4:4 采样改变规范化段的降采样倍数，4:4:4 单独设键，灰度并入 `JPEG-baseline`；TGA 类型 10（RLE）与类型 2 的行程判定段不同，类型 2 单独设键；PNG 四种输出色彩共用滤波与 deflate 段，调色板输出多一次量化，并入 `PNG`；GIF 固定 256 色量化只有一条路径；TIFF 只写条带，无压缩与 Deflate 各设一键；BMP 24/32 位共用直写段；PBM P5 与 P6 共用直写段；QOI 与 WebP 无损各一条路径。

| 基准键 | 本库实测 | 基线中位 ms | 对基线比值 | 判定动作 | 复核触发 |
|---|---|---|---|---|---|
| JPEG-baseline@1920x1080 | 34.17 ms（五语料最差） | 7.59（noise-max，近似对齐） | 4.50× | continue | 熵编码形态变更 |
| JPEG-baseline-444@1920x1080 | 62.30 ms（五语料最差） | 基线无 444 数据 | — | continue | 采样规范化变更 |
| PNG@1920x1080 | 898.69 ms（五语料最差） | 4.80（低熵，未对齐，偏悲观极大） | 187× | continue | 滤波策略变更 |
| GIF@1920x1080 | 35.76 ms（五语料最差） | 6.87（低熵，未对齐） | 5.20× | continue | 量化算法变更 |
| BMP@1920x1080 | 3.69 ms（五语料最差） | 0.54 | 6.83× | continue | — |
| TIFF-none@1920x1080 | 2.79 ms（五语料最差） | 0.23 | 12.1× | continue | — |
| TIFF-deflate@1920x1080 | 251.43 ms（五语料最差） | 基线无 TIFFz 编码数据 | — | continue | 压缩档变更 |
| WebP-lossless@1920x1080 | 22.68 ms（五语料最差） | 23.52（低熵） | **0.96×** | continue（达标待二批；体积违反见第 8 节） | 回溯搜索变更 |
| WebP-lossy@1920x1080 | — | — | 首版不做（D-07） | review | 裁决记录：2026-11-19 决定不做；复活需另立里程碑并重估 |
| QOI@1920x1080 | 4.38 ms（五语料最差） | 2.81 | 1.56× | continue | — |
| TGA@1920x1080 | 4.47 ms（五语料最差） | 3.76~16.93（语料区间） | 0.26~1.19× | continue | RLE 判定变更 |
| TGA-type2@1920x1080 | 3.34 ms（五语料最差） | 0.17 | 19.6× | continue | 非 RLE 直写变更 |
| PBM@1920x1080 | 3.38 ms（五语料最差） | 0.34 | 9.94× | continue | — |

## 3. 编码双约束判据

`stop` 的判定要求吞吐、质量、体积三项同时通过。

| 格式 | 质量判据 | 体积上限 |
|---|---|---|
| JPEG | 与基线同质量参数（q85）编码，PSNR 差 ≤ 0.5 dB | ≤ 基线产物 1.05× |
| WebP 有损 | 同上 | ≤ 基线产物 1.05× |
| PNG / TIFF / WebP 无损 / GIF | 无损，逐字节一致 | ≤ 基线产物 1.05× |
| BMP / TGA / PBM / QOI | 无损，逐字节一致 | 无压缩或定长格式，不设体积约束 |

压缩配置按 `docs/format-scope.md` 第 6 节钉死。基线产物取自 `bench/baselines/`（低熵单语料）时语料未对齐，体积约束只作方向参考，不作 `stop` 依据。

## 4. 判定动作四态

| 动作 | 触发 | 后续 |
|---|---|---|
| continue | 劣于目标值，未命中结构极限证据 | 按受限类型选方向继续 |
| stop | 达到或优于目标值（两批同向），且编码键过双约束 | 停止投点，登记收益 |
| structure-limit | 连续 2 轮 <5% / 已登记下界 / 理论下界清晰 | 禁止点优化，出架构提案 |
| review | 目标本身需重审（新手法、基线更新、范围变更） | 人裁决后更新本表 |

## 5. 复议条款

`stop` 与 `structure-limit` 不是永久结论。命中任一条即可复议：

1. 出现未测过的新形态组合（EPSL §4.12 形态枚举）
2. 相邻段单段改动 ≥5%（权重漂移）
3. 基线更新且同路径变快
4. 运行时或 JIT 行为变化

复议必须带同批 A/B 数据，不得只凭推理重开。

## 6. 收尾判据

本表内 `continue` 行归零，或每一行都有书面理由与下一次复核时点。`review` 行必须有裁决记录。编码行的 `stop` 必须同时附质量与体积两项数据。

## 7. 覆盖对账记录

| 日期 | 动作 | 计数 |
|---|---|---|
| 2026-11-19 | T-M0-12 与 `format-scope.md` 2.1/2.2 逐格核对；合并理由写入两张表表头下方；新增 6 行（TIFF-lzw、TIFF-packbits、TGA-rle、PBM-ascii、JPEG-baseline-444、TGA-type2） | 行数 36（解码 23，编码 13） |
| 2026-11-19 | ADR-008 对照体系退役：判定分母改为 `bench/baselines/` 基线中位；原「最快对照」「目标口径」「目标耗时」列删除；无基线数据的键标「基线无 X 数据」只跟踪绝对值 | 有基线可比 22 行；达标 2 行（TIFF-deflate dec 0.20×、WebP-lossless enc 0.96×，均单批待二批）；`review` 1 行；判定动作无空值 |

## 8. 首轮基线与多轮变化（2026-11-19）

**采集方式**：`dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix <宽> <高>`；每键五类语料取最差。原始数据：`bench/results/matrix-1920x1080-20261119-112657.json`（当前批）、`matrix-256x256-20261119-112740.json`；更早批次见同目录。比值分母见文头（ADR-008）。

**结论（2026-11-19 11:27 批）**：36 行中 22 行有基线可比。对基线达标的 2 行：解码 `TIFF-deflate` 0.20×、编码 `WebP-lossless` 0.96×（体积违反，见下表）。最大缺口：`PBM` dec 57.2×、`TIFF-strips` dec 19.6×、`TGA-type2` enc 19.6×、`PNG` enc 187×（语料未对齐，偏悲观极大）。直写格式（PBM/TIFF/TGA/BMP）的差距指向零分配直写策略（ADR-003 范畴），非算法常数因子。本表不满足第 6 节收尾判据。

**无基线可比的 14 行与原因**：

| 行 | 原因 |
|---|---|
| TIFF-tiled / TIFF-packbits / PBM-ascii | 基线无此形态数据 |
| JPEG-progressive / JPEG-baseline-444 / PNG-adam7 / TIFF-lzw / TIFF-deflate(enc) | 基线无此变体数据 |
| 256×256 与 64×64 各行 | 基线无此分辨率数据 |
| WebP-lossy enc | 首版不做（D-07），保持 `review` |

**体积双约束（第 3 节）现状**（本库侧为最差语料产物，基线侧为低熵单语料产物，语料未对齐，仅方向参考）：

| 格式 | 本库产物（最差语料） | 基线产物（低熵语料） | 判定 |
|---|---|---|---|
| WebP-lossless enc | 61158 B（TextLike） | 9415 B | 违反方向明确；颜色索引与回溯已接入，剩余差距需空间预测变换 |
| BMP enc | 8,294,454 B（32 位） | 6,220,854 B（24 位） | 位深差异，见下方说明 |
| TGA enc（RLE） | 1,109,718 B | 123,869 B（ui-low） | 语料未对齐，不可直接比 |
| TIFF-deflate enc | 7,779,581 B | 基线无 TIFFz 编码数据 | — |
| PNG enc | 10,373,621 B（WhiteNoise） | 172,162 B（低熵） | 语料未对齐，不可直接比 |
| JPEG enc | 464,329 B（最差语料） | 472,126 B（grad）/1,569,036 B（noise-max） | 语料族内可参照，近似 1.0× |

BMP/TGA-type2 本库写 32 位、基线写 24 位，体积差属位深差异；位深对齐后的体积约束待裁决（是否默认 24 位输出）。

**多轮变化（本库绝对值，对比首轮 06:18 批）**：JPEG 解码 33.6→25.26 ms（快速整数 IDCT 采纳）、JPEG 编码 51.9→34.17 ms（Vector256 FDCT + 取样去边界检查）、PNG 解码 118.5→61.37 ms（零拷贝、直写目标行、反滤波按类型分派、Paeth 差值查表）、TIFF 条带 19.5→7.07 ms、TIFF-deflate 6.8→3.61 ms、BMP 解码 3.3→2.36 ms、TGA 解码 8.7→2.84 ms、WebP 无损解码 109.9→110.29 ms（持平：解码未动，编码侧优化）、PNG 编码 951.9→898.69 ms。

**已知性能归因（首轮，未做阶段 2 内核沙盒）**：PNG/TIFF 慢在标量反滤波与 inflate 封装；JPEG 慢在逐块标量与每块 Huffman 查表；TGA 慢在逐像素解码与边界检查；WebP 有损慢在布尔解码与预测的标量实现。上述归因属 [推断]，按 `docs/performance-plan.md` 第 5 节，阶段 2 前不据此改结构。

## 9. 阶段 2 内核沙盒记录（2026-11-19）

按 `docs/performance-plan.md` 第 5 节，候选改动须有 ≥1.3× 的内核沙盒证据才采纳；未达门槛的尝试登记 `perf-falsified-index.json`，不进入生产代码。

| 段 | 候选 | 内核实测 | 比值 | 结论 |
|---|---|---|---|---|
| JPEG / IDCT 写出 | 64 位乘加改 double 乘加 | Vector256 0.446 ms → double 0.403 ms（32 批） | 1.11× | 未达门槛，不采纳（BL-1） |
| PNG / Paeth | ref/Unsafe 消除逐字节边界检查 | 1.530 ms → 1.275 ms（64 行 × 7680 B） | 1.20× | 未达门槛，不采纳（BL-2） |
| PNG / Paeth | 通道 4 路展开 | 端到端 81→85–87 ms | 0.95× | falsified（BL-3） |
| PNG / Paeth | 4 通道打包 Vector128 | 标量 1.833 ms → SIMD 8.599 ms | 0.21× | falsified（BL-5） |
| PNG / Paeth | 三分支改掩码选择（无分支） | 1.939 ms → 2.045 ms（64 行 × 7680 B） | 0.95× | falsified（BL-6） |
| PNG / IDAT | 去 ToArray + 反滤波直写目标 | Memmove 采样 17.4%→0.95% | — | 已采纳（BL-4）；Paeth 段同步变慢，端到端在噪声内 |

采样方法：`dotnet-trace collect --providers Microsoft-DotNETCore-SampleProfiler` 配合 `--profile <格式> <秒> <语料>`（只解码目标格式，避免混入其他格式）。JPEG 主线程热点：IDCT 写出 30%、熵+反量化 22%、上采样与色彩 37%。PNG（WhiteNoise，全 Paeth）：反滤波 38.8%、inflate 与 CRC 约 10%、其余为门面与池化。

**结构下限判断 [推断]**：在单线程（C-13）、纯托管、AOT 约束下，JPEG 的 IDCT 写出与 PNG 的 Paeth 都是逐字节/逐系数串行依赖段：AVX2 无 64 位整数乘法、Paeth 打包开销大于收益，现有 SIMD 三档已覆盖可并行部分。继续收窄需要重写快速整数 IDCT（Loeffler 类，运算量约为现矩阵法的 1/17）与参考级 Paeth 实现，属阶段 3 工程量，按 `microform-checklist.md` 另行立项。
