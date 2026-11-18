# ADR 索引

> 全量索引。架构相关 ADR 同时出现在 `docs/architecture.md` 第 10 节；两处冲突时以本文件为准。

## 已采纳

| 编号 | 决策 | 文件 |
|---|---|---|
| ADR-001 | 分层形态与依赖方向 | `ADR-001-project-structure.md` |
| ADR-002 | SIMD 分档：标量 + Vector256 + Vector128，不启用 AVX-512 | `ADR-002-simd-tier.md` |
| ADR-003 | 内存策略：两级池 + 条带化 + 零拷贝边界 | `ADR-003-memory-strategy.md` |
| ADR-004 | 测量形态：多实现对同一语料同轮采集 | `ADR-004-measurement.md` |
| ADR-005 | 有损变换用整数实现，确定性承诺跨平台逐字节 | `ADR-005-numeric-determinism.md` |
| ADR-006 | 首版用 BCL 压缩封装，inflate 段预登记结构下限 | `ADR-006-compression-bound.md` |
| ADR-007 | 公开 API 契约：静态门面、解码直写、编码两段式、选项继承、错误码集合 | `ADR-007-public-api.md` |

## 待立项

文档中承诺「写进 ADR」但尚未落地的决策。每条带承诺出处与截止里程碑，逾期未立项视为范围缩水，须在当轮交付报告中说明。

| 编号 | 决策 | 承诺出处 | 截止 |
|---|---|---|---|
| ADR-JPEG-PROG | 渐进式 JPEG 的系数缓冲形态（架构第 3 节的例外登记） | `docs/architecture.md` 第 3 节 | M1 前 |
| ADR-PNG-FILTER | PNG 编码的滤波自适应策略 | `docs/format-scope.md` 2.2 | M2 前 |
| ADR-GIF-QUANT | GIF 编码的 256 色调色板量化算法 | `docs/format-scope.md` 2.2 | M4 前 |
