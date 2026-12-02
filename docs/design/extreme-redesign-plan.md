# imgcs 极致化实施总方案（论证版）

> 版本：v1.0（2026-12-01）
> 状态：待评审。本文是实施总方案，不自动解除任何现有需求约束。
> 配套任务清单：[extreme-redesign-tasks.md](extreme-redesign-tasks.md)
> 取代关系：本方案取代 `extreme-redesign-draft.md` 作为实施入口；原草案保留为历史候选，不再作为开工依据。

## 1. 执行规则

1. 现有硬约束继续生效：C-13 单线程、NFR-08 无第三方运行时依赖、1 亿像素上限、ADR-007 静态门面、ADR-009  switch 分派、ADR-002 三档 SIMD。
2. 决策门未通过时，对应任务保持 `GATED`，不得以“技术优化”名义先行实施。
3. 公开 API 采用增量扩展：旧签名原样保留，新能力用新重载或新类型加入。
4. 每个任务单独提交，提交前运行该任务验收命令；性能任务必须附基准键、同批比值、产物哈希与阈值结论。
5. 本方案中的性能收益均为待验证假设。未取得同批 A/B 证据前，不写入阈值表，不宣称收益。

## 2. 目标函数

“极致”按以下可观测目标定义，优先级从高到低：

| 序 | 目标 | 观测量 | 硬边界 |
|---|---|---|---|
| 1 | 正确性与鲁棒性 | 无损逐字节、有损精度、畸形输入失败率 | 不低于现有 requirements §5 |
| 2 | 可验证性 | 每个结论可复现、每个门禁可被反向验证 | 无数据不判绿 |
| 3 | 性能 | 同批 ours/ref 比值、端到端耗时、扩展效率 | 现有防回潮线不回退 |
| 4 | 内存与 AOT | 全线程分配、峰值工作集、AOT 产物行为 | AOT 0 警告，分配不升 |
| 5 | 兼容与可维护性 | 二进制兼容、调用点迁移数、模块边界 | 旧公开签名保留 |

规模标记：S 为 1 至 2 个文件，M 为 3 至 5 个文件，L 为跨模块或需要新分发形态。

## 3. 充分论证

### 3.1 候选方案对比

| 候选 | 优点 | 代价/缺陷 | 结论 |
|---|---|---|---|
| A. 保持现状 | 风险最低，现有验证体系成熟 | 单线程、压缩封装、SIMD 档位仍限制上限 | 作为基线保留 |
| B. 原 v0.1 大改 | 一次覆盖并行、native、HDR、ICC、动画 | 与多项 ADR 冲突，API 破坏，收益未测，验收空泛 | 否决 |
| C. 分阶段增量方案 | 先证据后改造，旧 API 保留，条件分支可回滚 | 周期更长，需要持续维护决策门 | 采纳 |

### 3.2 为什么保留静态门面与 switch

- 门面每图调用一次，位于热循环之外。
- ADR-009 已量化接口注册表的边界收益占比不超过 0.002%，同时带来可读性和迁移成本。
- 注册表复活条件为格式数超过 12、运行时注册需求、门面超过 600 行；当前均未满足。
- 本方案只新增内部上下文类型，不新增 `ICodecBackend` 注册表。

### 3.3 为什么 API 采用增量重载

- 现有 `TryDecodeInto`、`TryEncode` 已具备容量、stride、错误码和两段式契约。
- ADR-009 已否决 `ImageView` 替换：290 处调用点迁移，收益主要是参数整洁。
- 增加可选参数会造成二进制破坏；旧签名保留、新重载扩展可同时满足源码与二进制兼容。
- 新能力先在内部验证，再决定是否暴露公开选项，避免公开 API 反复变更。

### 3.4 为什么并行必须先做格式级探针

- GIF LZW、QOI 行程、PNG 滤波依赖、WebP 预测与回溯匹配都有顺序依赖。
- JPEG 熵解码串行时，IDCT/上采样并行收益受串行段占比限制。
- `Parallel.For` 的调度、任务、异常聚合和线程池行为会引入新的分配与失败语义。
- 因此先建立“格式 × 阶段”矩阵，测量可并行段占比和 Amdahl 上限，再选择单一试点。

### 3.5 为什么 native 压缩降为条件分支

- .NET 9 起 BCL 压缩底层已使用 zlib-ng，项目目标为 .NET 11。
- 当前已使用跨度入口降低封装开销，native 的残余收益需要重新测量。
- native 自动回退会使编码字节跨平台变化，与 NFR-06 冲突。
- CRC 硬件加速可以在 Core 内用 intrinsics 完成，无需先解除 NFR-08。

### 3.6 为什么 SIMD-512 不默认启用

- ADR-002 已在 Zen 4 实测密集乘加负载 512/256 为 0.68×。
- `IsSupported` 只说明指令集可用，不能说明该负载下净收益为正。
- 只在目标硬件满足复活条件时增加第四档；默认仍为标量、Vector128、Vector256。

### 3.7 为什么 HDR/ICC/动画独立立项

- 16 位/HDR 会改变像素布局、内核类型流和验收判据。
- ICC 需要 profile 资产、变换方向、舍入规则和独立 oracle。
- 动画需要帧时长、处置方式、混合模式、帧矩形和画布累积模型。
- 三项分别推翻当前范围承诺，合并进一次接口重写会扩大回归面。

### 3.8 反论与回应

| 反论 | 回应 |
|---|---|
| 分阶段会错过“一次性最优” | 当前没有证据证明大改收益；阶段化可保留回滚点，先消除最大不确定性 |
| 增量 API 会留下旧签名负担 | 旧签名是兼容资产；新签名可在实测稳定后再标记 obsolete，不能提前删除 |
| 保留单线程无法冲最快 | 正确；C-13 是产品与法务决策，技术方案不能单方解除 |
| native 与并行是未来能力，应先预留 | 只预留内部边界，不提前公开选项；未激活代码不得进入默认发布路径 |

## 4. 决策门

| 编号 | 决策 | 默认状态 | 通过证据 | 影响任务 |
|---|---|---|---|---|
| DG-01 | 是否解除 C-13 单线程 | 保持单线程 | 项目负责人裁决；C-08 法务意见；性能对比口径修订 | P 系列 |
| DG-02 | 是否重开 ImageView/注册表 | 不重开 | ADR-009 复活条件命中；AOT 实测；迁移成本清单 | A 系列仅增量重载 |
| DG-03 | 是否调整 1 亿像素上限 | 保持 | 安全评估、工作集预算、32/64 位宿主策略 | M-02、A-01 |
| DG-04 | 是否允许 native 压缩 | 不允许 | 许可、版本锁定、AOT 分发矩阵、确定性裁决 | N 系列 |
| DG-05 | 是否扩展 HDR/ICC/EXIF/动画 | 不扩展 | 产品范围裁决；每项独立 ADR 与 oracle | C 系列 |
| DG-06 | 是否启用 AVX-512 | 不启用 | 目标硬件实测乘加链 ≥1.10×；ADR-002 修订 | S 系列 |
| DG-07 | 零分配承诺与测量口径 | 维持现有预算 | 全线程分配基线；冷/热池；并行与回退路径测量 | M-01、P-06 |

决策记录必须写入 `docs/decisions/`，并同步 `requirements.md`、`perf-budgets.md`、`perf-thresholds.md`、`architecture.md` 与 README。

## 5. 目标架构

### 5.1 保留项

- 四层单向依赖：`ImgCs → Codecs.* → Core → Abstractions`。
- `ImageCodec` 静态类与枚举 switch。
- 各格式 `XxxCodec` 静态入口。
- 解码三段、编码三段、条带化、零拷贝直写、两段式编码。
- 现有 `ImageInfo` 源信息字段与 `ImageLimits` 静态常量。
- 现有 `BufferPool.Rent/Return` 所有权模型。

### 5.2 新增内部模块

| 模块 | 职责 | 激活条件 |
|---|---|---|
| `Core/Concurrency/PartitionScheduler` | 条带分区、度数限制、确定性合并、错误收集 | DG-01 |
| `Core/Compression/CompressionOperation` | consumed/written/status 结构化结果 | 立即可做，服务 BCL 封装 |
| `Core/Simd/SimdCaps` | 直接读取硬件支持，供测试与诊断 | 立即可做；不缓存 JIT 常量 |
| `Core/Memory/PoolOwnershipGuard` | DEBUG 下重复归还检测 | 立即可做，Release 零开销 |

### 5.3 条件模块

| 模块 | 职责 | 激活条件 |
|---|---|---|
| `Core/Compression/Native` | LibraryImport native 压缩适配 | DG-04 |
| `ImgCs.Metadata` | ICC/EXIF/XMP 解析 | DG-05 |
| `ImgCs.Animated` | 帧时间轴与合成 | DG-05 |
| 16 位内核扩展 | RGBA16/Gray16 数据通路 | DG-05 |

### 5.4 依赖规则

- Abstractions 不得引用 Core；像素字节宽度等计算放在 Abstractions。
- Core 只依赖 Abstractions，不依赖 Metadata/Animated。
- Codecs 只依赖 Core 与 Abstractions。
- Metadata/Animated 若建立，只能作为上层模块，由门面或独立包引用。
- 新程序集必须扩展现有架构测试，禁止隐式循环依赖。

## 6. API 设计（增量兼容）

> **已被 ADR-011 取代（2026-12-01）**：本节描述的 `DecodeLimits`、`DecodeContext`、旧签名保留与增量重载策略不再有效。现行 API 只保留带 `in DecodeOptions options = default` 的标准签名，兼容层与兼容测试已删除。本节保留为历史方案记录。

### 6.1 第一阶段公开 API

```csharp
public sealed class DecodeLimits
{
    public static DecodeLimits Default { get; }
    public int MaxEdge { get; init; }
    public long MaxPixels { get; init; }
    public long MaxInputBytes { get; init; }
    public bool IsValid(int width, int height);
}

public sealed class DecodeOptions
{
    public static DecodeOptions Default { get; }
    public DecodeLimits Limits { get; init; }
}

public static partial class ImageCodec
{
    // 旧签名原样保留
    bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error);
    bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination,
        int destinationStride, out ImageInfo info, out DecodeError error);

    // 新重载
    bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error,
        DecodeOptions options);
    bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination,
        int destinationStride, out ImageInfo info, out DecodeError error,
        DecodeOptions options);
}
```

约束：
- `DecodeLimits` 只能收紧 `ImageLimits`，不能放宽。
- `MaxInputBytes` 默认 `int.MaxValue`，因为 `ReadOnlySpan<byte>` 长度上限为 int。
- 所有容量计算使用 `checked` 或 `long`，分配前完成校验。
- 旧方法转发到 `DecodeOptions.Default`，行为不变。
- 第一阶段不新增 `Parallel`、`OutputFormat`、native 开关，避免公开未激活能力。

### 6.2 内部上下文

```csharp
internal readonly struct DecodeContext
{
    public readonly int MaxEdge;
    public readonly long MaxPixels;
    public readonly long MaxInputBytes;
    public static DecodeContext From(DecodeOptions? options);
}
```

使用普通 `readonly struct`，不引用 options 对象，不含 Span，便于并行委托传递。

### 6.3 条件 API

| 条件 | 预留设计 | 约束 |
|---|---|---|
| DG-01 通过 | `DecodeOptions.Parallel`、`EncodeOptions.Parallel` | 默认 Single；Auto 度数有上限；禁止无界嵌套 |
| DG-05 通过 | `TryDecodeIntoRgba16`、`TryDecodeIntoGray16` | 独立重载，明确 stride 单位与容量公式 |
| DG-05 通过 | `TryReadMetadata`、`TryDecodeFrameInto` | 返回视图生命周期绑定输入；帧信息含 duration/disposal/rect |
| DG-04 通过 | `CompressionBackend` 选项 | 编码默认 BCL；native 显式启用；不可用时显式失败 |

## 7. 关键内部设计

### 7.1 分配测量

- 单线程路径继续使用 `GC.GetAllocatedBytesForCurrentThread`。
- 并行路径使用 `GC.GetTotalAllocatedBytes(precise: true)`，在独立测试进程中测量，避免其他测试线程污染。
- 分别记录冷启动、池命中、回退路径、1/2/4/8 线程。
- 验收比较“本批全线程分配/次”，不只比较主线程。

### 7.2 并行调度（条件）

- 输入：高度、带宽、像素总数、`Parallelism`、可选取消令牌。
- 度数：Single=1；Auto=min(ProcessorCount, 固定上限)；Fixed 不得超过 ProcessorCount。
- 状态：每个 band 独立缓冲；共享上下文只读；错误按最小 band 序号选择，保证确定性。
- 失败：可恢复错误写错误槽，循环结束后返回 false；编程异常保持异常语义，不吞 AggregateException。
- 嵌套：内部禁止嵌套 Parallel.For；上层已并行时强制 Single。

### 7.3 压缩操作结果（内部）

```csharp
internal enum OperationStatus : byte { Done, NeedMoreInput, DestinationTooSmall, InvalidData }

internal readonly struct CompressionOperation
{
    public readonly int BytesConsumed;
    public readonly int BytesWritten;
    public readonly OperationStatus Status;
}
```

BCL 与未来 native 适配器都必须返回该结构，禁止用单一 `int` 表达全部状态。

### 7.4 SIMD 分派

- 直接读取 `Vector128/Vector256/Vector512.IsSupported` 与 `IsHardwareAccelerated`。
- 热循环外选择实现；循环内不读可变静态字段。
- 测试通过内部注入的档位委托验证目标路径确实执行。
- AVX-512 默认关闭，DG-06 通过后才增加第四档。

### 7.5 池所有权

- 保留 `byte[] Rent/Return`，不引入可复制的 IDisposable 包装。
- DEBUG 下记录租借/归还，重复归还立即失败。
- Release 下继续依靠单一 `finally` 归还，零额外分配。
- 所有新增租借点必须配对归还，并由压力测试覆盖异常路径。

## 8. 验证体系

### 8.1 测试分层

| 层 | 载体 | 证明内容 |
|---|---|---|
| 契约 | `FacadeContractTests` | 旧新重载行为一致、能力矩阵、两段式 |
| 边界 | `SanityTests`、新增 `DecodeLimitsTests` | 1 亿像素、边长、溢出、空输入 |
| 分配 | `DecodeAllocationTests`、新增并行分配测试 | 冷/热池、全线程分配 |
| 确定性 | `ParallelDeterminismTests` | 同图并行与串行逐字节一致 |
| 路径 | 新增调度/SIMD/后端选择测试 | 目标路径确实执行 |
| 鲁棒性 | `RobustnessTests`、corpus-mutate | 截断、畸形、超时、无界分配 |
| 架构 | `DependencyDirectionTests` | 无循环、无反向依赖 |
| AOT | `tools/aot-probe` | 发布产物功能与分配 |
| 性能 | `ab-verify.mjs`、bench matrix | 同批比值、噪声带、产物哈希 |

### 8.2 门禁反向验证

每个新门禁必须用已知坏输入证明会红：
- 将并行调度替换为串行，路径测试必须失败。
- 将 SIMD 目标档替换为标量，档位测试必须失败。
- 将 native 适配器替换为 BCL，后端选择测试必须失败。
- 将 limits 校验删除，边界测试必须失败。
- 将池归还重复一次，所有权测试必须失败。

### 8.3 标准验收命令

```bash
dotnet build -c Release
dotnet test -c Release --no-build
dotnet test tests/ImgCs.ArchitectureTests -c Release --no-build
bash tools/verify.sh --fast
bash tools/verify.sh
node tools/kernel-index.mjs --check
node tools/diagnostic-guard.mjs
node tools/ab-verify.mjs --calibrate
node ~/.zcode/scripts/eps-perf-check.mjs --project .
bash tools/name-scan.sh
```

性能任务按内核追加：

```bash
node tools/ab-verify.mjs --kernel <kernel> --baseline <ref> \
  --e2e <format> --e2e-key <key> --json
```

## 9. 实施阶段与退出条件

| 阶段 | 内容 | 退出条件 |
|---|---|---|
| P0 | 决策记录、API 基线、测量探针 | 七项决策门均有记录；探针产物可复现 |
| P1 | 安全与测量门禁 | 全线程分配、limits、池所有权、反向验证通过 |
| P2 | 内部低风险优化 | CRC/BCL/SIMD/池改动不回退，AOT 通过 |
| P3 | 增量公开 API | 旧二进制兼容，新重载契约测试通过 |
| P4 | 单格式并行试点 | DG-01/DG-07 通过；端到端收益过噪声带 |
| P5 | native 压缩 | DG-04 通过；确定性与分发矩阵通过 |
| P6 | SIMD-512 | DG-06 通过；目标硬件净收益达标 |
| P7 | HDR/ICC/动画 | DG-05 通过；每项独立里程碑验收 |
| P8 | 收尾 | 全量 verify、性能回归、文档同步 |

## 10. 回滚策略

- 每个阶段独立提交，可按 commit 回滚。
- 新公开 API 只增不减；回滚时保留旧路径，停用新重载。
- 并行/native/SIMD-512 均通过选项或内部开关控制，默认路径保持现状。
- 性能回退超过防回潮线时，先回滚最近一个内核提交，再复测。
- 任何 AOT 警告、分配回退、确定性失败均为硬阻塞，不进入下一阶段。

## 11. 完成定义

本方案完成须同时满足：
1. 任务清单中所有 `READY` 任务完成并通过验收。
2. `GATED` 任务已通过对应决策门并完成，或有书面未激活理由。
3. `bash tools/verify.sh` 全绿，AOT 步骤为 OK；环境跳过时单独登记，不冒充通过。
4. 现有防回潮线无连续两批越线。
5. 公开 API 基线、ADR 索引、需求、预算、阈值、README 同步完成。
