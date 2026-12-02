# 变异测试调查与落地（O-24）

> 日期：2026-12-03
> 任务：`docs/design/review-and-optimization-2026-12-02.md#O-24`
> 决策门：哪种形态能产出大于 0 的有效变异体，且有至少一个被测试杀死。

## 结论

| 形态 | 有效变异体 | 被杀死 | 判定 |
|---|---|---|---|
| Stryker.NET 5.0.0 + MTP（当前形态） | 0 | 0 | 不可用：工具不支持测试平台 |
| Stryker.NET 5.0.0 + VSTest 形态 | 172 执行 | 0 | 不可用：变异体全部 Survived，工具缺陷 |
| 自建 `tools/mutation-replay.mjs` | 6 | 6 | **可用，已落地** |

采纳自建形态。Stryker 相关改动（VSTest 切换、`stryker-config.json`）已全部回退，仓库不留半成品配置。

## Stryker 为何不可用

### 第一层：MTP 不支持

```
WRN Project 'tests/ImgCs.Tests/ImgCs.Tests.csproj' is using Microsoft.Testing.Platform
    which is not yet supported by Stryker, see stryker-mutator/stryker-net#3094
INF Number of tests found: 0
```

xunit v3 默认启用 Microsoft.Testing.Platform（MTP），`global.json` 的 `test.runner` 也锁定了它。Stryker 5.0.0 只走 VSTest，测试发现数为 0，因此 `effectiveMutants=0`——这就是方案里记录的现象的真实原因，与 `mutate` 过滤、`threshold-break`、目标框架都无关。

### 第二层：切 VSTest 后变异体全部存活

按 xunit 官方模板把测试项目换成 `xunit.v3.mtp-off` + `Microsoft.NET.Test.Sdk` + `xunit.runner.visualstudio`，并移除 `global.json` 的运行器锁定后：

- 测试发现正常：Abstractions 报 906 项，与 `dotnet test` 一致
- 变异体生成正常：Abstractions 172 个，Qoi 424 个
- **但 0 killed**：Abstractions 172 个全部 Survived，Qoi 375 个全部 Survived

Qoi 那一轮的日志暴露了根因：`Number of tests found: 12`，而 Qoi 相关测试远多于此。12 恰好是 ArchitectureTests 的数量。测试发现数与变异体不匹配，Stryker 对每个变异体只跑了一小部分测试，其余变异体自然杀不掉。这是 Stryker 5.0.0 在 .NET 11 + `slnx` + 多层 `ProjectReference` 下的兼容缺陷，不是配置能修的。

### 为什么不降级 Stryker 或改仓库结构迁就它

- 降级：Stryker 4.x 同样不支持 MTP，且 5.0.0 已是当前版本。
- 改结构：让测试项目直接引用每个 codec 项目能改善发现，但 Stryker 的 `OptimizationMode: None` 下全量跑测试的成本是 906 项 × 变异体数，一次完整变异分析要数小时。投入产出不成立。

## 自建形态的做法

`tools/mutation-replay.mjs` + `tools/mutation-replay.json`：

1. 清单声明变异点：`file`、`find`（必须恰好命中 1 次）、`replace`、`reason`、`testFilter`。
2. 脚本先跑一次基线，基线不绿直接退出（killed 无从判定）。
3. 逐个变异体：替换源码 → 跑测试 → 恢复源码 → 记 killed/survived。
4. 恢复失败立即 exit 3，不留脏工作树。

清单选点的原则是「已有门禁反向验证记录过的位置」，与 `docs/design/mutation-canary.md` 的注入点对齐，避免凭空造变异体。

## 当前清单与结果

```
KILLED    limits-always-valid            尺寸上限恒真：负数与超限尺寸会被错误接受
KILLED    limits-pixels-off-by-one       像素总量上限从 <= 改成 <：恰好等于上限的合法尺寸被拒
KILLED    pool-rent-no-increment         租借不计数：泄漏检测的基线判据失效
KILLED    pool-return-no-decrement       归还不减计数：正常往返也会被误判为泄漏
KILLED    decode-error-classify-none     输入错误分类恒假：调用方无法区分输入错误与资源错误
KILLED    png-palette-range-lower        调色板色数下限从 2 放宽到 1：单色被当作合法值

变异体 6 个，killed 6，survived 0
```

## 用法

```bash
node tools/mutation-replay.mjs              # 跑全部
node tools/mutation-replay.mjs --list       # 列清单
node tools/mutation-replay.mjs --only <id>  # 跑单个
node tools/mutation-replay.mjs --json       # 机器可读
```

不进 `verify.sh`：每个变异体跑一次全量测试，6 个约 3 分钟，会拖慢每次提交的门禁。建议周检或改动门禁逻辑后手动跑。

## 后续

清单只有 6 条，覆盖 limits、池所有权、错误分类、选项校验四类。新增门禁时同步补一条对应变异点——这是「验证验证者」的常规动作，与 `mutation-canary.md` 的注入记录互为补充（后者是一次性人工验证，本工具是可重复的回归）。
