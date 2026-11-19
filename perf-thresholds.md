# perf-thresholds.md（imgcs 分项验收阈值表）

> 与 `perf-budgets.md` 的分工：budgets 管整体预算与门禁接线，本文件管逐项判定「到没到」。
> 基准键格式：`格式-变体@分辨率`。语料口径：每个键跑五类语料（白噪声、梯度、UI 低熵、照片、文字），判定取最差语料。
> 「目标口径」列是验收的判定形式；「目标耗时」列在首批基线产出后由人裁决填写。填写前判定动作统一为 `continue`，该状态不得用于收尾声明。
> 修订触发：新增格式、目标变更、判定动作翻转时同一次提交内更新。

## 1. 解码

> 覆盖对账（T-M0-12，与 `docs/format-scope.md` 2.1 逐格核对）：同一格式内共用同一热点段的变体合并为一个键，判定取该变体组中最差语料；热点段不同的变体单独设键。
> 合并明细：JPEG 灰度/4:4:4/4:2:2 与 4:2:0 共用 Huffman 与 IDCT 段，采样率只改上采样倍数，并入 `JPEG-baseline`；SOF1 与 SOF0 共用解码路径（T-M1-07），重启间隔只增加段重置不改变符号解码段，两者并入 `JPEG-baseline`。PNG 五种色彩类型、五种位深与五种滤波共用 inflate + unfilter 段，并入 `PNG-noninterlaced`；Adam7 的行块调度不同，单独设键。BMP 1/4/8/16/24/32 位与位域共用位展开段，RLE4/RLE8 共用行程循环段，并入 `BMP`。TIFF 条带与 Predictor 1/2 共用行内反预测段，Predictor 并入 `TIFF-strips`；平铺的块调度不同，单独设键；LZW 与 PackBits 的解码段与 inflate 不同，各单独设键。TGA 类型 1/3 走调色板与灰度展开、类型 2/32 走真彩直写，RLE 类型 9/10/11/33 共用行程段，RLE 单独设键。PBM P1 至 P3 为 ASCII 记号解析、P4 至 P6 为二进制直读，ASCII 单独设键。QOI 全部操作码在同一分派循环内，并入 `QOI`。WebP 的 ALPH 平面并入对应 VP8/VP8L 键。

| 基准键 | 操作 | 当前实测 | 最快对照 | 目标口径 | 目标耗时 | 判定动作 | 复核触发 |
|---|---|---|---|---|---|---|---|
| JPEG-baseline@1920x1080 | dec | 25.94 ms（五语料最差） | ImageSharp 6.41 ms | 实测 4.05×（未达标） | 【待裁决】 | continue | 对手升级 / 新语料 |
| JPEG-progressive@1920x1080 | dec | 33.23 ms（五语料最差） | Sdcb 8.04 ms | 实测 4.13×（未达标） | 【待裁决】 | continue | 扫描重排变更 |
| JPEG-baseline@256x256 | dec | 6.54 ms（五语料最差） | ImageSharp 1.45 ms | 实测 4.52×（未达标） | 【待裁决】 | continue | 固定开销段优化后 |
| PNG-noninterlaced@1920x1080 | dec | 80.88 ms（五语料最差） | ImageSharp 6.91 ms | 实测 11.71×（未达标） | 【待裁决】 | continue | 对手升级 / inflate 复评 |
| PNG-adam7@1920x1080 | dec | 95.32 ms（五语料最差） | ImageSharp 7.39 ms | 实测 12.90×（未达标） | 【待裁决】 | continue | 交错路径变更 |
| PNG-noninterlaced@256x256 | dec | 8.86 ms（五语料最差） | ImageSharp 1.54 ms | 实测 5.75×（未达标） | 【待裁决】 | continue | 固定开销段优化后 |
| GIF@1920x1080 | dec | 11.99 ms（五语料最差） | ImageSharp 12.36 ms | 实测 0.97×（达标） | 【待裁决】 | continue | 调色板路径变更 |
| BMP@1920x1080 | dec | 2.34 ms（五语料最差） | ImageSharp 1.03 ms | 实测 2.27×（未达标） | 【待裁决】 | continue | 向量宽度变更 |
| TIFF-strips@1920x1080 | dec | 7.41 ms（五语料最差） | ImageSharp 1.48 ms | 实测 5.01×（未达标） | 【待裁决】 | continue | 条带调度变更 |
| TIFF-tiled@1920x1080 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 平铺块路径变更 |
| TIFF-deflate@1920x1080 | dec | 3.16 ms（五语料最差） | ImageSharp 1.58 ms | 实测 2.00×（未达标） | 【待裁决】 | continue | BCL inflate 换代 |
| TIFF-lzw@1920x1080 | dec | 13.84 ms（五语料最差） | ImageSharp 10.46 ms | 实测 1.32×（未达标） | 【待裁决】 | continue | LZW 字典形态变更 |
| TIFF-packbits@1920x1080 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 行程解码形态变更 |
| WebP-lossless@1920x1080 | dec | 25.52 ms（五语料最差） | ImageSharp 8.10 ms | 实测 3.15×（未达标） | 【待裁决】 | continue | 比特流形态变更 |
| WebP-lossy@1920x1080 | dec | 38.68 ms（五语料最差） | ImageSharp 13.43 ms | 实测 2.88×（未达标） | 【待裁决】 | continue | 熵解码形态变更 |
| QOI@1920x1080 | dec | 6.14 ms（五语料最差） | ImageSharp 5.44 ms | 实测 1.13×（未达标） | 【待裁决】 | continue | 操作码分派变更 |
| TGA@1920x1080 | dec | 2.78 ms（五语料最差） | ImageSharp 0.98 ms | 实测 2.82×（未达标） | 【待裁决】 | continue | RLE 路径变更 |
| TGA-rle@1920x1080 | dec | 13.02 ms（五语料最差） | ImageSharp 10.94 ms | 实测 1.19×（未达标） | 【待裁决】 | continue | 行程解码形态变更 |
| PBM@1920x1080 | dec | 18.39 ms（五语料最差） | ImageSharp 21.48 ms | 实测 0.86×（达标） | 【待裁决】 | continue | 位展开路径变更 |
| PBM-ascii@1920x1080 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 记号解析形态变更 |
| JPEG-baseline@64x64 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 门面开销变更 |
| PNG-noninterlaced@64x64 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 门面开销变更 |
| QOI@64x64 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 门面开销变更 |

## 2. 编码

所有编码键同时受 `docs/requirements.md` 2.5 的质量与体积双约束，判据见第 3 节。

> 覆盖对账（T-M0-12，与 `docs/format-scope.md` 2.2 逐格核对）：JPEG 的 4:2:0 与 4:4:4 采样改变规范化段的降采样倍数，4:4:4 单独设键，灰度并入 `JPEG-baseline`；TGA 类型 10（RLE）与类型 2 的行程判定段不同，类型 2 单独设键；PNG 四种输出色彩共用滤波与 deflate 段，调色板输出多一次量化，并入 `PNG`；GIF 固定 256 色量化只有一条路径；TIFF 只写条带，无压缩与 Deflate 各设一键；BMP 24/32 位共用直写段；PBM P5 与 P6 共用直写段；QOI 与 WebP 无损各一条路径。

| 基准键 | 操作 | 当前实测 | 最快对照 | 目标口径 | 目标耗时 | 判定动作 | 复核触发 |
|---|---|---|---|---|---|---|---|
| JPEG-baseline@1920x1080 | enc | 32.75 ms（五语料最差） | ImageSharp 6.83 ms | 实测 4.80×（未达标） | 【待裁决】 | continue | 熵编码形态变更 |
| JPEG-baseline-444@1920x1080 | enc | 61.15 ms（五语料最差） | ImageSharp 10.33 ms | 实测 5.92×（未达标） | 【待裁决】 | continue | 采样规范化变更 |
| PNG@1920x1080 | enc | 892.08 ms（五语料最差） | ImageSharp 176.91 ms | 实测 5.04×（未达标） | 【待裁决】 | continue | 滤波策略变更 |
| GIF@1920x1080 | enc | 37.14 ms（五语料最差） | ImageSharp 29.35 ms | 实测 1.27×（未达标） | 【待裁决】 | continue | 量化算法变更 |
| BMP@1920x1080 | enc | 3.81 ms（五语料最差） | ImageSharp 2.50 ms | 实测 1.53×（未达标） | 【待裁决】 | continue | — |
| TIFF-none@1920x1080 | enc | 2.81 ms（五语料最差） | ImageSharp 2.65 ms | 实测 1.06×（未达标） | 【待裁决】 | continue | — |
| TIFF-deflate@1920x1080 | enc | 254.88 ms（五语料最差） | ImageSharp 55.87 ms | 实测 4.56×（未达标） | 【待裁决】 | continue | 压缩档变更 |
| WebP-lossless@1920x1080 | enc | 35.35 ms（五语料最差） | ImageSharp 65.61 ms | 实测 0.54×（达标） | 【待裁决】 | continue | 回溯搜索变更 |
| WebP-lossy@1920x1080 | enc | — | — | 首版不做（D-07） | — | review | 裁决记录：2026-11-19 决定不做；复活需另立里程碑并重估 |
| QOI@1920x1080 | enc | 4.45 ms（五语料最差） | ImageSharp 3.76 ms | 实测 1.18×（未达标） | 【待裁决】 | continue | — |
| TGA@1920x1080 | enc | 4.58 ms（五语料最差） | ImageSharp 4.45 ms | 实测 1.03×（未达标） | 【待裁决】 | continue | RLE 判定变更 |
| TGA-type2@1920x1080 | enc | 3.84 ms（五语料最差） | ImageSharp 2.54 ms | 实测 1.51×（未达标） | 【待裁决】 | continue | 非 RLE 直写变更 |
| PBM@1920x1080 | enc | 3.46 ms（五语料最差） | ImageSharp 10.71 ms | 实测 0.32×（达标） | 【待裁决】 | continue | — |

## 3. 编码双约束判据

`stop` 的判定要求吞吐、质量、体积三项同时通过。

| 格式 | 质量判据 | 体积上限 |
|---|---|---|
| JPEG | 与对照同质量参数编码，PSNR 差 ≤ 0.5 dB | ≤ 最快对照 1.05× |
| WebP 有损 | 同上 | ≤ 最快对照 1.05× |
| PNG / TIFF / WebP 无损 / GIF | 无损，逐字节一致 | ≤ 最快对照 1.05× |
| BMP / TGA / PBM / QOI | 无损，逐字节一致 | 无压缩或定长格式，不设体积约束 |

压缩配置按 `docs/format-scope.md` 第 6 节钉死。配置不对等时该批结论只作线索，不作 `stop` 依据。

## 4. 判定动作四态

| 动作 | 触发 | 后续 |
|---|---|---|
| continue | 劣于目标值，未命中结构极限证据 | 按受限类型选方向继续 |
| stop | 达到或优于目标值，且编码键过双约束 | 停止投点，登记收益 |
| structure-limit | 连续 2 轮 <5% / 已登记下界 / 理论下界清晰 | 禁止点优化，出架构提案 |
| review | 目标本身需重审（新手法、对手升级、范围变更） | 人裁决后更新本表 |

## 5. 复议条款

`stop` 与 `structure-limit` 不是永久结论。命中任一条即可复议：

1. 出现未测过的新形态组合（EPSL §4.12 形态枚举）
2. 相邻段单段改动 ≥5%（权重漂移）
3. 对照实现升级且同路径变快
4. 运行时或 JIT 行为变化

复议必须带同批 A/B 数据，不得只凭推理重开。

## 6. 收尾判据

本表内 `continue` 行归零，或每一行都有书面理由与下一次复核时点。`review` 行必须有裁决记录。编码行的 `stop` 必须同时附质量与体积两项数据。

## 7. 覆盖对账记录

| 日期 | 动作 | 计数 |
|---|---|---|
| 2026-11-19 | T-M0-12 与 `format-scope.md` 2.1/2.2 逐格核对；合并理由写入两张表表头下方；新增 6 行（TIFF-lzw、TIFF-packbits、TGA-rle、PBM-ascii、JPEG-baseline-444、TGA-type2） | 行数 36（解码 23，编码 13）；`continue` 35 行，`review` 1 行，判定动作无空值 |

## 8. 首轮基线（2026-11-19）

**采集方式**：`dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix <宽> <高>`；每个键跑五类语料（白噪声、梯度、UI 低熵、照片、文字），同轮交替采集本库与对照，取比值最差的语料写入上表。预热 2、迭代 5、取中位数；每次采样前 gen2 回收。原始数据：`bench/results\matrix-1920x1080-20261119-073915.json`、`bench/results\matrix-256x256-20261119-074023.json`（更早两轮 `...-061844.json`、`...-061640.json` 为优化前基线）。

**对照版本**：ImageSharp 3.1.12、Sdcb.SimdCodecs 2.0.0（`Directory.Packages.props` 锁定）。

**结论**（阶段 2 最终复测，数据 `matrix-1920x1080-20261119-101158.json`）：36 行中 29 行有实测。低于 1.00× 的 4 行：解码 `GIF@1920x1080` 0.97×、`PBM` 0.86×；编码 `PBM` 0.32×、`WebP-lossless` 0.54×（但体积 723×，不可用）。**P0 两格式仍落后**：JPEG 解码 4.05×（阶段 2 前 5.40×）、编码 4.80×（前 7.98×）；PNG 解码 11.71×、Adam7 12.90×、编码 5.04×。本表不满足第 6 节收尾判据，M1 至 M5 的性能出口判据仍未达成。

**未测的 7 行与原因**：

| 行 | 原因 |
|---|---|
| TIFF-tiled@1920x1080 dec | 对照实现不产出平铺 TIFF，无同形对照可比 |
| TIFF-packbits@1920x1080 dec | 对照实现不产出 PackBits，同上 |
| PBM-ascii@1920x1080 dec | 对照实现默认二进制 PBM，ASCII 形态无同形对照 |
| JPEG-baseline@64x64 dec、PNG-noninterlaced@64x64 dec、QOI@64x64 dec | 门面固定开销键，需 `--case` 级专项微基准，本轮矩阵未覆盖 |
| WebP-lossy@1920x1080 enc | 首版不做（D-07），保持 `review` |

**体积双约束（第 3 节）现状**（最差语料，1920×1080）：

| 格式 | 本库产物 | 对照产物 | 比值 | 判定 |
|---|---|---|---|---|
| WebP-lossless enc | 61158 B（TextLike） | 1074 B | 57× | 违反；颜色索引与回溯已接入，剩余差距需空间预测变换（Gradient 语料 5925×） |
| BMP enc | 8,294,454 B | 6,220,854 B | 1.33× | 违反（本库固定 32 位输出，对照按 24 位输出） |
| TGA enc（RLE） | 1,109,718 B | 836,343 B | 1.33× | 违反 |
| TIFF-deflate enc | 7,779,581 B | 6,232,896 B | 1.25× | 违反 |
| PNG enc | 10,373,621 B | 8,299,611 B | 1.25× | 违反 |
| JPEG enc | 464,329 B | 462,037 B | 1.005× | 通过 |
| JPEG-444 enc | 1,028,275 B | 1,010,973 B | 1.017× | 通过 |
| GIF / QOI / PBM / TGA-type2 / TIFF-none | — | — | ≤1.02× | 通过 |

**优化后的变化（对比 06:18 首轮）**：JPEG 解码 33.6→25.9 ms（快速整数 IDCT 采纳）、JPEG 编码 51.9→32.8 ms（Vector256 FDCT + 取样去边界检查）、PNG 解码 118.5→80.9 ms（零拷贝、直写目标行、反滤波按类型分派）、TIFF 条带 19.5→7.4 ms、TIFF-deflate 6.8→3.2 ms、BMP 解码 3.3→2.3 ms、TGA 解码 8.7→2.8 ms、WebP 无损解码 109.9→25.5 ms、PNG 编码 951.9→892.1 ms。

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
