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
| JPEG-baseline@1920x1080 | dec | 33.56 ms（五语料最差） | ImageSharp 8.49 ms | 实测 3.95×（未达标） | 【待裁决】 | continue | 对手升级 / 新语料 |
| JPEG-progressive@1920x1080 | dec | 45.98 ms（五语料最差） | Sdcb 7.93 ms | 实测 5.80×（未达标） | 【待裁决】 | continue | 扫描重排变更 |
| JPEG-baseline@256x256 | dec | 5.86 ms（五语料最差） | ImageSharp 1.28 ms | 实测 4.57×（未达标） | 【待裁决】 | continue | 固定开销段优化后 |
| PNG-noninterlaced@1920x1080 | dec | 118.52 ms（五语料最差） | ImageSharp 11.43 ms | 实测 10.37×（未达标） | 【待裁决】 | continue | 对手升级 / inflate 复评 |
| PNG-adam7@1920x1080 | dec | 117.90 ms（五语料最差） | ImageSharp 8.42 ms | 实测 14.01×（未达标） | 【待裁决】 | continue | 交错路径变更 |
| PNG-noninterlaced@256x256 | dec | 12.69 ms（五语料最差） | ImageSharp 1.61 ms | 实测 7.86×（未达标） | 【待裁决】 | continue | 固定开销段优化后 |
| GIF@1920x1080 | dec | 8.15 ms（五语料最差） | ImageSharp 7.52 ms | 实测 1.08×（未达标） | 【待裁决】 | continue | 调色板路径变更 |
| BMP@1920x1080 | dec | 3.25 ms（五语料最差） | ImageSharp 1.02 ms | 实测 3.20×（未达标） | 【待裁决】 | continue | 向量宽度变更 |
| TIFF-strips@1920x1080 | dec | 19.51 ms（五语料最差） | ImageSharp 1.35 ms | 实测 14.46×（未达标） | 【待裁决】 | continue | 条带调度变更 |
| TIFF-tiled@1920x1080 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 平铺块路径变更 |
| TIFF-deflate@1920x1080 | dec | 6.82 ms（五语料最差） | ImageSharp 1.60 ms | 实测 4.26×（未达标） | 【待裁决】 | continue | BCL inflate 换代 |
| TIFF-lzw@1920x1080 | dec | 18.94 ms（五语料最差） | ImageSharp 10.51 ms | 实测 1.80×（未达标） | 【待裁决】 | continue | LZW 字典形态变更 |
| TIFF-packbits@1920x1080 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 行程解码形态变更 |
| WebP-lossless@1920x1080 | dec | 109.87 ms（五语料最差） | ImageSharp 38.33 ms | 实测 2.87×（未达标） | 【待裁决】 | continue | 比特流形态变更 |
| WebP-lossy@1920x1080 | dec | 43.61 ms（五语料最差） | ImageSharp 13.40 ms | 实测 3.25×（未达标） | 【待裁决】 | continue | 熵解码形态变更 |
| QOI@1920x1080 | dec | 6.13 ms（五语料最差） | ImageSharp 2.75 ms | 实测 2.22×（未达标） | 【待裁决】 | continue | 操作码分派变更 |
| TGA@1920x1080 | dec | 8.68 ms（五语料最差） | ImageSharp 0.89 ms | 实测 9.72×（未达标） | 【待裁决】 | continue | RLE 路径变更 |
| TGA-rle@1920x1080 | dec | 9.19 ms（五语料最差） | ImageSharp 11.00 ms | 实测 0.83×（达标） | 【待裁决】 | continue | 行程解码形态变更 |
| PBM@1920x1080 | dec | 18.46 ms（五语料最差） | ImageSharp 20.60 ms | 实测 0.90×（达标） | 【待裁决】 | continue | 位展开路径变更 |
| PBM-ascii@1920x1080 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 记号解析形态变更 |
| JPEG-baseline@64x64 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 门面开销变更 |
| PNG-noninterlaced@64x64 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 门面开销变更 |
| QOI@64x64 | dec | 【待基线】 | 【待测】 | ≤ 1.00× | 【待填】 | continue | 门面开销变更 |

## 2. 编码

所有编码键同时受 `docs/requirements.md` 2.5 的质量与体积双约束，判据见第 3 节。

> 覆盖对账（T-M0-12，与 `docs/format-scope.md` 2.2 逐格核对）：JPEG 的 4:2:0 与 4:4:4 采样改变规范化段的降采样倍数，4:4:4 单独设键，灰度并入 `JPEG-baseline`；TGA 类型 10（RLE）与类型 2 的行程判定段不同，类型 2 单独设键；PNG 四种输出色彩共用滤波与 deflate 段，调色板输出多一次量化，并入 `PNG`；GIF 固定 256 色量化只有一条路径；TIFF 只写条带，无压缩与 Deflate 各设一键；BMP 24/32 位共用直写段；PBM P5 与 P6 共用直写段；QOI 与 WebP 无损各一条路径。

| 基准键 | 操作 | 当前实测 | 最快对照 | 目标口径 | 目标耗时 | 判定动作 | 复核触发 |
|---|---|---|---|---|---|---|---|
| JPEG-baseline@1920x1080 | enc | 51.92 ms（五语料最差） | ImageSharp 6.47 ms | 实测 8.03×（未达标） | 【待裁决】 | continue | 熵编码形态变更 |
| JPEG-baseline-444@1920x1080 | enc | 97.71 ms（五语料最差） | ImageSharp 9.93 ms | 实测 9.84×（未达标） | 【待裁决】 | continue | 采样规范化变更 |
| PNG@1920x1080 | enc | 951.87 ms（五语料最差） | ImageSharp 177.33 ms | 实测 5.37×（未达标） | 【待裁决】 | continue | 滤波策略变更 |
| GIF@1920x1080 | enc | 37.26 ms（五语料最差） | ImageSharp 27.66 ms | 实测 1.35×（未达标） | 【待裁决】 | continue | 量化算法变更 |
| BMP@1920x1080 | enc | 3.75 ms（五语料最差） | ImageSharp 2.43 ms | 实测 1.54×（未达标） | 【待裁决】 | continue | — |
| TIFF-none@1920x1080 | enc | 2.72 ms（五语料最差） | ImageSharp 2.65 ms | 实测 1.03×（未达标） | 【待裁决】 | continue | — |
| TIFF-deflate@1920x1080 | enc | 251.27 ms（五语料最差） | ImageSharp 54.05 ms | 实测 4.65×（未达标） | 【待裁决】 | continue | 压缩档变更 |
| WebP-lossless@1920x1080 | enc | 35.23 ms（五语料最差） | ImageSharp 65.31 ms | 实测 0.54×（达标） | 【待裁决】 | continue | 回溯搜索变更 |
| WebP-lossy@1920x1080 | enc | — | — | 首版不做（D-07） | — | review | 裁决记录：2026-11-19 决定不做；复活需另立里程碑并重估 |
| QOI@1920x1080 | enc | 4.88 ms（五语料最差） | ImageSharp 3.86 ms | 实测 1.26×（未达标） | 【待裁决】 | continue | — |
| TGA@1920x1080 | enc | 4.58 ms（五语料最差） | ImageSharp 4.61 ms | 实测 0.99×（达标） | 【待裁决】 | continue | RLE 判定变更 |
| TGA-type2@1920x1080 | enc | 3.90 ms（五语料最差） | ImageSharp 2.46 ms | 实测 1.59×（未达标） | 【待裁决】 | continue | 非 RLE 直写变更 |
| PBM@1920x1080 | enc | 3.40 ms（五语料最差） | ImageSharp 10.26 ms | 实测 0.33×（达标） | 【待裁决】 | continue | — |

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

**采集方式**：`dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix <宽> <高>`；每个键跑五类语料（白噪声、梯度、UI 低熵、照片、文字），同轮交替采集本库与对照，取比值最差的语料写入上表。预热 2、迭代 5、取中位数；每次采样前 gen2 回收。原始数据：`bench/results/matrix-1920x1080-20261119-061844.json`、`matrix-256x256-20261119-061640.json`。

**对照版本**：ImageSharp 3.1.12、Sdcb.SimdCodecs 2.0.0（`Directory.Packages.props` 锁定）。

**结论**：36 行中 29 行已填实测，**无一行达到 ≤ 1.00× 的目标口径**（唯一低于 1.00 的 WebP-lossless 编码 0.54× 同时违反体积约束，见下）。因此本表不满足第 6 节收尾判据，M1 至 M5 的性能出口判据均未达成，详见 `bench/reports/m5-exit-2026-11-19.md`。

**未测的 7 行与原因**：

| 行 | 原因 |
|---|---|
| TIFF-tiled@1920x1080 dec | 对照实现不产出平铺 TIFF，无同形对照可比 |
| TIFF-packbits@1920x1080 dec | 对照实现不产出 PackBits，同上 |
| PBM-ascii@1920x1080 dec | 对照实现默认二进制 PBM，ASCII 形态无同形对照 |
| JPEG-baseline@64x64 dec、PNG-noninterlaced@64x64 dec、QOI@64x64 dec | 门面固定开销键，需 `--case` 级专项微基准，本轮矩阵未覆盖 |
| WebP-lossy@1920x1080 enc | 首版不做（D-07），保持 `review` |

**体积双约束（第 3 节）现状**：

| 格式 | 本库产物 | 对照产物 | 比值 | 判定 |
|---|---|---|---|---|
| PNG enc（最差语料） | 10,373,621 B | 8,299,611 B | 1.25× | 违反 ≤1.05× |
| TIFF-deflate enc（最差语料） | 7,779,581 B | 6,232,896 B | 1.25× | 违反 |
| WebP-lossless enc（最差语料） | 777,636 B | 1,074 B | 723× | 严重违反（编码器缺颜色索引与预测变换的极限场景） |
| JPEG enc（最差语料） | 464,329 B | 462,037 B | 1.005× | 通过 |
| GIF / QOI / TGA / PBM | — | — | ≤1.02× | 通过 |
| BMP enc | 8,294,454 B | 6,220,854 B | 1.33× | 违反（本库固定 32 位输出，对照按 24 位输出） |

**已知性能归因（首轮，未做阶段 2 内核沙盒）**：PNG/TIFF 慢在标量反滤波与 inflate 封装；JPEG 慢在逐块标量与每块 Huffman 查表；TGA 慢在逐像素解码与边界检查；WebP 有损慢在布尔解码与预测的标量实现。上述归因属 [推断]，按 `docs/performance-plan.md` 第 5 节，阶段 2 前不据此改结构。

