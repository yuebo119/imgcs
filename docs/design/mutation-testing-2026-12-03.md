# 变异测试调查与落地（O-24）

> 日期：2026-12-03（2026-12-03 修订：Stryker 升级到 5.2.0 后 MTP 可用）
> 任务：`docs/design/review-and-optimization-2026-12-02.md#O-24`
> 决策门：哪种形态能产出大于 0 的有效变异体，且有至少一个被测试杀死。

## 结论

| 形态 | 有效变异体 | 被杀死 | 判定 |
|---|---|---|---|
| Stryker.NET 5.0.0 + MTP | 0 | 0 | 不可用：5.0.0 无 MTP runner 选项 |
| Stryker.NET 5.2.0 + MTP（`--test-runner mtp`） | 4 | 4 | **可用**（`DecodeErrorExtensions.cs` 得分 100.00%） |
| 自建 `tools/mutation-replay.mjs` | 6 | 6 | 可用（快速回归，不依赖外部工具版本） |

采纳两个载体并存：Stryker 5.2.0 做完整变异分析（周检或改动门禁逻辑后），自建 `tools/mutation-replay.mjs` 做秒级快速回归（进本地验证）。两者都跑在本仓原生 MTP 形态上。

## 版本历史澄清

### 5.0.0：无 MTP 支持

```
WRN Project 'tests/ImgCs.Tests/ImgCs.Tests.csproj' is using Microsoft.Testing.Platform
    which is not yet supported by Stryker, see stryker-mutator/stryker-net#3094
INF Number of tests found: 0
```

5.0.0 只走 VSTest，测试发现数为 0，这是最初 `effectiveMutants=0` 的真实原因。

### 5.1.0 / 5.2.0：MTP 支持落地

5.1.0 与 5.2.0 的 release notes 含大量 `mtp:` 前缀的修复与特性（如「apply test-case-filter when using MTP testrunner」），并新增 CLI 选项 `--test-runner <vstest,mtp>`（默认 vstest）。显式指定 `--test-runner mtp` 后，本仓原生 MTP 形态直接可用，无需任何测试项目改造。

### 一个已废弃的弯路：切 VSTest

基于 5.0.0 的限制，曾把测试项目换成 `xunit.v3.mtp-off` + `Microsoft.NET.Test.Sdk` + `xunit.runner.visualstudio` 并移除 `global.json` 的运行器锁定。切到 VSTest 后测试发现与变异体生成都正常，但变异体全部 Survived（Qoi 那轮报 12 项测试，恰好是 ArchitectureTests 的数量，与变异体数不匹配）。

这条路在 5.2.0 下不需要了：仓库保持纯 MTP，`global.json` 的运行器锁定保留，测试项目不引 `Microsoft.NET.Test.Sdk`。Stryker 的 MTP 支持由 `stryker-config.json` 的 `test-runner: mtp` 提供。

## Stryker 5.2.0 的配置

`stryker-config.json`（仓库根）：

```json
{
  "stryker-config": {
    "project": "src/ImgCs.Abstractions/ImgCs.Abstractions.csproj",
    "configuration": "Release",
    "test-runner": "mtp",
    "mutation-level": "Standard",
    "reporters": ["cleartext", "json"],
    "thresholds": { "high": 80, "low": 60, "break": 0 }
  }
}
```

要点：

- `test-runner: mtp` 是必须项。缺省走 VSTest，会报「找不到 testhost」。
- 5.2.0 在 solution context（存在 `ImgCs.slnx`）下**不允许** `test-projects` 字段，测试项目由 Stryker 自动发现。配置里不写 `test-projects`。
- 全项目变异（Abstractions 172 个变异体 × 906 项测试）耗时以小时计，日常用命令行 `--mutate` 限定到改动文件：

```bash
dotnet stryker -f stryker-config.json --mutate "**/DecodeErrorExtensions.cs"
```

## 自建形态的定位

`tools/mutation-replay.mjs` + `tools/mutation-replay.json`：

1. 清单声明变异点：`file`、`find`（必须恰好命中 1 次）、`replace`、`reason`、`testFilter`。
2. 脚本先跑一次基线，基线不绿直接退出（killed 无从判定）。
3. 逐个变异体：替换源码 → 跑测试 → 恢复源码 → 记 killed/survived。
4. 恢复失败立即 exit 3，不留脏工作树。

与 Stryker 的分工：Stryker 覆盖面广、需要工具环境与较长耗时，适合周检；mutation-replay 只有 6 条精选变异点，秒级完成，适合本地改动后随手跑。清单选点对齐 `docs/design/mutation-canary.md` 已有的门禁反向验证注入点。

## 当前清单与结果

```
KILLED    limits-always-valid            尺寸上限恒真：负数与超限尺寸会被错误接受
KILLED    limits-pixels-off-by-one       像素总量上限从 <= 改成 <：恰好等于上限的合法尺寸被拒
KILLED    pool-rent-no-increment         租借不计数：泄漏检测的基线判据失效
KILLED    pool-return-no-decrement       归还不减计数：正常往返也会被误判为泄漏
KILLED    decode-error-classify-none     输入错误分类恒假：调用方无法区分输入错误与资源错误
KILLED    png-palette-range-lower        调色板色数下限从 2 放宽到 1：单色被当作合法值
```

## 用法

```bash
# Stryker（完整分析，需 dotnet-stryker 5.2.0+）
dotnet stryker -f stryker-config.json --mutate "**/<改动文件>.cs"

# 自建快速回归
node tools/mutation-replay.mjs              # 跑全部
node tools/mutation-replay.mjs --list       # 列清单
node tools/mutation-replay.mjs --only <id>  # 跑单个
```

## 后续

新增门禁时，Stryker 侧无需清单，自建 mutation-replay 侧补一条对应变异点。两者互为补充：Stryker 是覆盖面，mutation-replay 是快速回归。
