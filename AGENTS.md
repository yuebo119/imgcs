# imgcs 项目规则

本文件是项目级规则，与全局 `~/.zcode/AGENTS.md` 同时生效。冲突时全局的 P0 硬约束优先。

## 项目定位

纯托管 C# 图像编解码库，净室实现，性能基准唯一为 `bench/baselines/` 外部基线表（ADR-008）。格式与能力清单的事实源是 `docs/capability-matrix.md`。

## 会话启动

读 `docs/requirements.md` §1/§5、`docs/compliance.md` §1/§3/§4、`.ai/state.md` 的 next 与未决、`.ai/perf-ledger.md` 表 2/表 3、`perf-thresholds.md` 本轮涉及格式的行。

## 净室硬约束

| 编号 | 禁止 |
|---|---|
| NR-01 | 打开任何参考实现的源码、头文件、反编译输出、符号表、PDB |
| NR-02 | 用代码检索工具搜索参考实现 |
| NR-03 | 把参考实现代码、常量表、命名、结构粘进提示词或 `src/` |
| NR-04 | 在注释里写"参考某库""与某实现一致" |
| NR-05 | 用采样器观察对照实现的内部调用栈并据此改写本库 |
| NR-06 | 在文档、注释、提交信息中写对照实现名称 |

NR-06 的载体：`tools/githooks/commit-msg` 写时拒绝；`tools/scripts/name-scan.cs` 扫全历史与正文（verify 第 7 步）。允许位置与代称表见 `docs/compliance.md` CR-07 与 1.1。允许读公开规范正文，调用对照实现公开 API 做黑盒对比。

## 性能工程

- 主方案 `~/.zcode/references/EXTREME_PERF_SYSTEM.md`（EPSL v1.10，§4.14 开局五件）；计算密集 `PERF_NATIVE_PLAYBOOK.md`，托管与 IO `PERF_MANAGED_DISCIPLINE.md`
- 本项目：目标与路线 `docs/performance-plan.md`；逐项验收线 `perf-thresholds.md`（四态 continue / stop / structure-limit / review；「观察」键由 `threshold-tally.cs` 统计）；系统设计 `docs/perf-test-system.md`；预算 `perf-budgets.md`
- 开局五件：`bench/ImgCs.Benchmarks/`、`perf-thresholds.md`、`microform-checklist.md`、`perf-falsified-index.json`、试点单元
- 设计硬约束：AOT-first（NFR-04、C-12）、单线程（C-13）、画质不降（2.5）；触及先读 `docs/requirements.md` 对应节
- 深挖只按触发条件启动：门禁红、量级越界、新增格式、阈值烧穿、阶段边界、项目完成
- 对账：`node ~/.zcode/scripts/eps-perf-check.mjs --project .`

## 决策载体

提重复建议前查三处：`docs/decisions/` 的 ADR、`.ai/perf-ledger.md` 表 2/表 3、`perf-thresholds.md` 判定动作列。

## 目录与命名

- `src/` 库代码（分层见 `docs/architecture.md`），`tests/` 测试，`bench/` 基准，`docs/` 规格与 ADR，`.ai/` 状态与台账
- 新格式项目名 `ImgCs.Codecs.<格式>`；内核放各项目 `Kernels/`；公开 API 用 `Try` 前缀表示可恢复失败
- 命名、文件规模、依赖方向、内核登记由 pre-commit / verify 门禁校验，不在此重复

## 提交

- 格式 `类型：描述`，类型 feat / fix / perf / docs / test / refactor / chore / ci / api-baseline；`commit-msg` 强制格式、NR-06、perf 四项与 src 依据
- perf 提交四项：基准键、同批比值、产物哈希是否变化、是否触达阈值
- 单次提交只做一件事；架构级与微形态改动不同提交

## 文档同步

| 变更 | 必须同步 |
|---|---|
| 新增或删除格式 | `format-scope.md` 矩阵、`perf-thresholds.md` 行；README 清单由 `readme-formats` 门禁校验 |
| 新增格式或编码策略 | `docs/compliance.md` §5 查表，提交信息注明结论与本表行号 |
| 改变性能目标 | `performance-plan.md` §1、`perf-thresholds.md` 目标值列 |
| 架构选择变化 | 新建 ADR，并在 `architecture.md` §13 索引 |
| 新增证伪 | `perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 3 |
