# imgcs 性能测试系统（v2，2026-11-19 定稿）

> 定位：本文件是性能测试系统的组织设计，整合测试集、采集、数据、判定、门禁五层。
> 与既有文件的关系：`performance-plan.md` 管目标与路线；`perf-thresholds.md` 管逐键判定；`perf-budgets.md` 管预算与门禁接线；本文件管系统的组成与数据流。对照体系按 ADR-008 退役为单一外部基线。

## 1. 系统组成与数据流

```mermaid
flowchart LR
    A[测试集 v1<br/>bench/corpus-set/v1<br/>15 PNG + 双哈希 manifest] -->|同像素（种子 0xBEEF）| B[imgcs 采集<br/>bench 矩阵 MatrixRunner]
    A -->|zip 分发 + README 规程| C[基准项目采集<br/>外部一次性]
    B -->|matrix-*.json 入库| D[(bench/results/)]
    C -->|同构基线表| E[(bench/baselines/)]
    D -->|本库耗时| F[判定层<br/>perf-thresholds.md]
    E -->|基线中位| F
    F -->|四态判定| G[门禁层<br/>perf-budgets + EPSL 对账]
```

## 2. 测试集层（真源：生成参数）

| 项 | 设计 |
|---|---|
| 唯一来源 | `tools/ImgCs.CorpusGen`（实现复用 `tests/ImgCs.TestKit/TestCorpus.cs`，单一实现不复制） |
| 确定性 | SplitMix64 + 固定种子；同参数重跑逐字节一致（2026-11-19 验证 15 文件双哈希一致） |
| 锚定 | manifest 双哈希：像素 SHA-256（跨格式可比的判定锚）+ PNG 文件 SHA-256（分发完整性） |
| 内嵌校验 | 生成时本库编码→本库解码→与源逐字节比对；任一失败非零退出 |
| 版本 | 目录版本号 v1；升级（如 v2 附解码输入流）用新目录，不原地覆盖 |
| 入库策略 | 可再生产物不入库（`.gitignore`），生成参数与哈希锚登记 `docs/corpus-registry.md` 一之二；zip 交付 |

## 3. 采集层

### 3.1 imgcs 侧（常态采集）

| 项 | 内容 |
|---|---|
| 入口 | `dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix <宽> <高> [过滤]` |
| 像素一致性 | `MatrixRunner` 内联 `TestCorpus.Build(profile, w, h, 0xBEEF)`，与测试集 v1 同参数同像素；一致性由生成参数与 TestCorpus 单一实现保证，不需要运行时读测试集文件 |
| 五机制 | 确定性语料 / 逐字节对拍 / 哨兵 / GC 屏障（非压实 gen2）/ 预热 3（ADR-004，继承） |
| 采样 | 中位 ×11，每键五语料取最差 |
| 产物 | `bench/results/matrix-<尺寸>-<时间戳>.json` 入库（数据真源） |

### 3.2 基准项目侧（一次性或换版时）

按测试集内 `README.md` 规程采集（校验双哈希 → 五形态取最差 → 中位 ×11 → 同构表），产出一表交回，整表替换 `bench/baselines/` 下文件。两侧同像素由第 2 节锚定保证；跨日期非同轮的限制在 `perf-thresholds.md` 文头声明。

## 4. 数据层

| 数据 | 位置 | 入库 | 角色 |
|---|---|---|---|
| 矩阵原始数据 | `bench/results/matrix-*.json` | 是 | 本库耗时真源 |
| 基线表 | `bench/baselines/baseline-*.md` | 是 | 比值分母真源（外部采集，静态批） |
| 测试集 | `bench/corpus-set/v1/` | 否（可再生） | 像素真源的生成参数在 corpus-registry |
| 对比报告 | `bench/reports/imgcs-vs-baseline-*.md` | 否（可再生） | 人读结论 |

## 5. 判定层（perf-thresholds.md）

1. 比值 = 本库五语料最差 ÷ 基线中位；≤1.00× 达标，单批达标标 continue 待二批同向。
2. 无基线数据的键（渐进式 JPEG、444、Adam7、LZW、256×256 及以下）只跟踪本库绝对耗时。
3. 编码键同时受质量与体积双约束（体积对基线产物，语料未对齐时只作方向参考）。

## 6. 门禁层

1. EPSL 对账：`node ~/.zcode/scripts/eps-perf-check.mjs --project .`（基准类接入、开局五件、结果新鲜度）。
2. 防回潮线：原 30 键 +10% 红线锚定对照比值，对照退役后待复评为本库绝对耗时锚定或对基线比值锚定（`.ai/state.md` 未决 10）。
3. 提交规范：性能提交附四项（基准键、同批比值、产物哈希、阈值触达）不变。

## 7. 已知缺口与升级路径

| 缺口 | 影响 | 升级路径 |
|---|---|---|
| 解码输入流两侧不同源（各自按锁定参数自产） | 压缩格式解码比值受流特性影响 | v2 预分发解码输入流（imgcs 编不出 progressive，该键流需外部生成） |
| 白噪 PNG 编码产物跨进程不一致（8,298,078 vs 10,373,621，同输入同库）[未解] | 产物确定性承诺（ADR-005）复核与 PNG enc 体积列 | 专项调查（候选：zlib native 进程环境差异）；`.ai/state.md` 未决 11 |
| 基线为静态批，无哨兵控制跨日期漂移 | 比值含机器漂移 | 重大判定前重跑基线；或基线侧提供复跑通道 |
| AOT 判定推迟（缺 MSVC） | 全部数据为 JIT 形态 | 工具链到位后按 `perf-budgets.md` 4.1 重录 |
