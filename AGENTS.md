# imgcs 项目规则

本文件是项目级规则，与全局 `~/.zcode/AGENTS.md` 同时生效。冲突时全局的 P0 硬约束优先。

## 项目定位

纯托管 C# 图像编解码库，13 个 ImageFormat（9 个编解码格式 + ICO/CUR/ANI/EXR），净室实现，性能对比唯一基准为 `bench/baselines/` 外部基线表（ADR-008，2026-11-19 对照体系退役）。

## 会话启动清单（每次会话开始）

1. 读 `docs/requirements.md` 第 1 节与第 5 节：目标与验收标准。
2. 读 `docs/compliance.md` 第 1、3、4 节：允许读什么、禁开什么、黑盒边界。
3. 读 `.ai/state.md` 的 `next` 与「未决」。
4. 提性能建议前读 `.ai/perf-ledger.md` 的表 2（明确不做）与表 3（勿重开）。
5. 读 `perf-thresholds.md` 中本轮涉及格式的行，确认判定动作。

## 净室硬约束

| 编号 | 禁止 |
|---|---|
| NR-01 | 打开任何参考实现的源码、头文件、反编译输出、符号表、PDB |
| NR-02 | 用代码检索工具搜索参考实现 |
| NR-03 | 把参考实现代码、常量表、命名、结构粘进提示词或 `src/` |
| NR-04 | 在注释里写"参考某库""与某实现一致" |
| NR-05 | 用采样器观察对照实现的内部调用栈并据此改写本库 |
| NR-06 | 在文档、注释、提交信息中写对照实现名称（允许位置见 `docs/compliance.md` CR-07：许可声明、语料来源登记、专利排除清单、对照黑盒基础设施的包引用与用例标识（bench 树、tests 对拍、aot-probe 脚本）；多对照性能呈现已按 ADR-008 退役） |

NR-06 的机械载体（缺一即漏）：写时由 `tools/githooks/commit-msg` 拒绝含名称的提交信息（名单单一事实源 `tools/forbidden-names.txt`），事后由 `tools/scripts/name-scan.cs` 扫全历史与正文（已接入 `tools/scripts/verify.cs` 第 7 步）。写文档或提交信息需要指对照侧时，直接用 `docs/compliance.md` 1.1 的代称表。

允许：阅读公开规范正文；调用对照实现公开 API 做黑盒对比。

## 性能工程

- 主方案：`~/.zcode/references/EXTREME_PERF_SYSTEM.md`（EPSL v1.9，§4.14 是开局五件与跨项目复用）
- 计算密集读 `~/.zcode/references/PERF_NATIVE_PLAYBOOK.md`，托管与 IO 读 `PERF_MANAGED_DISCIPLINE.md`
- 本项目目标与路线：`docs/performance-plan.md`
- 逐项验收线：`perf-thresholds.md`（判定动作四态：continue / stop / structure-limit / review；不参与判定的键标「观察」，由 `tools/scripts/threshold-tally.cs` 单独统计）
- 系统组织设计（测试集/采集/数据/判定/门禁五层与数据流）：`docs/perf-test-system.md`
- 预算与门禁：`perf-budgets.md`
- 开局五件：`bench/ImgCs.Benchmarks/`、`perf-thresholds.md`、`microform-checklist.md`、`perf-falsified-index.json`、试点单元
- 设计硬约束：AOT-first（NFR-04 与 C-12）、单线程（C-13）、画质不降（2.5）；触及这三条的改动先读 `docs/requirements.md` 对应节，性能判定形态见 `docs/performance-plan.md` 第 3 节
- 对账：`node ~/.zcode/scripts/eps-perf-check.mjs --project .`

深挖只按触发条件启动：门禁红、量级越界、新增格式、阈值烧穿、阶段边界、项目完成。其余场合不跑全量扫描。

## 决策载体

三处任一命中即视为已裁决，提重复建议前必查：

1. `docs/decisions/` 的 ADR
2. `.ai/perf-ledger.md` 的表 2 与表 3
3. `perf-thresholds.md` 的判定动作列

## 目录与命名

| 目录 | 内容 |
|---|---|
| `src/` | 库代码，分层见 `docs/architecture.md` |
| `tests/` | 单元、行为、能力矩阵测试 |
| `bench/` | 基准工程、结果、报告 |
| `docs/` | 需求、范围、架构、性能、合规、ADR |
| `.ai/` | 状态、性能台账、失败模式 |

命名：格式项目用 `ImgCs.Codecs.<格式>`；内核放各项目 `Kernels/` 子目录；公开 API 用 `Try` 前缀表示可恢复失败。

## 提交规范

- 格式：`类型：描述`（类型用 feat / fix / perf / docs / test / refactor / chore）
- 性能提交必须附四项：基准键、改动前后的同批比值、产物哈希是否变化、是否触达阈值
- 单次提交只做一件事；架构级改动与微形态改动不得同提交
- 改动 `src/` 的提交必须说明依据的规范章节或 ADR 编号
- 提交信息不得写对照库名，指对照侧用 `docs/compliance.md` 1.1 的代称表；`tools/githooks/commit-msg` 会拒绝含名称的提交（安装一次：`git config core.hooksPath tools/githooks`）

## 文档同步

| 变更 | 必须同步 |
|---|---|
| 新增或删除格式 | `format-scope.md` 矩阵、`perf-thresholds.md` 行、`README.md` 格式清单 |
| 新增格式或编码策略 | `docs/compliance.md` 第 5 节查表，提交信息注明结论与本表行号 |
| 改变性能目标 | `performance-plan.md` 第 1 节、`perf-thresholds.md` 目标值列 |
| 架构选择变化 | 新建 ADR，并在 `architecture.md` 第 13 节索引 |
| 新增证伪 | `perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 3 |
