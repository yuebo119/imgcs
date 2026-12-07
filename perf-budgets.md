# perf-budgets.md（imgcs 性能预算契约）

> 立项时起草，人裁决定稿。本文件是门禁阈值的单一事实源。
> 语义：立项期填冲刺式目标；M2 之后改为防回潮线（锚定实测值加小余量，越线即红）。
> 修订触发：量级越界、目标重谈、对照实现升级时，本文件与 `perf-thresholds.md` 同一次提交内更新。

## 1. 量级声明

| 项 | 当前 | 3 年预期 | 用途 |
|---|---|---|---|
| 单图最大边长 | 65535 | 同 | JPEG 规范上限；覆盖 WebP 的 16383 与常见 PNG/TIFF |
| 单图最大像素数 | 1 亿 | 同 | 与边长上限取交集；超出显式拒绝 |
| 并发解码实例数 | 单线程（见 requirements C-13） | 同 | 首版不做线程内并行 |

两限同时生效，取交集：边长 ≤ 65535 且像素数 ≤ 1 亿。16384² 的图（2.68 亿像素）会被像素数上限拒绝，属预期行为。1 亿像素 RGBA8 为 400 MB，配合峰值工作集上限 800 MB 需要 64 位进程；本库不支持 32 位宿主。

## 2. SLO 预算

首批基线产出前只填结构与判据，数字留空。

| 指标 | 预算 | 测量口径 |
|---|---|---|
| 解码吞吐 | 不低于同批最快对照实现的 1.00× | 1920×1080 语料，中位数 × 5，预热 ≥ 2，两批同向 |
| 编码吞吐 | 同上，且满足 `docs/requirements.md` 2.5 的质量与体积双约束 | 同上；质量固定 85（有损）与无损档 |
| 解码分配 | < 1 KB/次（目标缓冲足够时） | `GC.GetTotalAllocatedBytes(precise: true)` 差分 |
| 编码分配 | 按格式在表 2 声明 | 同上 |
| 峰值工作集 | ≤ 输出像素量 × 2 | 1920×1080 解码时测峰值 RSS |
| 解码首字节延迟 | 【待首批基线】 | 仅小图（256×256）有意义 |

## 2.1 基准覆盖

| 项 | 值 |
|---|---|
| 基准覆盖 | 10 类 |

阶段下限：M0 结束 ≥ 1 类（可为自检类，格式类从 M1 起计数，D-02），M1 ≥ 3 类，收尾 ≥ 9 类（与格式数一致）。实际值须与 bench 目录类数一致（对账脚本机械核对）。当前 10 类为 `SelfCheckBenchmarks`（自检类）与 9 个格式类（`JpegBenchmarks`、`PngBenchmarks`、`GifBenchmarks`、`BmpBenchmarks`、`TiffBenchmarks`、`TgaBenchmarks`、`QoiBenchmarks`、`PbmBenchmarks`、`WebpBenchmarks`，2026-11-20 补齐）。格式类只承载「基准类数与格式数一致」的对账；阈值判定仍走 `--matrix` 自制 harness（ADR-004）。BDN 车道（`--bdn`）当前被工具链阻断：BenchmarkDotNet 0.15.8（NuGet 最新）不能识别 `net11.0` 运行时标识，报 `GetRuntimeVersion not implemented for NotRecognized`（2026-11-20 实测，`--bdn --filter "*QoiBenchmarks*" --job Dry`）；BDN 升级可用后重跑并登记。

## 2.2 防回潮线（2026-11-21 改锚同批比值）

按本文件第 4 行的口径，M2 之后预算改为「锚定实测值加小余量，越线即红」。**2026-11-21 改锚（state.md 未决 10 闭环）**：原绝对耗时锚在跨批漂移 2.6× 下必然假红（GIF dec 锚 11.99 ms，2026-11-21 健康批实测 20.57 ms），改为**同批 ours/ref 比值锚**：参照实现版本锁定（`bench/Directory.Packages.props`），比值对机器状态不敏感，与判定口径一致。

- 锚点：**2026-11-25 双批**（`191444` + `191828`）每键比值取较差者；`TGA@1920x1080 enc` 取该键当日改动后的四批（`192024` + `192056` + `192202` + `192309`）较差者。上一版为 2026-11-21 双批，锚点已与本轮实测脱节（JPEG-baseline dec 旧锚 3.447、实测 1.566），红线失去防护作用。**2026-11-29 第一百二十轮收紧（V-N9/V-N15/W-N11/K9 接入后三批 174524/175215/182111）**：五个本期有实测或 src 改动的键按三批较差者重锚——WebP-lossless dec 1.216→1.110（V-N9 后 UiLow 退出 worst）、WebP-lossy dec 1.445→1.391（W-N11）、JPEG-baseline enc 1.814→1.175（K9+J0+K2-K4 累积）、JPEG-baseline-444 enc 2.167→1.485（K2-K4 累积）、JPEG-progressive dec 1.462→1.338；其余 26 键 src 未触及，锚点保持 2026-11-25/28 值。**2026-12-04 环路滤波接入（P0-B04）**：`WebP-lossy dec` 按滤波后单批 `20261204-011731` 重锚 1.391→1.448（+4.1%，预期上限 20%），待第二批复核确认
- 红线：锚点 ×1.15（覆盖实测比值批间波动，最大 18%）
- 判定纪律：单批越线标黄复核，连续两批越线判红（对齐 `perf-thresholds.md` 两批同向纪律）；比值分母须为锁版本参照
- 已知噪声：`WebP-lossless dec` 两批 2.296 / 1.947（跨批 18%），锚点取较差值可能掩盖回退，该键单独关注；`TIFF-lzw dec` 历史两批 1.138 / 0.832（跨批 37%）属参照侧漂移主导；**2026-11-28 BL-100 直达写实施后三批 0.800 / 0.796 / 0.843（波动 6%），该键转入稳定带，防回潮锚 1.138 保持上限方向不动**
- 下一轮判定批后按新实测收紧

| 键 | 锚点 (ratio) | 红线 (ratio) |
|---|---:|---:|
| BMP@1920x1080 dec | 0.380 | 0.44 |
| BMP@1920x1080 enc | 0.244 | 0.28 |
| GIF@1920x1080 dec | 1.275 | 1.47 |
| GIF@1920x1080 enc | 0.475 | 0.55 |
| JPEG-baseline-444@1920x1080 dec | 1.704 | 1.96 |
| JPEG-baseline-444@1920x1080 enc | 1.485 | 1.71 |
| JPEG-baseline@1920x1080 dec | 1.566 | 1.80 |
| JPEG-baseline@1920x1080 enc | 1.175 | 1.35 |
| JPEG-progressive@1920x1080 dec | 1.338 | 1.54 |
| PBM-ascii@1920x1080 dec | 0.807 | 0.93 |
| PBM@1920x1080 dec | 0.051 | 0.06 |
| PBM@1920x1080 enc | 0.131 | 0.15 |
| PNG-adam7@1920x1080 dec | 1.464 | 1.68 |
| PNG-noninterlaced@1920x1080 dec | 1.593 | 1.83 |
| PNG@1920x1080 enc | 0.783 | 0.90 |
| QOI@1920x1080 dec | 0.430 | 0.50 |
| QOI@1920x1080 enc | 0.975 | 1.12 |
| TGA-rle@1920x1080 dec | 0.179 | 0.21 |
| TGA-type2@1920x1080 enc | 0.238 | 0.27 |
| TGA@1920x1080 dec | 0.376 | 0.43 |
| TGA@1920x1080 enc | 0.493 | 0.57 |
| TIFF-deflate@1920x1080 dec | 0.926 | 1.06 |
| TIFF-deflate@1920x1080 enc | 0.480 | 0.55 |
| TIFF-lzw@1920x1080 dec | 1.138 | 1.31 |
| TIFF-none@1920x1080 enc | 0.199 | 0.23 |
| TIFF-packbits@1920x1080 dec | 0.527 | 0.61 |
| TIFF-strips@1920x1080 dec | 0.351 | 0.40 |
| TIFF-tiled@1920x1080 dec | 0.631 | 0.73 |
| WebP-lossless@1920x1080 dec | 1.110 | 1.28 |
| WebP-lossless@1920x1080 enc | 0.619 | 0.71 |
| WebP-lossy@1920x1080 dec | 1.448 | 1.67 |

本轮起列入全部 31 个 1920 档键（此前 TIFF-tiled / TIFF-packbits / PBM-ascii 因「无同形对照」未设线，实测已有稳定比值）。仍未列入：64×64 三个门面键（计时分辨率毛刺，按多批中位判定）、WebP 有损编码（首版不做，D-07）。

## 3. 复杂度契约（热路径清单）

| 路径 | 复杂度上限 | 依据 | 承载物 |
|---|---|---|---|
| 解码主循环（每格式） | O(像素数) | 线性扫描是下限 | 架构测试 |
| 熵解码 | O(符号数)，每符号均摊 O(1) | 查表深度固定 | 基准哨兵 |
| 色彩转换 | O(像素数) | 逐像素运算 | 基准哨兵 |
| 调色板查找 | O(像素数) 均摊 | 直接索引 | 基准哨兵 |
| 编码 LZW / Deflate | 单遍扫描，不用回溯全表 | 回溯会让最坏情况超线性 | 复杂度测试 |

硬规则：任何随两个维度乘积伸缩的算法在热路径上必须显式质询并记录裁决。

## 4. GC 与运行时形态

| 决策 | 值 | 理由 |
|---|---|---|
| GC 模式 | Workstation（默认） | 库形态不控制宿主 GC；基准工程用同一模式保证可比 |
| 目标框架 | `net11.0` | 当前 SDK 11.0.100 |
| AOT | M0 建立 `PublishAot` 发布链路与对照可用性探针；M1 起每批验证；性能判定以 AOT 产物为准 | 内联与 SIMD 在 AOT 下行为可能与 JIT 不同；JIT 只作迭代对照 |
| 分层编译 | 保持默认，不写死环境变量 | 生产形态即默认形态 |

### 4.1 AOT 探针结论（T-M0-16，2026-11-19）

`dotnet tools/aot-probe/run.cs` 的结论：

| 项 | 结果 |
|---|---|
| 产品代码 AOT/裁剪分析器 | 0 警告（`IsAotCompatible=true` 全开） |
| AOT 发布（win-x64） | **可用（2026-11-20 解锁）**。本机 VS 18 Enterprise 已装 MSVC 14.44 与 Windows SDK 10.0.26100，但未注册到 vswhere；改用 `-p:IlcUseEnvironmentalTools=true` 并在 bash 内前置 MSVC bin（否则 Git 的 GNU `link` 会遮蔽 MSVC `link.exe`），AOT 发布成功，探针产物 `ImgCs.AotProbe.exe`（1.72 MB native）跑通 9 格式编解码往返 |
| AOT 产物用例覆盖 | JPEG/PNG/GIF/BMP/TIFF/TGA/QOI/PBM/WebP 九格式：能力表、编码、解码、尺寸校验、无损往返一致性（JPEG 与 GIF 跳过逐字节比对） |
| 对照包 AOT 分析器 | 已退役对照包曾 0 条 IL/CA1422 告警、JIT 运行通过（对照体系 2026-11-19 退役，ADR-008） |
| 基准项目（名称按 NR-06 隐去） | 本机与 nuget.org 均不可获取，按 D-09 从目标集排除 |
| 基线数据 | `bench/baselines/baseline-2026-11-19.md`（11-17 版已退役），静态批跨日期比对（ADR-008 已知代价见该 ADR 第 3 节） |
| bench 工程的 AOT | **不适用**：BenchmarkDotNet 及其诊断器（System.Management / TraceEvent / Capstone）不满足 AOT 分析器要求（IL3000/IL2104/IL3053），无法 AOT 发布。AOT 功能验证由 `tools/aot-probe` 探针承担；AOT 形态的耗时采集待单独最小宿主 |
| 复现命令 | `dotnet tools/aot-probe/run.cs`（需 MSVC 环境，见上）；`dotnet tools/scripts/verify.cs` 的 AOT 步骤会自动检测 `cl` 在 PATH 时加 `IlcUseEnvironmentalTools` |

**2026-11-25 复验**：本机情况已变化，vswhere 能直接识别 VS 18 Enterprise 的 VC.Tools 组件（`-requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64` 返回安装路径），探针因此不再走 `env.sh` 的手工 PATH/INCLUDE/LIB 兜底，`dotnet publish -r win-x64 -p:PublishAot=true` 直接成功；AOT 产物九格式用例全部通过，产品代码与对照包在 AOT/裁剪分析器下 0 警告。**「本机缺 MSVC、AOT 不可用」的结论作废**。仍适用的限制只有一条：bench 工程（BenchmarkDotNet 及其诊断器）无法 AOT 发布，AOT 形态的耗时采集只能用 `tools/aot-probe` 的最小矩阵，且对照侧尚无 AOT 耗时数据，故「以 AOT 为判定形态」在同批比值口径下仍不可执行。

替代测量形态（AOT 链路不可用期间）：性能采集一律用 Release JIT 固定形态（同批 A/B、哨兵 2%、预热与 GC 屏障按 ADR-004），结论标注「JIT 形态」；AOT 与 JIT 的耗时差无法登记。复活条件：获得 MSVC 工具链后重跑探针，之后按 NFR-04 以 AOT 产物重录基线，JIT 结果只作对照。该限制不阻塞正确性、鲁棒性与功能验收。

## 5. 明确不做的优化

| 项 | 理由 |
|---|---|
| 单图并行解码 | 需求 C-13（唯一定义）单线程口径 |
| 对象池化公开 API 返回值 | 调用方生命周期不可控，语义不满足重复执行前提 |
| 用静态共享缓冲换分配 | 破坏线程安全（NFR-05） |

## 6. 门禁接线表

| 预算项 | 执行载体 | 触发时机 |
|---|---|---|
| 分配上限 | 基准断言 + 单元测试 | 每次提交 |
| 解码吞吐 | 基准矩阵同批对比 | 阶段边界 / 格式完成 |
| 峰值工作集 | 基准工程专项用例 | 阶段边界 |
| 复杂度契约 | 架构测试 + 阶梯测试 | 每次构建 |
| 模糊测试 | `tools/corpus-mutate` + 定时任务 | 每批 / 夜间 |
| AOT | 发布验证脚本 | M0 建立发布链路，M1 起每批 |
| 开局五件存在性 | `eps-perf-check --project .` | 每次提交 / CI |
| 阈值表 `continue` 归零 | 收尾检查 | 里程碑 |

## 7. 结果归档三层

| 层 | 位置 | 入库 |
|---|---|---|
| 结论报告 | `bench/reports/perf-report-<时间戳>.md` | 否 |
| 过程日志 | `bench/logs/<入口>-<时间戳>.log` | 否 |
| 数据真源 | `bench/results/` + `latest-*.json` | 是 |

## 8. 收敛判定与复活条件

性能轮收口必须给出：达到的比值、产物哈希是否变化、触达的阈值键、至少两条复活条件（什么情况下该重测）。

## 9. 单一真源

本文件是门禁阈值唯一事实源。逐项验收线在 `perf-thresholds.md`；两者冲突时以本文件的预算项为准，阈值表的行是预算的具体化。
