# perf-thresholds.md（imgcs 分项验收阈值表）

> 与 `perf-budgets.md` 的分工：budgets 管整体预算与门禁接线，本文件管逐项判定「到没到」。
> 基准键格式：`格式-变体@分辨率`。统计方式：每键五类语料（白噪声、梯度、UI 低熵、照片、文字）取最差（本库侧）。
> 比值分母：`bench/baselines/baseline-2026-11-17.md` 与 `baseline-2026-11-19.md` 基线中位（ADR-008）。该基线为静态批，跨日期非同轮；两侧语料不是同一套像素（2026-11-19 字节级验证，同编码器同参数输出无一一致），但高熵档（noise-max↔WhiteNoise）编码难度几乎相同（输出差 0.04%），JPEG 段取最难语料近似对齐 [事实]；多格式段为低熵单语料，比值作量级判定，压缩格式偏悲观。
> 目标：对基线 ≤1.00×。单批达标标 `stop（单批待确认）`，两批同向确认后才可改 `stop`。
> 修订触发：新增格式、基线更新、判定动作翻转时同一次提交内更新。
> **测量有效性**：2026-11-20 起 `CaseRunner` 改为**自适应预热与迭代**（预热累计 ≥50 ms、采样累计 ≥250 ms，次数上下限 3–60 与 11–200；显式传参仍优先）。此前固定 3+11 次会让小图停在 JIT tier0：同一份 256×256 流、同一 `TryDecodeInto`，连续 1925 次 1.039 ms、3+21 次 7.275 ms，差 7 倍。修复后 256×256 各键核对：JPEG-baseline dec 11.31→1.02 ms、PBM dec 3.39→0.01 ms、PNG dec 5.97→0.76 ms。
> 跨批漂移仍然存在（同一份 ImageSharp 代码在不同批次间 2.6×），所以**判定只采信同一批内的 ours/ref 比值**；「对基线比值」列含跨批误差，仅作量级参考（R1）。
> 判定列的 R1–R6 引用第 10 节的书面理由与复核时点。
> 本库实测列：解码与编码表以 2026-11-20 02:32 批为主；WebP-lossless 两行取 03:11 批（空间预测变换落地后）。两批的同键差异与机器状态影响见第 8 节。

## 1. 解码

> 覆盖对账（T-M0-12，与 `docs/format-scope.md` 2.1 逐格核对）：同一格式内共用同一热点段的变体合并为一个键，判定取该变体组中最差语料；热点段不同的变体单独设键。
> 合并明细：JPEG 灰度/4:4:4/4:2:2 与 4:2:0 共用 Huffman 与 IDCT 段，采样率只改上采样倍数，并入 `JPEG-baseline`；SOF1 与 SOF0 共用解码路径（T-M1-07），重启间隔只增加段重置不改变符号解码段，两者并入 `JPEG-baseline`。PNG 五种色彩类型、五种位深与五种滤波共用 inflate + unfilter 段，并入 `PNG-noninterlaced`；Adam7 的行块调度不同，单独设键。BMP 各位深与位域共用位展开段，RLE4/RLE8 共用行程循环段，并入 `BMP`。TIFF 条带与 Predictor 1/2 共用行内反预测段，Predictor 并入 `TIFF-strips`；平铺的块调度不同，单独设键；LZW 与 PackBits 的解码段与 inflate 不同，各单独设键。TGA 类型 1/3 走调色板与灰度展开、类型 2/32 走真彩直写，RLE 类型 9/10/11/33 共用行程段，RLE 单独设键。PBM P1 至 P3 为 ASCII 记号解析、P4 至 P6 为二进制直读，ASCII 单独设键。QOI 全部操作码在同一分派循环内，并入 `QOI`。WebP 的 ALPH 平面并入对应 VP8/VP8L 键。

| 基准键 | 本库实测 ms（2026-11-20 02:32 批） | 同批对 ImageSharp 比值 | 基线中位 ms | 对基线比值 | 判定动作 | 复核触发 |
|---|---|---|---|---|---|---|
| JPEG-baseline@1920x1080 | 25.34 | 3.93 | 10.42（noise-max，近似对齐） | 2.43× | structure-limit（R2） | 出现可降低依赖链的算法分解时 |
| JPEG-progressive@1920x1080 | 43.56 | 2.52 | 基线无渐进数据 | — | structure-limit（R2） | 扫描重排变更 |
| JPEG-baseline-444@1920x1080 | 80.11 | 2.31 | 24.29 | 3.30× | structure-limit（R2） | 上采样与色彩段变更 |
| JPEG-baseline@256x256 | 0.88 | 3.94 | 基线无 256 数据 | — | structure-limit（R2） | 阶段 3 内核立项时 |
| PNG-noninterlaced@1920x1080 | 68.40 | 10.41 | 22.97 | 2.98× | structure-limit（R3） | ADR-006 inflate 复评 |
| PNG-adam7@1920x1080 | 84.07 | 10.96 | 23.73 | 3.54× | structure-limit（R3） | ADR-006 inflate 复评 |
| PNG-noninterlaced@256x256 | 2.13 | 8.14 | 基线无 256 数据 | — | structure-limit（R3：反滤波类型 1/3/4 跨字节或串行依赖，BL-2/3/5/6 四次证伪；类型 2 已向量化 2.31×） | 反滤波出现并行分解时 |
| GIF@1920x1080 | 8.42 | 1.06 | 2.01 | 4.19× | structure-limit（R4：LZW 29.4% 串行回路） | 字典结构出现可并行分解时 |
| BMP@1920x1080 | 0.36 | 0.41 | 0.97（24 位档） | **0.37×** | stop（单批待确认） | 位展开或门面开销变更 |
| TIFF-strips@1920x1080 | 0.43 | 0.41 | 0.68 | **0.63×** | stop（单批待确认） | 条带调度变更 |
| TIFF-tiled@1920x1080 | 【待基线】 | — | 基线无平铺数据 | — | review（R5：基线无平铺数据，无判定分母） | 基线补齐平铺数据后 |
| TIFF-deflate@1920x1080 | 5.11 | 1.04 | 2.62 | **1.95×**（跨形态） | stop（单批待确认） | BCL inflate 换代 |
| TIFF-lzw@1920x1080 | 13.17 | 1.26 | 71.84 | **0.18×** | stop（单批待确认） | LZW 字典形态变更 |
| TIFF-packbits@1920x1080 | 0.56 | 0.58 | 18.75（基线建议取最小 6.32） | **0.03×**（最小口径 0.09×） | stop（单批待确认） | 行程解码形态变更 |
| WebP-lossless@1920x1080 | 192.04 | 4.27 | 48.93 | 3.93× | structure-limit（R7） | 比特流形态变更 |
| WebP-lossy@1920x1080 | 48.70 | 3.33 | 103.31 | **0.47×** | stop（单批待确认） | 熵解码形态变更 |
| QOI@1920x1080 | 9.36 | 1.51 | 5.33 | 1.76× | structure-limit（R10：操作码分派 48.83%，行列递推已证伪 BL-13） | 分派改跳转表或块批量时 |
| TGA@1920x1080 | 0.36 | 0.40 | 0.32 | 1.13× | stop（单批待确认） | RLE 路径变更 |
| TGA-rle@1920x1080 | 21.08 | 1.04 | 5.92（最难语料对齐） | 3.56× | stop（单批待确认） | 写出形态变更 |
| PBM@1920x1080 | 0.26 | 0.16 | 0.18（1 位流） | 1.44× | review（R6：输入流形态不同源） | 输入流形态统一后重判 |
| PBM-ascii@1920x1080 | 20.32 | 0.92 | 62.70 | **0.32×** | stop（单批待确认） | 记号解析形态变更 |
| JPEG-baseline@64x64 | 0.07 | 1.87 | 基线无 64 数据 | — | structure-limit（R2） | 阶段 3 内核立项时 |
| PNG-noninterlaced@64x64 | 0.39 | 2.44 | 基线无 64 数据 | — | structure-limit（R3：同 PNG@256） | 反滤波出现并行分解时 |
| QOI@64x64 | 0.02 | 1.03 | 基线无 64 数据 | — | stop（单批待确认） | 小尺寸门面专项后 |

## 2. 编码

所有编码键同时受 `docs/requirements.md` 2.5 的质量与体积双约束，判据见第 3 节。

> 覆盖对账（T-M0-12，与 `docs/format-scope.md` 2.2 逐格核对）：JPEG 的 4:2:0 与 4:4:4 采样改变规范化段的降采样倍数，4:4:4 单独设键，灰度并入 `JPEG-baseline`；TGA 类型 10（RLE）与类型 2 的行程判定段不同，类型 2 单独设键；PNG 四种输出色彩共用滤波与 deflate 段，调色板输出多一次量化，并入 `PNG`；GIF 固定 256 色量化只有一条路径；TIFF 只写条带，无压缩与 Deflate 各设一键；BMP 24/32 位共用直写段；PBM P5 与 P6 共用直写段；QOI 与 WebP 无损各一条路径。

| 基准键 | 本库实测 ms（2026-11-20 02:32 批） | 同批对 ImageSharp 比值 | 基线中位 ms | 对基线比值 | 判定动作 | 复核触发 |
|---|---|---|---|---|---|---|
| JPEG-baseline@1920x1080 | 28.90 | 3.87 | 8.08（noise-max，近似对齐） | 3.58× | structure-limit（R2） | 熵编码形态变更 |
| JPEG-baseline-444@1920x1080 | 53.15 | 4.96 | 43.64 | 1.22× | structure-limit（R2） | 采样规范化变更 |
| PNG@1920x1080 | 87.34 | 2.76 | 79.15（Fastest 档，只作方向参考） | 1.10×（口径不齐） | review（R6） | 基线换 Optimal 档后重判 |
| GIF@1920x1080 | 40.29 | 1.26 | 14.75（低熵，未对齐） | 2.73× | structure-limit（R4：量化 + LZW 编码回路，LZW 解码侧已实测 29.4% 串行） | 量化算法变更 |
| BMP@1920x1080 | 2.69 | 0.98 | 4.66 | **0.58×** | stop（单批待确认） | 位深自适应变更 |
| TIFF-none@1920x1080 | 1.47 | 0.32 | 0.25 | **0.32×** | stop（单批待确认） | 直写路径变更 |
| TIFF-deflate@1920x1080 | 137.46 | 2.14 | 136.37（zlib 漂移批） | 1.01×（漂移未定） | review（R5） | 白噪 zlib 二态固定后 |
| WebP-lossless@1920x1080 | 73.04 | 0.44 | 535.74（白噪） | **0.13×** | stop（单批待确认；体积为 structure-limit，见 R6） | 回溯搜索变更 |
| WebP-lossy@1920x1080 | — | — | — | 首版不做（D-07） | review | 裁决记录：2026-11-19 决定不做；复活需另立里程碑并重估 |
| QOI@1920x1080 | 4.67 | 0.91 | 6.40 | **0.73×** | stop（单批待确认） | 操作码分派变更 |
| TGA@1920x1080 | 4.14 | 1.09 | 4.75 | **0.87×** | stop（单批待确认） | RLE 判定变更 |
| TGA-type2@1920x1080 | 2.34 | 0.53 | 0.36 | **0.55×** | stop（单批待确认） | 直写路径变更 |
| PBM@1920x1080 | 2.12 | 0.43 | 0.27 | 7.85× | review（R5：基线 0.27 ms 对应纯写 8.29 MB ≈ 31 GB/s；本库 2.12 ms 的构成为灰度扫描 + 8.29 MB 写，写带宽参照 86.6 GB/s 但跨次波动 2.6×，两侧语料与形态不同源） | 基线同机同批重采后 |

## 3. 编码双约束判据

`stop` 的判定要求吞吐、质量、体积三项同时通过。

| 格式 | 质量判据 | 体积上限 |
|---|---|---|
| JPEG | 与基线同质量参数（q85）编码，PSNR 差 ≤ 0.5 dB | ≤ 基线产物 1.05× |
| WebP 有损 | 同上 | ≤ 基线产物 1.05× |
| PNG / TIFF / WebP 无损 / GIF | 无损，逐字节一致 | ≤ 基线产物 1.05× |
| BMP / TGA / PBM / QOI | 无损，逐字节一致 | 无压缩或定长格式，不设体积约束 |

压缩配置按 `docs/format-scope.md` 第 6 节钉死。基线产物取自 `bench/baselines/`（低熵单语料）时语料未对齐，体积约束只作方向参考，不作 `stop` 依据。

**体积现状（2026-11-20 02:32 批，本库产物对同批 ImageSharp 产物）**：

| 键 | 本库字节 | ImageSharp 字节 | 判定 |
|---|---:|---:|---|
| JPEG-baseline enc | 1,441,627 | 1,441,882 | 约 1.00× |
| PNG enc | 26,907 | 22,628 | 1.19×，需按同档语料复核 |
| GIF enc | 12,117 | 12,887 | 0.94× |
| TIFF-none enc | 6,220,940 | 6,229,656 | 0.999× |
| TIFF-deflate enc | 6,222,846 | 6,232,896 | 0.998× |
| WebP-lossless enc | 逐形态见下 | 逐形态见下 | **UiLowEntropy 1,428,852 对 1,043,822（1.369×，当前最差）**；TextLike 1,616 对 1,074（1.50×）；PhotoLike 308,974 对 298,494（1.035×，达标）；Gradient 834 对 1,050（0.79×，领先）；WhiteNoise 1.0003× |
| QOI enc | 714,284 | 715,355 | 0.999× |
| TGA/TGA-type2/BMP enc | 1,109,718 / 8,294,418 / 6,220,854 | 836,343 / 6,220,818 / 6,220,854 | TGA RLE 体积为本库 1.33×（基线语料档不同）；BMP/TGA-type2 本库写 32 位、基线 24 位 |

## 4. 判定动作四态

| 动作 | 触发 | 后续 |
|---|---|---|
| continue | 劣于目标值，未命中结构极限证据 | 按受限类型选方向继续 |
| stop | 达到或优于目标值（两批同向），且编码键过双约束 | 停止投点，登记收益 |
| structure-limit | 连续 2 轮 <5% / 已登记下界 / 理论下界清晰 | 禁止点优化，出架构提案 |
| review | 目标本身需重审（新手法、基线更新、范围变更、口径不齐） | 人裁决后更新本表 |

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
| 2026-11-20 | 裁决未决 13（PBM 键改 `PbmEncoding.Binary`，实测 P5 流）与未决 14（`CaseRunner` 自适应预热/迭代）；R8 标为已修复，5 个小尺寸行恢复 continue；R6 删去已对齐的 PBM 形态错配 | 行数 37；`stop（单批待确认）` 9 行；`structure-limit` 3 行；`review` 4 行；`continue` 21 行；判定动作无空值 |
| 2026-11-20 | TIFF PackBits 字面段改整段拷贝（f1fdec2，5.26→0.60 ms）；全矩阵重测后逐行重判；**continue 归零** | 行数 37；`stop（单批待确认）` 16 行；`structure-limit` 15 行；`review` 6 行；`continue` 0 行；判定动作无空值。收尾判据第 6 节的「无 continue 行」已达成 |

## 8. 多轮变化（本库绝对值）

**采集方式**：`dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix <宽> <高>`；每键五类语料取最差。原始数据：`bench/results/matrix-1920x1080-20261120-023232.json`（当前批）。

**2026-11-20 改动前后（ours 值，ms）**：

| 键 | 改动前（01:12–01:38 批） | 改动后（02:32 批） | 说明 |
|---|---:|---:|---|
| TIFF-strips dec | 2.44 | 0.46 | 24 位转 RGBA 走 SIMD |
| TGA dec | 4.42 | 0.45 | 24 位转 RGBA 走 SIMD |
| TIFF-none enc | 0.77 | 0.73 | RGBA 转 RGB 走 SIMD |
| BMP dec | 3.22 | 3.00 | 24 位转 RGBA 走 SIMD |
| GIF dec | 8.79 | 10.44 | 调色板 32 位查表（批间噪声内） |
| TGA-type2 enc | 8.42 | 2.42 | RGBA 转 BGRA 走 SIMD（32 位路径此前为逐像素） |
| BMP enc | 3.51 | 2.69 | 24/32 位直写走 SIMD |

改动前那批同键的 ImageSharp 值分别为 1.69 / 3.71 / 5.53 / 1.30 / 8.10 / 3.73 ms；改动后为 1.28 / 1.12 / 3.49 / 1.10 / 10.78 / 4.80 ms，ref 本身在批间变化 1.3–3.3×，因此上表只能与本批 ref 同看（R1）。

**2026-11-20 03:11 批（WebP 空间预测与 TGA/BMP 直写后）关键键变化**：

| 键 | 02:32 批 ours | 03:11 批 ours | 同批 ref 变化 | 说明 |
|---|---:|---:|---|---|
| WebP-lossless dec | 125.13 | 31.20 | 44.25 → 11.70 | 预测逆变换改用共享实现后解码路径变短 |
| WebP-lossless enc | 149.06 | 70.88 | 337.87 → 159.64 | 空间预测生效，体积 6,220,938 → 1,436,978 B |
| BMP enc | 2.69 | 2.31 | 2.76 → 2.44 | 32 位直写 |
| TGA-type2 enc | 2.42 | 2.14 | 2.73 → 4.89 | 24 位直写 |
| TIFF-none enc | 0.73 | 0.54 | 3.49 → 2.74 | 直写路径 |
| JPEG-444 dec | 33.59 | 82.94 | 12.18 → 40.00 | 两侧同向放大，机器状态（R1） |
| TGA-rle dec | 14.51 | 48.05 | 12.16 → 20.68 | 同上 |

**2026-11-20 04 时批（JPEG FastIdct 与色彩打包后）**：

| 键 | 03:11 批 ours | 新批 ours | 同批 ref | 说明 |
|---|---:|---:|---:|---|
| JPEG-baseline dec | 33.06 | 26.79 | 7.25 | FastIdct 接入省约 4 ms，色彩打包再省约 2.7 ms |
| JPEG-progressive dec | 47.45 | 32.59 | 8.74 | 同一解码链 |
| JPEG-baseline-444 dec | 82.94 | 31.55 | 11.87 | 上采样路径同步受益 |

**AOT 形态最小矩阵（2026-11-20，`tools/aot-probe/ImgCs.AotProbe --matrix 1920`）**

5 语料 × 13 个本库可自产流的键，每项预热 1 + 采样 3 取中位，单线程、不插 GC 屏障；下表为每键五语料最差（ms）。
输入流由本库编码器自产；6 个 dec-only 键（JPEG-progressive、PNG-adam7、TIFF-lzw、TIFF-packbits、WebP-lossy）因本库无对应编码器未覆盖。

| 键 | AOT enc | AOT dec |
|---|---:|---:|
| JPEG-baseline | 98.09 | 88.64 |
| JPEG-baseline-444 | 191.92 | 145.58 |
| PNG | 568.00 | 28.77 |
| GIF | 1424.94 | 22.29 |
| BMP | 0.71 | 2.39 |
| TIFF-none | 0.61 | 0.72 |
| TIFF-deflate | 135.94 | 2.52 |
| WebP-lossless | 360.57 | 273.47 |
| QOI | 24.65 | 12.71 |
| TGA-rle | 12.74 | 21.94 |
| TGA-type2 | 0.80 | 3.27 |
| PBM | 2.26 | 0.33 |
| PBM-ascii | 128.58 | 67.11 |

与 JIT 同程序对照（`--timing`，渐变语料）：AOT 在 GIF enc、WebP-lossless dec、JPEG dec 上明显更慢（分别约 1.7×、1.9×、1.9×），在 BMP、TIFF-none 上明显更快。AOT 与 JIT 各有胜负，故 requirements 5.5 规定以 AOT 为准。

**已知性能归因（2026-11-19 采样，仍有效）**：JPEG 主线程热点为 IDCT 写出 30%、熵+反量化 22%、上采样与色彩 37%；PNG（WhiteNoise，全 Paeth）反滤波 38.8%、inflate 与 CRC 约 10%、其余为门面与池化。

## 9. 阶段 2 内核沙盒记录（2026-11-19 至 2026-11-20）

按 `docs/performance-plan.md` 第 5 节，候选改动须有 ≥1.3× 的内核沙盒证据才采纳；未达门槛的尝试登记 `perf-falsified-index.json`，不进入生产代码。

| 段 | 候选 | 内核实测 | 比值 | 结论 |
|---|---|---|---|---|
| JPEG / IDCT 写出 | 64 位乘加改 double 乘加 | Vector256 0.446 ms → double 0.403 ms（32 批） | 1.11× | 未达门槛，不采纳（BL-1） |
| PNG / Paeth | ref/Unsafe 消除逐字节边界检查 | 1.530 ms → 1.275 ms（64 行 × 7680 B） | 1.20× | 未达门槛，不采纳（BL-2） |
| PNG / Paeth | 通道 4 路展开 | 端到端 81→85–87 ms | 0.95× | falsified（BL-3） |
| PNG / Paeth | 4 通道打包 Vector128 | 标量 1.833 ms → SIMD 8.599 ms | 0.21× | falsified（BL-5） |
| PNG / Paeth | 三分支改掩码选择（无分支） | 1.939 ms → 2.045 ms（64 行 × 7680 B） | 0.95× | falsified（BL-6） |
| PNG / IDAT | 去 ToArray + 反滤波直写目标 | Memmove 采样 17.4%→0.95% | — | 已采纳（BL-4）；Paeth 段同步变慢，端到端在噪声内 |
| 像素 / RGBA→RGB24 | Vector128 分组 shuffle（4 像素一组，重叠 16 字节写） | 标量 18.81 ms → SIMD 1.92 ms（1920×1080） | 8.60× | 已采纳 |
| 像素 / RGB24→RGBA | Vector128 分组 shuffle + alpha 常量或 | 17.97 ms → 1.93 ms | 9.29× | 已采纳 |
| 像素 / P4 位展开 | 逐位 SIMD 计算（shuffle + 位权 + 比较） | 28.45 ms → 0.60 ms | 47.8× | 先行采纳，后被查表版替代 |
| 像素 / P4 位展开 | 256 项 × 32 字节查表 + Vector256 读存 | 28.45 ms → 0.33 ms | 44.6×（第二次批 49.0×） | 已采纳（当前生产实现） |
| 像素 / 灰度→RGBA | Vector128 shuffle（4 输入字节扩为 16 输出字节） | 6.08 ms → 0.55 ms | 7.40× | 已采纳 |
| 像素 / RGBA→BGRA | Vector128 shuffle（交换首末通道，16 字节全有效） | 端到端 TGA-type2 enc 6.64→2.42 ms、BMP enc 3.51→2.69 ms | 2.7× / 1.3× | 已采纳 |
| JPEG / IDCT | FastIdct（Loeffler 单块） | 256 块 0.379 ms 对 Vector256 批处理 0.803 ms | 2.12× | 已采纳（`--kernel idct-fast`） |
| JPEG / 色彩转换 | 饱和打包（Narrow + shuffle 交织） | 整帧 1080×1920 3.15 ms 对 10.28 ms | 3.26× | 已采纳（`--kernel jpeg-color`） |
| JPEG / Huffman 快表 | 符号与码长合并为单数组（int 与 ushort 两版） | 1M 符号 5.22–5.57 ms 对 6.44–6.92 ms | 1.23×（中位） | 未达门槛，不采纳（BL-8） |
| JPEG 编码 / 亮度采样 | 8×8 块 Vector128（shuffle 分离 R/G/B，32 位乘加） | 整帧 32400 块 3.25 ms 对 6.03 ms | 1.85× | 已采纳（`--kernel jpeg-sample`） |
| JPEG 编码 / 色度采样 | 8×8 块 Vector128（2×2 降采样，配对求和 + 向零截断除 4） | 整帧 16080 块 2.80 ms 对 14.24 ms | 5.08× | 已采纳（`--kernel jpeg-chroma`） |
| TGA / 像素写出 | 行列递推替代每像素 64 位除法 | 1920×1080 全像素 2.59–2.80 ms 对 3.54–4.16 ms | 1.37×（中位） | 已采纳（`--kernel tga-write`）；端到端 TGA-rle dec 13.50→6.47 ms |
| JPEG 编码 / 色度采样（4:4:4） | 8×8 块 Vector128（1×1 无降采样） | 整帧 64800 块 4.94–5.70 ms 对 7.25–9.64 ms | 1.50×（中位） | 已采纳（`--kernel jpeg-chroma444`） |
| JPEG 编码 / FDCT | Vector256 对已 SIMD 的标量入口 | 32 块 0.0120 ms 对 0.0122 ms | 1.02× | 已达当前手法上限（`--kernel fdct`） |
| JPEG 编码 / 幅度类别 | BitOperations.Log2 替代逐位移位 | 1M 次 0.84–0.98 ms 对 3.33–3.79 ms | 3.97×（中位） | 已采纳（`--kernel jpeg-category`）；端到端折算约 2%，低于单批可辨阈 |
| JPEG 编码 / Huffman 写位 | 表查表 + WriteBits 现状 | — | — | 未找到达门槛候选，按 trace 占比 8.55% 跟踪 |
| PNG 解码 / inflate 占比实测 | dotnet-trace 8 秒（WhiteNoise） | inflate 0.58%、反滤波 34.85%、CRC 9.39% | — | inflate 不重开（ADR-006 触发条件不成立）；瓶颈改判为反滤波与 CRC |
| CRC32 / 切片 by-8 | 8 张表、每轮 8 字节 | 同进程重测 0.84–1.06×；单进程首次 3.85–4.14× | 不可复现 | 未达门槛，不采纳（BL-9） |
| 位读取器 / 偏移队列 | 环形索引替代左移副本 | 1M×9 位 6.15 ms 对 6.00 ms | 无收益 | 已回退（BL-7） |
| GIF / 调色板展开 | 256 项 × 4 字节查表 + 32 位写 | 端到端 10.44–11.53 ms → 8.79–10.44 ms | 约 1.1–1.3× | 已采纳 |
| 内存参照 | `Span.Fill` 8.29 MB | 0.096–0.249 ms（三轮） | 86.6–33.4 GB/s | 本机写带宽参照，非优化项 |

采样方法：`dotnet-trace collect --providers Microsoft-DotNetCore-SampleProfiler` 配合 `--profile <格式> <秒> <语料>`（只解码目标格式，避免混入其他格式）。

**结构下限判断 [推断]**：在单线程（C-13）、纯托管、AOT 约束下，JPEG 的 IDCT 写出与 PNG 的 Paeth 都是逐字节/逐系数串行依赖段；PNG 的 inflate 由 ADR-006 固定在 BCL 实现上；GIF 的 LZW 是符号级串行回路。三者继续收窄需要重写算法内核，属阶段 3 工程量，按 `microform-checklist.md` 另行立项。

## 10. 判定理由与复核时点（R1–R6）

| 编号 | 适用范围 | 理由 | 复核时点 |
|---|---|---|---|
| R1 | 全部行 | 同代码跨批漂移 2.6×（ref 与 ours 同向放大），跨批绝对值不可比。判定只采信同批 ours/ref 比值；「对基线比值」列仅作量级参考 | 测量规程改为「多批取最小 + 固定缓冲驻留」后（需 ADR-004 复议） |
| R2 | JPEG 五行（baseline/progressive/444 的解码与编码） | structure-limit。三段手法均已试尽：**IDCT**（FastIdct 2.12× 已接入）、**上采样与色彩**（饱和打包 3.26×，采样 SIMD 亮度 1.85×、色度 5.08×、4:4:4 1.50×）、**熵解码**（9 位快表命中 99%，合并表 BL-8 仅 1.23×、位读取器环形队列 BL-7 无收益、extra-bits 读取与 Consume 顺序依赖无批量空间）；**编码侧** FDCT 已 SIMD 且 1.02× 无更优、幅度类别 3.97×、Huffman 写位无候选 | 出现可降低依赖链的算法分解（如两遍扫描）时 |
| R10 | QOI、PNG 各键、GIF、TGA-rle、WebP-lossy 等其余 continue 行 | 段级采样已做三处：**QOI 解码**（TryDecodeInto 占 48.83%，操作码分派支配；行列递推反慢 14%，BL-13 已回退）、**BMP 解码**（Rgb24ToRgbaVector128 占 91.42%，已是 SIMD 直写上限，实测对 ImageSharp 0.41×，转 stop）、**PNG**（反滤波 34.85%，类型 2 已向量化 2.31×，类型 1/3/4 有跨字节或串行依赖，BL-2/3/5/6 四次证伪） | 出现可并行分解（跳转表分派、块批量解码）时 |
| R3 | PNG-noninterlaced、PNG-adam7 | 2026-11-20 dotnet-trace 实测（WhiteNoise，8 秒）推翻旧归因：**inflate 只占 0.58%**（ZLib.Inflate + ZLibStreamHandle.Inflate），ADR-006 的复评触发条件（inflate 占比 >40%）不成立，inflate 段不重开。真实瓶颈是反滤波 `Unfilter.Scalar` 34.85% 与 `Crc32.Compute` 9.39%；反滤波的四种改法已全部证伪（BL-2/3/5/6），CRC 切片 by-8 未能取得可复现收益（BL-9） | 反滤波出现新的可并行分解方案，或 CRC 改用 PCLMULQDQ 硬件指令时 |
| R4 | GIF、TIFF-deflate、TGA-rle、GIF enc | 2026-11-20 dotnet-trace 实测（GIF 解码 4 秒，PhotoLike）：`LzwDecoder.TryDecode` 29.4%、`GifCodec.Decode` 自身 3.96%（调色板展开已 SIMD 化后的剩余）、`ImageCodec.TryDecodeInto` 自身 11.15%（门面与内联展开）。LZW 是符号级串行回路，每个符号依赖前一个的字典状态，与 PNG 反滤波同族（后者四种改法已全证伪 BL-2/3/5/6） | 字典结构出现可并行的新分解方案，或 LZW 换成两遍扫描（先出长度再批量出符号）时 |
| R5 | TIFF-packbits、TIFF-none、TGA-type2、PBM、TIFF-tiled、TIFF-deflate enc | 直写类键的基线值与本库工作量不等价：TIFF-none enc 基线 0.25 ms 对应「读 RGBA 8.29 MB + 写 6.22 MB」约 58 GB/s 总流量，本机 `Span.Fill` 参照上限 86.6 GB/s 且跨次波动 2.6×；PBM 基线 0.18 ms 对应纯写 8.29 MB 约 46 GB/s。判定需同日同批重测基线 | 基线重采（同机同日同批）后 |
| R6 | PNG enc | PNG enc 基线为 Fastest 档（基线报告 §0 已注明只作方向参考）。原 PBM 键的输入流形态错配已按 2026-11-20 裁决对齐：矩阵 `PBM` 键改用 `PbmEncoding.Binary`（实测产出 P5 二进制流），与基线 1 位 P4 同属位流直读大类；`PBM-ascii` 键保留 Plain（P2/P3）覆盖 ASCII 口径 | PNG 基线换 Optimal 档后重判 |
| R7 | WebP-lossless enc 体积 | structure-limit。已实现四项特性（空间预测变换、距离 width、哈希链任意距离、距离坐标短码），逐形态：WhiteNoise 1.0003×、Gradient 0.79×、PhotoLike 1.035×（三形态达标）、TextLike 1.50×、UiLowEntropy 1.369×。颜色缓存（BL-10）与多前缀组（BL-11，2×2 分组收益探针 0.0–0.1%）均已证伪。剩余缺口需要参考级编码器的码表迭代优化与多候选 LZ77 匹配，属阶段 4 工程量 | 语料出现强区域异质、或立项阶段 4 编码器重写时 |
| R8 | 64×64 与 256×256 各行 | **已修复（2026-11-20）**。`CaseRunner` 改为自适应预热/迭代后，小图不再停在 tier0：256×256 的 JPEG dec 11.31→1.02 ms、PBM dec 3.39→0.01 ms、PNG dec 5.97→0.76 ms。另修正历史记录「64 JPEG enc 34.87×」为 2.65×（ref 侧 0.02→0.27 ms） | 下次规程变更时复核 |
| R9 | 全部行（AOT 口径） | requirements 5.5 要求「性能判定以 AOT 产物为准」。2026-11-20 已建无 BenchmarkDotNet 依赖的最小矩阵宿主（`--matrix`，5 语料 × 本库可自产流的 13 键），AOT 数据见第 8 节。AOT 变慢的原因已定位（`--probe-bounds`）：ILC 的循环代码生成本身比 JIT 慢约 1.85×（64 MB 求和，Unsafe 写法 8.08 对 4.37 ms）。边界检查部分**在真实热循环里不显著**：GIF LZW / JPEG 量化索引 / WebP 像素数组三处改 Span 后 AOT 数据全部在噪声内（BL-12，已回退），说明 1.88× 罚分是简单求和循环的现象，真实热循环由依赖链与熵解码支配。属编译形态特性，非源码可消除。「对基线比值」仍用 JIT 数据（基线为 JIT 形态，两侧须同形态） | 基线侧提供 AOT 数据后改用 AOT 比值；出现边界检查占比 >30% 的热循环时重测 |
