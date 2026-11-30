# 基准工程

自制 harness，本库与对照黑盒同批交错采集（ADR-004；对照数据不进报告呈现，ADR-008）。

## 组成

| 文件 | 作用 |
|---|---|
| `Program.cs` | 入口：`--matrix`（主流程）/ `--selfcheck` / `--kernel` / `--fuzz` / `--profile` / `--bdn` |
| `CaseRunner.cs` | 两套用例契约（端到端 `IBenchCase`、内核级 `IKernelCase`）、自适应计时器（预热 ≥50 ms、采样 ≥250 ms）、GC 屏障 |
| `MatrixRunner.cs` | 全格式矩阵 v2：外层按格式常用度推进（`FormatOrder`），内层同批交错 + 顺序轮换 + 批元数据；`--corpus external` 真实图观察口径 |
| `FormatCases.cs` | 端到端用例（本库 / 参照 / 诊断第三侧）与参照编码器工厂（参数锁死） |
| `StreamStore.cs` | 解码输入流仓库：`--from-streams` 的 manifest 索引与哈希校验（不符即失败） |
| `OracleKit.cs` | 逐字节对拍与哨兵判定 |
| `ProfileRunner.cs` | 单格式解码循环（dotnet-trace 采样用） |
| 语料实现 | `tests/ImgCs.TestKit/TestCorpus.cs`（ProjectReference 接入，不在本工程复制） |

## 矩阵入口（v2 编排，统一主流程）

```
# 判定批（严格档，数值可进阈值表判定；--all-sizes 一条命令跑完 1920x1080/256x256/64x64）
dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix --all-sizes
# 日常迭代（快速档：预热 ≥15 ms、采样 ≥80 ms，结果带 -quick 后缀不进判定）
dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix --quick --format JPEG
# 其他开关
--matrix [宽 高] [--all-sizes] [--format <格式>] [--from-streams] [--quick] [键名过滤]
--matrix --corpus external [--format <格式>] [--quick]   # 真实图观察口径（读 tests/testdata/png/）
MATRIX_DUMP=bench/corpus/streams ... --matrix            # 生成解码流集（按格式分目录 + manifest 多尺寸合并写）
MATRIX_IMPLS=3 ... --matrix                              # 加测第三侧（诊断口径，需要时才开）
MATRIX_VERBOSE=1 ...                                     # 逐语料明细
```

2026-11-21 入口精简：`--suite`（三侧采集已被 MATRIX_IMPLS=3 矩阵覆盖）与 `--case`（注册表从未填充）退役删除。

**小尺寸批必须用 `--all-sizes` 单进程跑，禁止单独起 `--matrix 256 256` / `--matrix 64 64` 进程**（2026-11-30 第 124 轮实证）：冷进程内各格式首个用例在 50 ms 预热窗口里跑不到 tier1 晋升阈值（约 30 次调用），256 批 10 键 / 64 批 17 键被放大 2–46×（PNG-noninterlaced WhiteNoise 8.6 vs 0.19 ms）；`--all-sizes` 先跑 1920 天然完成预热。取证与处置见 `bench/reports/full-rerun-2026-11-30-r124.md` §5。

顺序轮换：奇数语料 ref 先测（A/B 交替），消除先后顺序效应。

## 五个必须保留的机制

| # | 机制 | 不保留的后果 |
|---|---|---|
| 1 | 确定性语料（固定种子 0xBEEF） | 两次跑的不是同一份输入 |
| 2 | 逐字节对拍 | 变快但产物变了，属行为回归 |
| 3 | 哨兵项（未改动项同批） | 机器漂移被误读成收益 |
| 4 | GC 屏障（每用例前非压实 gen2） | 前序残留大对象造成双峰中位数 |
| 5 | 自适应预热与迭代 | 小图停在 JIT tier0，数字差 7 倍 |

## 两套用例形态

| 形态 | 用途 | 采集规则 |
|---|---|---|
| 端到端 `IBenchCase` | 阈值表判定、产物哈希 | 自适应（预热 ≥50 ms、采样 ≥250 ms），每例前 gen2 屏障 |
| 内核级 `IKernelCase` | 阶段 2 加速比准入（microform-checklist 第三问） | 不跑 GC 屏障，迭代更多 |

内核级耗时在微秒级，gen2 屏障会主导测量，所以两种形态分开采集，结论不得混用。
