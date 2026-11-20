# 基准工程

自制 harness，本库与对照黑盒同批交错采集（ADR-004；对照数据不进报告呈现，ADR-008）。

## 组成

| 文件 | 作用 |
|---|---|
| `Program.cs` | 入口：`--selfcheck` / `--matrix` / `--kernel` / `--fuzz` / `--suite` / `--profile` / `--bdn` / `--case` |
| `CaseRunner.cs` | 两套用例契约（端到端 `IBenchCase`、内核级 `IKernelCase`）、自适应计时器（预热 ≥50 ms、采样 ≥250 ms）、GC 屏障 |
| `MatrixRunner.cs` | 全格式矩阵 v2：外层按格式常用度推进（`FormatOrder`），内层同批交错 + 顺序轮换 + 批元数据；`--corpus external` 真实图观察口径 |
| `FormatCases.cs` | 端到端用例（本库 / 参照 / 诊断第三侧）与参照编码器工厂（参数锁死） |
| `StreamStore.cs` | 解码输入流仓库：`--from-streams` 的 manifest 索引与哈希校验（不符即失败） |
| `OracleKit.cs` | 逐字节对拍与哨兵判定 |
| `ProfileRunner.cs` | 单格式解码循环（dotnet-trace 采样用） |
| 语料实现 | `tests/ImgCs.TestKit/TestCorpus.cs`（ProjectReference 接入，不在本工程复制） |

## 矩阵入口（v2 编排）

```
dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix [宽 高] [--format <JPEG|PNG|GIF|WebP|BMP|TIFF|TGA|PBM|QOI>] [--from-streams] [键名过滤]
dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix --corpus external [--format <格式>]
MATRIX_DUMP=bench/corpus/streams dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix   # 生成解码流集（按格式分目录 + manifest）
MATRIX_IMPLS=3 ... --matrix   # 加测第三侧（诊断口径，不进判定）
MATRIX_VERBOSE=1 ...          # 逐语料明细
```

环境变量与顺序轮换：奇数语料 ref 先测（A/B 交替），消除先后顺序效应。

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
