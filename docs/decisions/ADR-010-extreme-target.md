# ADR-010：约束内的极致化目标与增量架构路线

- 状态：已接受（2026-12-01）
- 决策人：项目负责人（2026-12-01 指令按 `extreme-redesign-plan.md` 与任务清单实施）
- 关联：ADR-001、ADR-002、ADR-003、ADR-005、ADR-006、ADR-007、ADR-009
- 实施入口：`docs/design/extreme-redesign-plan.md`、`docs/design/extreme-redesign-tasks.md`

## 背景

`extreme-redesign-draft.md` 提出了并行、native 压缩、SIMD-512、HDR、ICC、元数据与动画等扩展方向，但其中部分结论与既有 ADR、产品范围或确定性承诺冲突，性能收益也未经同批验证。该草案不再作为开工依据。

本 ADR 将“极致”定义为可验证的目标函数，并规定只有通过决策门的条件能力才能进入实施。

## 目标函数

| 优先级 | 目标 | 观测量 | 硬边界 |
|---|---|---|---|
| 1 | 正确性与鲁棒性 | 无损逐字节、有损精度、畸形输入失败率 | 不低于 `requirements.md` 第 5 节 |
| 2 | 可验证性 | 结论可复现、门禁可反向验证 | 无数据不判绿 |
| 3 | 性能 | 同批比值、端到端耗时、扩展效率 | 防回潮线不回退 |
| 4 | 内存与 AOT | 全线程分配、峰值工作集、AOT 行为 | AOT 0 警告，分配不升 |
| 5 | 兼容与可维护性 | 公开 API 一致性、迁移成本、模块边界；兼容优先级按 ADR-011 | 唯一标准 API，无兼容垫片 |

## 决策

### 1. 保留现有架构主骨架

保留四层单向依赖、`ImageCodec` 静态门面、枚举 switch、各格式静态入口、三段数据流、条带化、零拷贝直写与两段式编码。

不新增 `ICodecBackend` 注册表。注册表的复活条件继续按 ADR-009 执行。

### 2. 公开 API 只做增量重载

> 本节已由 ADR-011（2026-12-01）取代。现行决策不考虑旧 API 兼容，删除旧重载、Stream、能力查询与默认选项工厂；以下内容保留为历史依据。

旧签名原样保留。第一阶段仅新增：

- `DecodeLimits`
- `DecodeOptions`
- `ImageCodec.TryReadInfo(..., DecodeOptions options)`
- `ImageCodec.TryDecodeInto(..., DecodeOptions options)`

`DecodeLimits` 只能收紧 `ImageLimits`，不能放宽硬上限。旧方法转发到 `DecodeOptions.Default`。

### 3. 条件能力默认关闭

| 能力 | 默认状态 | 激活条件 |
|---|---|---|
| 多线程并行编解码 | 单线程 | DG-01 与 DG-07 |
| native 压缩 | 仅 BCL | DG-04 |
| AVX-512 | 不启用 | DG-06 |
| HDR、ICC、EXIF/XMP、动画 | 不扩展 | DG-05 |
| ImageView 替换旧签名 | 不实施 | DG-02 |

### 4. 先建立证据，再改生产路径

并行、压缩和 SIMD 候选先进入基准探针，取得同批 A/B、产物哈希、分配与噪声带证据后，才能决定是否接入。未经证据支持的收益不写入阈值表。

### 5. 安全与测量门禁先于优化

实施limits、池所有权、进程总分配与 mutation canary。每个新门禁必须用已知坏实现证明会失败。

## 取代草案中的哪些结论

| 草案结论 | 本 ADR 裁决 |
|---|---|
| `TryEncode` 改为 `ImageView` | 不替换旧签名；收益不足以覆盖 290 处迁移与回归成本 |
| 新增 `ICodecBackend` 与 `CodecRegistry` | 不新增；保留 switch 与契约测试 |
| `DecodeOptions.Parallel` 默认 Auto | 不新增公开并行选项；DG-01 未通过 |
| `EnableNativeAcceleration` 默认 true | 不新增；DG-04 未通过，BCL 保持默认 |
| 默认启用 SIMD-512 第四档 | 不启用；ADR-002 与 DG-06 保持 |
| 扩展 `PixelFormat`、`ImageInfo`、元数据与动画字段 | 不在第一阶段实施；DG-05 未通过 |
| `MaxPixels` 调整为 268,435,456 | 不调整；DG-03 保持现有 1 亿像素上限 |
| `DecodeContext` 使用 `ref struct` | 使用普通 `readonly struct`，只存限界值，便于未来条件路径传递 |

## 决策门

七项决策门的状态与证据要求由实施总方案第 4 节定义。未通过的任务保持 `GATED`，不得以技术优化名义提前实施。

## 验证

1. `dotnet build -c Release` 0 警告 0 错误。
2. `dotnet test -c Release --no-build` 全绿。
3. `bash tools/verify.sh` 全绿；AOT 环境跳过须单独登记。
4. 新公开 API 的 PublicAPI 基线与兼容测试通过。
5. 性能任务附基准键、同批比值、产物哈希与阈值结论。

## 回滚

每个任务独立提交。公开 API 只增不减；条件能力未激活时不进入默认发布路径。出现 AOT 警告、分配回退、确定性失败或性能越线时，回滚最近一个任务提交并复测。

> 本节“公开 API 只增不减”已由 ADR-011（2026-12-01）取代；现行决策不考虑旧 API 兼容，允许直接删除旧入口。
