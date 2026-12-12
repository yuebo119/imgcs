# imgcs 项目规则

纯托管 C# 图像编解码库，净室实现，性能基准为 `bench/baselines/` 外部基线表（ADR-008）。

## 净室

- 不打开参考实现源码、头文件、反编译输出、符号表、PDB；不用检索工具搜参考实现。
- 不把参考实现代码、常量表、命名粘进提示词或 `src/`；注释不写「参考某库」「与某实现一致」。
- 文档、注释、提交信息不写对照实现名称；代称见 `docs/compliance.md` 1.1。

## 性能

- 主方案 `~/.zcode/references/EXTREME_PERF_SYSTEM.md`；验收线 `perf-thresholds.md`；目标 `docs/performance-plan.md`。
- 硬约束：AOT-first、单线程、画质不降（见 `docs/requirements.md`）。
- 性能提交四项：基准键、同批比值、产物哈希、阈值。

## 决策载体

提重复建议前查三处：`docs/decisions/` 的 ADR、`.ai/perf-ledger.md` 表 2/表 3、`perf-thresholds.md` 判定动作列。

## 文档同步

| 变更 | 必须同步 |
|---|---|
| 新增或删除格式 | `format-scope.md` 矩阵、`perf-thresholds.md` 行；README 清单由 `readme-formats` 门禁校验 |
| 新增格式或编码策略 | `docs/compliance.md` §5 查表 |
| 改变性能目标 | `performance-plan.md` §1、`perf-thresholds.md` 目标值列 |
| 架构选择变化 | 新建 ADR，并在 `architecture.md` §13 索引 |
| 新增证伪 | `perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 3 |

## 结构与提交

- 格式项目 `ImgCs.Codecs.<格式>`；内核在 `Kernels/`；公开 API 用 `Try` 前缀。
- 提交格式 `类型：描述`；改 `src/` 说明规范章节或 ADR；单次提交只做一件事。
