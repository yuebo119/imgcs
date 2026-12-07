# imgcs 性能测试系统（v3，2026-11-21 修订）

> 定位：本文件是性能测试系统的组织设计，整合测试集、采集、数据、判定、门禁五层。
> 与既有文件的关系：`performance-plan.md` 管目标与路线；`perf-thresholds.md` 管逐键判定；`perf-budgets.md` 管预算与门禁接线；本文件管系统的组成与数据流。对照体系按 ADR-008 退役为单一外部基线。
> v3 变更（2026-11-21）：测试集层新增外部数据集与解码输入流集；采集层改为格式常用度推进编排 + 顺序轮换 + 批元数据；判定层显式分离观察口径。

## 1. 系统组成与数据流

```mermaid
flowchart LR
    A[测试集 v1<br/>bench/corpus-set/v1<br/>15 PNG + 双哈希 manifest] -->|同像素（种子 0xBEEF）| B[imgcs 采集<br/>bench 矩阵 MatrixRunner]
    A -->|zip 分发 + README 规程| C[基准项目采集<br/>外部一次性]
    S[解码输入流集<br/>bench/corpus/streams<br/>MATRIX_DUMP 落盘 + manifest] -->|--from-streams 同字节| B
    X[外部数据集<br/>GB82 / GB82-SC（CC0）] -->|--corpus external 观察口径| B
    B -->|matrix-*.json / external-*.json 入库| D[(bench/results/)]
    C -->|同构基线表| E[(bench/baselines/)]
    D -->|本库耗时 + 同批参照比值| F[判定层<br/>perf-thresholds.md]
    E -->|基线中位（量级参考）| F
    F -->|四态判定| G[门禁层<br/>perf-budgets + EPSL 对账]
```

## 2. 测试集层（真源：生成参数或登记数据集）

| 项 | 设计 |
|---|---|
| 像素真源 | `tools/ImgCs.CorpusGen`（实现复用 `tests/ImgCs.TestKit/TestCorpus.cs`，单一实现不复制）；SplitMix64 + 固定种子，同参数重跑逐字节一致 |
| 目录结构 | `bench/corpus/pixels/`（RGBA 裸像素）、`bench/corpus/streams/<格式>/`（解码输入流），均不入库；外部数据集按需下载到 `tests/testdata/<格式>/<来源>/`（来源目录隔离；不入库，见 corpus-registry 第二节） |
| 分发集 | `bench/corpus-set/v1/`：15 PNG + 双哈希 manifest（像素 SHA-256 判定锚 + PNG 文件 SHA-256 分发完整性），生成时内嵌往返校验；zip 交付 |
| 解码输入流集 | `MATRIX_DUMP=bench/corpus/streams dotnet run --project bench/ImgCs.Benchmarks -- --matrix` 生成：按格式分目录 + `manifest.json` 逐流哈希；imgcs 编不出的流（渐进式 JPEG）由诊断侧黑盒产 |
| 外部数据集 | GB82（25 张照片）+ GB82-SC（10 张截图），CC0-1.0，按需下载到 `tests/testdata/png/`：正确性对拍（`ExternalCorpusTests`）+ 性能观察；PngSuite（176 张 PNG 特性图）同层下载供正确性用。均不随仓库分发，未下载时相关用例跳过。登记与净室边界见 `docs/corpus-registry.md` 第二节 |
| 入库策略 | 可再生产物与外部语料均不入库（`.gitignore`）；外部语料由 `dotnet tools/scripts/fetch-corpus.cs` 按需下载，manifest 由脚本生成 |

## 2.5 基准键总表（v1.1，2026-11-21 补 TIFF-tiled 与 PBM 流形态定案）

单一事实源是 `MatrixRunner.DefineKeys()`；本表是覆盖对账视图。键分设依据：格式内热点段不同的变体单独设键，共用热点段的并入（明细见 `perf-thresholds.md` 第 1、2 节覆盖对账）。

| 格式 | dec 键 | enc 键 |
|---|---|---|
| JPEG | baseline（4:2:0）、progressive、baseline-444 | baseline（q85）、baseline-444 |
| PNG | noninterlaced、adam7 | PNG（Auto） |
| GIF | GIF | GIF |
| WebP | lossless、lossy | lossless |
| BMP | BMP | BMP |
| TIFF | strips、deflate、lzw、packbits、tiled（TestKit.TiledTiffWriter 手工产流） | none、deflate |
| TGA | TGA（无 RLE 流）、TGA-rle | TGA（RLE）、TGA-type2（无 RLE） |
| PBM | PBM（P4 1 位位图流，与基线同形态）、PBM-ascii（P3 彩色 ASCII 流，与基线同形态） | PBM（对照侧灰度 P5，与历史批口径连续） |
| QOI | QOI | QOI |

| 维度 | 规则 |
|---|---|
| 尺寸 | 1920×1080 全 31 键；256×256 与 64×64 跑全键但阈值表只在 JPEG、PNG、QOI 三代表格式设判定行（固定开销由同一门面与池路径承担，三代表覆盖三种数据通路）。2026-11-21 起 256/64 常态跑 quick 监视（判定档数据以历史已入库批为准，复核触发时显式判定档跑）；`--all-sizes` 保留为从零重建三尺寸判定数据的入口（含 1920，常态不再用它跑 1920 以免与三侧批重复） |
| 语料 | 判定：五形态合成 worst-of-5；观察：GB82/GB82-SC 35 张真实图（`--corpus external`，不进判定） |

命名说明：dec 的 `TGA` 与 enc 的 `TGA-type2` 是同一变体（无 RLE）的两侧，历史命名不一致，保留以维持阈值表与历史数据键名对应。PBM dec 键流由参照编码器按 ColorType 配置产出（P4 = BlackAndWhite + Binary，P3 = Rgb + Plain），enc 键对照单独走 `PbmGrayBinary`（灰度 P5）与 dec 流配置解耦，保持同批比值口径的历史连续性。

## 3. 采集层

### 3.1 imgcs 侧（常态采集）

| 项 | 内容 |
|---|---|
| 入口（统一主流程） | 判定批：`dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix`（主尺寸三侧加 `MATRIX_IMPLS=3`）；小尺寸监视：`--matrix --quick 256 256` 与 `--matrix --quick 64 64`；外部观察：`--matrix --corpus external`（固定 quick 口径）；日常迭代：判定批命令加 `--quick` 与 `--format <格式>` / 键名过滤。常态一轮 = 三侧判定批 + 两条小尺寸 quick + external quick，约 10 分钟（2026-11-21 前为三判定批 + 判定档 external，约 30 分钟：external 转固定 quick、1920 双侧重复批砍除、256/64 转 quick 监视、大键采样下限分级） |
| 编排 | 外层按格式常用度推进（`JPEG>PNG>GIF>WebP>BMP>TIFF>TGA>PBM>QOI`，`MatrixRunner.FormatOrder`），每格式 dec+enc 全键跑完输出小结；常用度只定推进与呈现顺序，不影响测量口径 |
| 两档口径 | 判定档（默认）：自适应预热 ≥50 ms、采样 ≥250 ms（次数上下限 3–60 / 分级下限–200，采样下限按单次耗时分级：≥100 ms→5、≥50 ms→8、否则 11，2026-11-21；大键单次已含大量工作，固定 11 次下限对 ≥100 ms 键造成每段 1.1 s+ 强制成本），数值可进阈值表判定；快速档（`--quick`）：预热 ≥15 ms、采样 ≥80 ms（上下限 3–30 / 7–60），文件名带 `-quick` 后缀、meta 记 `quick: true`，只作迭代方向探测与小尺寸监视，禁止进判定 |
| 双侧默认 | 常态双侧（ours+ref）；第三侧（`MATRIX_IMPLS=3`）是诊断开关，需要时才开，批时长约增半。**2026-11-29 口径升级（ADR-004 第 8 条）**：双侧采集改 `CaseRunner.MeasurePaired` 迭代级 ABBA 交替（共享预热与 GC 屏障，4 轮循环 A-B/B-A/B-A/A-B，各自收中位），语义与旧顺序口径一致（产物/语料/预算/屏障/中位数不变，只细化交替粒度）；四批校准（src 零改动，quick 31 键）新口径批间 \|Δratio\| 均值 1.71%（旧 2.98%）、ours>1ms 漂移中位 1.37%（旧 2.73%），1-2% 级改善由不可判变为中位可见；跨口径 \|Δratio\| 中位 1.97%，历史批比值可直接对照；`MATRIX_LEGACY_ORDER=1` 保留旧口径供对照 |
| 像素一致性 | `MatrixRunner` 内联 `TestCorpus.Build(profile, w, h, 0xBEEF)`，与分发集同参数同像素；解码输入默认自动走流仓库（`bench/corpus/streams` 覆盖本批全部 dec 键即自动启用，manifest 哈希校验；覆盖不全整批现场生成并在 meta 记 `fromStreams: false`，判定批要求 `true`；显式 `--from-streams` 在仓库缺失时报错） |
| 顺序轮换 | 奇数语料 ref 先测（A/B 交替），消除先后顺序效应；第三侧固定末位 |
| 批元数据 | JSON 顶层 `meta`：采集时间、quick 标记、CPU 核数、内存负载与可用量、8.29 MB 填充参照带宽（批首 `fillBandwidthGBpsStart` 与批末 `fillBandwidthGBpsEnd` 各一次，量化跨批机器状态） |
| 五机制 | 确定性语料 / 逐字节对拍 / 哨兵 / GC 屏障（非压实 gen2）/ 自适应预热与迭代（两档门槛见上） |
| 采样 | 每键五语料取最差（比值与耗时）；编码体积按体积比最差语料独立记录 |
| 观察口径 | `--corpus external`：每格式主键 × GB82/GB82-SC（读 `tests/testdata/png/`）每图采集 ours/ref 同批比值，产出 `external-*.json`；不进 perf-thresholds 判定，固定 quick 口径（2026-11-21，观察只需方向性比值；严格观察批属口径切换另行裁决） |
| 产物 | `bench/results/matrix-*.json`（三侧批前缀 matrix3、快速批带 -quick 后缀）与 `external-*.json`；入库集见第 4 节（2026-12-06 起只跟踪证据批） |
| 单点优化验证 | `dotnet tools/scripts/ab-verify.cs --kernel <名称> --baseline <ref>`：worktree 检出基线、两侧独立构建、24 轮交替取末 6 轮中位、噪声带内判「不可判定」，附端到端一栏（`--e2e <格式>`，quick 口径只报方向）。口径与偏差说明见 `docs/architecture.md` 第 12 节（ADR-009 决策 5） |

### 3.2 基准项目侧（一次性或换版时）

按测试集内 `README.md` 规程采集（校验双哈希 → 五形态取最差 → 中位 ×11 → 同构表），产出一表交回，整表替换 `bench/baselines/` 下文件。两侧同像素由第 2 节锚定保证；跨日期非同轮的限制在 `perf-thresholds.md` 文头声明。流集加入分发（同字节解码输入）待基线侧下一次采集时随 v2 分发集一并交付。

## 4. 数据层

| 数据 | 位置 | 入库 | 角色 |
|---|---|---|---|
| 矩阵原始数据 | `bench/results/matrix-*.json`、`matrix3-*.json` | 证据批（被 `perf-thresholds.md` 或文档引用的判定批、每类最新两批、非矩阵命名的专项验证批）；日常迭代批不入库 | 本库耗时与同批参照比值真源；quick 迭代探测批不入库（`.gitignore` 模式 `*-quick-*.json`）；2026-12-06 发布前审计把 548 个无引用迭代批移出跟踪，文件仍在本地可重跑 |
| 外部图观察数据 | `bench/results/external-*.json` | 每类最新两批（观察口径可重跑） | 观察口径真源（不进判定） |
| 基线表 | `bench/baselines/baseline-*.md` | 是 | 比值分母真源（外部采集，静态批，量级参考） |
| 测试集与流集 | `bench/corpus-set/`、`bench/corpus/` | 否（可再生） | 生成参数与哈希锚在 corpus-registry；流 manifest 由 MATRIX_DUMP 产 |
| 外部数据集 | `tests/testdata/png/<来源>/` | 否（按需下载） | GB82/GB82-SC（对拍 + 观察）、PngSuite（正确性）；由 `tools/fetch-corpus.sh` 下载，manifest 由脚本生成 |
| 对比报告 | `bench/reports/*.md` | 否（可再生） | 人读结论；格式为章按常用度序，参照只在表头标识 |

## 5. 判定层（perf-thresholds.md）

1. 单批判定只采信同批 ours/ref 比值（跨批漂移 2.6×，R1）；对基线比值为量级参考。
2. 比值 = 本库五语料最差 ÷ 同批参照；≤1.00× 达标需两批同向且区间不跨 1.00。
3. 无基线数据的键只跟踪本库绝对耗时。
4. 编码键同时受质量与体积双约束。
5. 观察口径（外部真实图）不进 stop/structure-limit 判定；与合成语料结论相反的信号登记 state.md 未决并触发复核，切换判定口径需重新对齐基线侧同图数据后另行裁决。
7. **迭代级 ABBA 交替口径（2026-11-29，ADR-004 第 8 条）**：矩阵双侧默认走 `CaseRunner.MeasurePaired`（共享预热与 GC 屏障，4 轮循环 ABBA 反平衡，各自收中位）；src 零改动下四批 quick 实测批间 |Δratio| 均值 1.71%（旧顺序口径 2.98%）、最大 5.79%（旧 11.15%）、ours>1ms 漂移中位 1.37%（旧 2.73%），2% 以上的真实收益两批同向可判；跨口径 |Δratio| 中位 1.97%，历史判定数据不作废、可与新口径直接对照；`MATRIX_LEGACY_ORDER=1` 环境变量保留旧口径供对照。防回潮线的 |Δratio| ≤0.15 门与两批同向判据不变。

## 6. 门禁层

1. EPSL 对账：`node ~/.zcode/scripts/eps-perf-check.mjs --project .`（基准类接入、开局五件、结果新鲜度）。
2. 防回潮线：28 键同批 ours/ref 比值锚（2026-11-21 改锚，双批较差值 ×1.15 红线，单批越线标黄、两批越线判红；`perf-budgets.md` 2.2）。
3. 提交规范：性能提交附四项（基准键、同批比值、产物哈希、阈值触达）不变。

## 7. 已知缺口与升级路径

| 缺口 | 影响 | 升级路径 |
|---|---|---|
| 解码输入流两侧不同源（各自按锁定参数自产） | 压缩格式解码比值受流特性影响 | imgcs 侧已默认走流仓库（2026-11-21 裁决切换，等价性对照批 28/30 键漂移 <10%）；基线侧随 v2 分发集对齐 |
| 白噪 PNG 编码产物跨进程不一致（2026-11-29 实证闭环，原 [未解] 撤销） | 产物确定性承诺（ADR-005）复核与 PNG enc 体积列 | 已闭环：2026-11-22 zlib 档位自适应后白噪走 NoCompression 确定性路径（判据为输入内容函数），PNG enc 6 独立进程全部 8,296,813 B、TIFF-deflate enc 6 进程全部 6,221,896 B，零二态；`.ai/state.md` 未决 11 已结案，监测条件 = 改 zlib 路径或自适应判据时重启 |
| 基线为静态批，无哨兵控制跨日期漂移 | 比值含机器漂移 | 重大判定前重跑基线；或基线侧提供复跑通道；批元数据的填充带宽提供漂移归因线索 |
| AOT 判定形态未就绪（非缺 MSVC） | 全部数据为 JIT 形态 | MSVC 已于 2026-11-20 解锁且 AOT 探针每轮通过（perf-budgets 4.1 2026-11-25 复验作废「缺 MSVC」结论）；仍缺的两项：bench 工程（BDN 诊断器）无法 AOT 发布、对照侧无 AOT 耗时数据，故同批比值口径的 AOT 判定不可执行。重录路径：aot-probe 最小矩阵 + 对照侧 AOT 数据对齐后另行裁决 |
