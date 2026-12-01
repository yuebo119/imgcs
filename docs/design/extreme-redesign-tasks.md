# imgcs 极致化实施任务清单

> 版本：v1.0（2026-12-01）
> 主方案：[extreme-redesign-plan.md](extreme-redesign-plan.md)
> 状态：`READY` 可立即执行；`GATED` 必须通过指定决策门；`DONE` 验收通过。
> 规模：S=1 至 2 文件，M=3 至 5 文件，L=跨模块或新分发形态。
> 完成唯一依据：任务验收命令通过，或文档任务完成定义逐条核对通过。

## 0. 统一验收命令

```bash
# 构建与测试
dotnet build -c Release
dotnet test -c Release --no-build
dotnet test tests/ImgCs.ArchitectureTests -c Release --no-build

# 项目门禁
bash tools/verify.sh --fast
bash tools/verify.sh
node tools/kernel-index.mjs --check
node tools/diagnostic-guard.mjs
node tools/ab-verify.mjs --calibrate
node ~/.zcode/scripts/eps-perf-check.mjs --project .
bash tools/name-scan.sh

# 性能任务
node tools/ab-verify.mjs --kernel <kernel> --baseline <ref> \
  --e2e <format> --e2e-key <key> --json
```

## P0：决策、基线与探针

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| D0-01 | DONE | 无 | S | `docs/decisions/ADR-010-extreme-target.md`、`architecture.md` | 写明目标函数、保留约束、取代原草案的哪些结论；ADR 索引同步 | `dotnet build -c Release`；人工核对 ADR 索引 |
| D0-02 | DONE | D0-01 | S | `src/*/PublicAPI.*.txt`、`tests/ImgCs.Tests/ApiCompatibilityTests.cs` | 固化现有公开 API 快照；旧签名禁止删除或改参 | PublicAPI 分析器 0 警告；兼容测试通过 |
| D0-03 | DONE | D0-01 | M | `docs/design/parallel-eligibility.md`、`bench/ImgCs.Benchmarks` | 建立格式×阶段可并行矩阵，标注依赖、屏障、共享状态、串行段 | 文档覆盖 9 格式；每格有证据或标 `[推断]` |
| D0-04 | DONE | D0-03 | M | `bench/ImgCs.Benchmarks` 新探针 | 测量候选并行段占比、Amdahl 上限、1/2/4/8 线程扩展；不接生产 | 探针输出可复现；`--selfcheck all` 通过 |
| D0-05 | DONE | D0-01 | M | `bench/ImgCs.Benchmarks`、`src/ImgCs.Core/ZlibCompressor.cs` | 在 .NET 11 BCL/zlib-ng 上重测 inflate/deflate 残余瓶颈与封装成本 | 同批 A/B 报告；产物哈希记录 |
| D0-06 | DONE | D0-01 | M | `bench/ImgCs.Benchmarks` 的 `simd-width` 探针 | 在可用硬件上测 512 位乘加与混合负载；无硬件则记录跳过原因 | 报告含 CPU、构建形态、比值、噪声带 |
| D0-07 | GATED DG-01 | D0-03、D0-04 | S | `docs/compliance.md`、法务意见 | 取得 C-08 书面意见；明确 C-13 解除后的专利、度量与取消口径 | 法务意见入库；项目负责人签署 |
| D0-08 | GATED DG-05 | D0-01 | S | `docs/requirements.md`、`docs/format-scope.md` | 裁决 HDR/ICC/EXIF/XMP/动画是否进入范围；每项独立里程碑 | 范围矩阵更新；未选项写明确理由 |

## P1：安全与测量门禁

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| M-01 | DONE | 无 | M | `tests/ImgCs.Tests/DecodeAllocationTests.cs`、新并行分配测试 | 增加进程总分配测量；覆盖冷启动、池命中、回退；并行测试隔离进程 | 现有分配基线不回退；新测试可被新增分配触发 |
| M-02 | DONE | 无 | S | `tests/ImgCs.Tests/SanityTests.cs`、`DecodeBoundaryTests.cs`、`CorePrimitiveTests.cs` | 锁定 1 亿像素、65535 边长、零尺寸、int/long 溢出、末行容量规则；`DecodeLimits` 专属测试随 A-01 实现 | 边界测试通过；删除校验后测试变红 |
| M-03 | DONE | 无 | M | `src/ImgCs.Core/Memory/BufferPool.cs`、`CorePrimitiveTests.cs` | DEBUG 下重复归还检测（含外来数组）；Release 零开销；覆盖异常路径与并发压力 | 重复归还 canary 失败；Release 分配不升 |
| M-04 | DONE | D0-02 | M | `tests/ImgCs.Tests/ApiCompatibilityTests.cs` | 验证旧签名仍可调用；新重载不产生歧义；命名参数兼容 | 兼容测试通过；ApiCompat/PublicAPI 0 警告 |
| M-05 | DONE | M-01、M-02、M-03 | M | 各门禁测试 | 为分配、limits、池、并行路径门禁加入 mutation canary | 每个 no-op/坏实现均能让对应测试失败 |
| M-06 | DONE | 无 | S | `bench/results/`、`bench/reports/` | 记录实施前同批性能与分配基线，锁定参照版本与产物哈希 | `ab-verify --calibrate` 通过；基线 JSON 入库 |

## P2：内部低风险优化

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| I-01 | DONE | M-06 | M | `src/ImgCs.Core/Crc32.cs`、`tests/ImgCs.Tests/CorePrimitiveTests.cs` | 现有 PCLMULQDQ 硬件折叠路径已满足；CRC32 内置指令为 CRC32C，多项式不匹配，未引入 | 四档/两路径输出一致；`crc-fold` 实测折叠 0.683 ms、表法 3.026 ms（4.43×），失配 0 |
| I-02 | DONE | D0-05 | M | `src/ImgCs.Core/ZlibCompressor.cs`、Png/Tiff 调用点 | 优化 BCL 封装与缓冲边界，保留不可压缩快路径；.NET 11 跨度编码实测慢 6.44× 且产物不同，未接入 | PNG/TIFF 对拍通过；分配不升；端到端 A/B |
| I-03 | DONE | 无 | S | `src/ImgCs.Core/Simd/SimdCaps.cs`、Kernels | 直接读取硬件支持；移除热循环中的可变静态分派；不增加 512 档 | 现有内核测试通过；AOT 0 警告 |
| I-04 | DONE | M-03 | S | `src/ImgCs.Core/Memory/BufferPool.cs` | 增加内部“请求长度/实际容量”辅助契约，审计所有调用方 | `grep` 调用点全核对；长度陷阱测试通过 |
| I-05 | DONE | 无 | S | `src/`、`tools/diagnostic-guard.mjs` | 审计新增代码无无条件 Stopwatch、无热路径字符串/闭包/装箱 | `node tools/diagnostic-guard.mjs` 通过 |
| I-06 | DONE | I-01、I-02、I-03 | S | `src/**/Kernels/*.cs`、`docs/kernel-registry.md` | 更新 kernel/falsified 登记，新证伪入 `perf-falsified-index.json` | `node tools/kernel-index.mjs --check` 通过 |
| I-07 | DONE | 无 | S | `src/ImgCs.Core/Compression/CompressionOperation.cs` | 引入 consumed/written/status 内部结果类型；先供 BCL 封装使用 | 单元测试覆盖 Done/NeedMoreInput/DestinationTooSmall/InvalidData |

## P3：增量公开 API

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| A-01 | DONE | M-02、D0-01 | M | `src/ImgCs.Abstractions/DecodeLimits.cs`、`DecodeLimitsTests.cs` | 新 limits 只能收紧 ImageLimits；校验负数、零、超硬上限 | `DecodeLimitsTests` 全绿；旧 ImageLimits 常量不变 |
| A-02 | DONE | A-01 | S | `src/ImgCs.Abstractions/DecodeOptions.cs`、测试 | 默认单例不可变；入口快照为 DecodeContext | 选项测试通过；默认路径分配不升 |
| A-03 | DONE | A-02 | M | `src/ImgCs/ImageCodec.cs`、9 个 Codec | 新增 TryReadInfo options 重载；旧签名转发；限界在门面统一校验，Codec 旧入口不变 | 9 格式读头测试通过；旧签名兼容 |
| A-04 | DONE | A-02 | M | `src/ImgCs/ImageCodec.cs`、9 个 Codec | 新增 TryDecodeInto options 重载；统一 limits 与容量校验；Codec 旧入口不变 | 9 格式解码通过；边界错误码正确 |
| A-05 | DONE | A-03、A-04 | S | `ImageCodec.cs`、`ApiCompatibilityTests.cs` | 旧方法转发到 Default；禁止改旧签名；Default 单例走快速路径 | 旧二进制调用测试通过 |
| A-06 | DONE | A-01 至 A-05 | S | `PublicAPI.Unshipped.txt`、README、architecture | 登记新公开类型/重载；文档说明旧签名保留 | PublicAPI 0 警告；名称扫描通过 |
| A-07 | DONE | A-03、A-04 | M | `DecodeOptionsFacadeTests.cs`、`ApiCompatibilityTests.cs` | 覆盖默认/严格 limits、输入超限、目标不足、旧新重载一致与命名参数 | 契约测试通过；坏 limits 能被拒绝 |

## P4：并行编解码（条件）

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| PAR-01 | GATED DG-01 | D0-07、D0-04 | M | `docs/decisions/ADR-PARALLEL.md` | 定义可并行格式/阶段、度数、屏障、错误与取消语义 | ADR 通过；requirements/budgets/thresholds 同步 |
| PAR-02 | GATED DG-01 | PAR-01 | L | `Core/Concurrency/PartitionScheduler.cs`、测试 | 实现 band 分区、独立状态、确定性错误选择、嵌套限制 | 并发路径测试证明多线程执行；串行结果一致 |
| PAR-03 | GATED DG-01 | PAR-02 | L | 试点格式 Codec | 选择一个矩阵中收益最高的格式接入；默认 Single | 对拍/鲁棒性/分配/AOT 通过；端到端收益过噪声带 |
| PAR-04 | GATED DG-01 | PAR-03 | L | 第二格式 Codec | 仅接入矩阵中独立段明确的格式 | 同上；小图不回退 |
| PAR-05 | GATED DG-01 | PAR-02 | M | 调度器、门面 | 取消、超时、部分写入、AggregateException 映射 | 错误路径测试通过；无不透明异常泄漏 |
| PAR-06 | GATED DG-07 | PAR-02 | M | 并行分配测试 | 全线程分配基线；1/2/4/8 线程冷/热池 | 分配不超预算；canary 能检出 worker 分配 |
| PAR-07 | GATED DG-01 | PAR-03、PAR-04 | M | bench matrix | 强弱扩展、吞吐、尾延迟、小图固定开销 | 两批同向；防回潮线不越线 |
| PAR-08 | GATED DG-01 | PAR-05、PAR-06、PAR-07 | S | 文档、选项默认值 | 默认路径保持 Single；记录适用格式与禁用条件 | 全量 verify 通过 |

## P5：native 压缩（条件）

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| CMP-01 | GATED DG-04 | D0-05 | M | `docs/decisions/ADR-NATIVE-COMPRESSION.md` | 裁决依赖许可、版本、确定性、回退与分发 | ADR 通过；NFR-08 同步 |
| CMP-02 | GATED DG-04 | I-07、CMP-01 | M | BCL 适配器 | 统一返回 CompressionOperation，保留现有快路径 | 对拍与分配不回退 |
| CMP-03 | GATED DG-04 | CMP-01 | L | `Core/Compression/Native` | LibraryImport 封装；禁 DirectPInvoke 破坏可选加载 | AOT 发布；缺库回退测试 |
| CMP-04 | GATED DG-04 | CMP-02、CMP-03 | M | Provider、选项 | 编码默认 BCL；native 显式启用；缺库显式失败或按 ADR 回退 | 确定性矩阵通过；后端选择 canary |
| CMP-05 | GATED DG-04 | CMP-03 | L | csproj、发布脚本 | win-x64/linux-arm64 等目标矩阵；许可与 NOTICE 同步 | 各 RID 发布产物可运行 |
| CMP-06 | GATED DG-04 | CMP-04 | M | bench | 段级与端到端 A/B；体积、质量、分配 | 两批同向；产物哈希记录 |
| CMP-07 | GATED DG-04 | CMP-05、CMP-06 | S | 文档、默认值 | 记录启用条件与回滚开关 | 全量 verify 通过 |

## P6：SIMD-512（条件）

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| SIMD-01 | GATED DG-06 | D0-06 | S | `docs/decisions/ADR-002-simd-tier.md` | 只在目标硬件满足复活条件时修订 ADR | 实测乘加链 ≥1.10× |
| SIMD-02 | GATED DG-06 | SIMD-01 | M | `Core/Simd/SimdCaps.cs` | 增加第四档；直接检测；热循环外分派 | 档位路径测试通过 |
| SIMD-03 | GATED DG-06 | SIMD-02 | L | 目标 Kernels | 只改实测有收益的内核，保留 256/128/标量 | 各档输出逐字节一致 |
| SIMD-04 | GATED DG-06 | SIMD-03 | M | SIMD 一致性测试 | 本架构支持档全测；不支持档记录跳过原因 | 标量金标准通过；canary 能检出假分派 |
| SIMD-05 | GATED DG-06 | SIMD-03、SIMD-04 | M | bench | 目标硬件 A/B、降频、混合负载 | 两批同向；非目标硬件默认不启用 |

## P7：能力扩展（条件，逐项独立立项）

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| HDR-01 | GATED DG-05 | D0-08 | M | HDR ADR、API 基线 | 定义 RGBA16/Gray16、stride、容量、支持矩阵 | ADR 通过；PublicAPI 计划 |
| HDR-02 | GATED DG-05 | HDR-01 | L | Abstractions、PixelOps、目标 Codecs | 实现 16 位数据通路；保持 RGBA8 旧路径 | 无损格式逐字节；有损按精度 |
| HDR-03 | GATED DG-05 | HDR-02 | M | HDR 测试 | 阶梯值、随机样本、stride、alpha、端序、能力矩阵 | 精确样本通过；JPEG 不做无损断言 |
| ICC-01 | GATED DG-05 | D0-08 | M | ICC ADR、profile 登记 | 定义 profile 来源、许可、方向、舍入、rendering intent | 资产哈希与许可入库 |
| ICC-02 | GATED DG-05 | ICC-01 | L | Metadata/色彩模块 | 实现受限 ICC 变换；Core 不反向依赖 Metadata | 架构测试通过；AOT 0 警告 |
| ICC-03 | GATED DG-05 | ICC-02 | M | ICC 测试 | 固定 profile 与独立预期像素 | 对拍通过；坏 profile 明确失败 |
| META-01 | GATED DG-05 | D0-08 | M | Metadata 模块 | EXIF/XMP 原始块透传与字段解析分层 | 原始块哈希、字段解析、畸形输入测试 |
| ANIM-01 | GATED DG-05 | D0-08 | M | Animated ADR、帧 API | 定义帧时长、disposal、blend、rect、画布累积 | ADR 通过；能力矩阵更新 |
| ANIM-02 | GATED DG-05 | ANIM-01 | L | Animated 合成器、目标 Codecs | 实现逐帧解码与确定性合成 | 逐帧画布哈希一致 |
| ANIM-03 | GATED DG-05 | ANIM-02 | M | 动画测试 | 帧数、顺序、时长、透明索引、disposal、首帧兼容 | 独立 oracle 通过 |

## P8：收尾验证

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| V-01 | DONE | 所有已激活任务 | S | 全仓 | 运行全量构建、测试、架构、名称、内核、诊断门禁 | `bash tools/verify.sh --fast` 全绿 |
| V-02 | DONE | V-01 | M | `tools/aot-probe` | 运行 AOT 发布与 9 格式探针；环境跳过须登记 | `bash tools/verify.sh` AOT=OK |
| V-03 | DONE | M-06、所有性能任务 | M | `bench/results`、`perf-budgets.md` | 性能回归、分配回归、产物哈希；更新阈值仅在有证据时 | 两批 31 键矩阵入库；产物哈希与分配一致；EPSL 对账通过；WebP 定向 A/B 超时停止并登记 |
| V-04 | DONE | V-01、V-02 | S | docs、README、ADR 索引 | 需求、架构、范围、预算、阈值、API、任务状态同步；本轮无已证实性能收益，预算与阈值不改 | 名称扫描通过；人工三方核对 |
| V-05 | DONE | V-01 至 V-04 | S | release notes | 按项目格式写使用者可见变化、兼容说明、已知限制 | 发布评审通过 |

## 执行批次建议

### 批次 1：立即执行（不解除任何约束）

`D0-01 → D0-02 → D0-03 → D0-04 → D0-05 → D0-06 → M-01 → M-02 → M-03 → M-04 → M-05 → M-06`

产出：目标 ADR、API 基线、并行矩阵、压缩/SIMD 探针、分配与安全门禁。

### 批次 2：低风险内部优化

`I-01 → I-02 → I-03 → I-04 → I-05 → I-06 → I-07`

产出：CRC/BCL/SIMD/池内部优化，公开 API 不变。

### 批次 3：增量 API

`A-01 → A-02 → A-03 → A-04 → A-05 → A-06 → A-07`

产出：`DecodeLimits`、`DecodeOptions`、两个新重载，旧二进制兼容。

### 批次 4：条件分支

- DG-01/DG-07 通过：执行 P4。
- DG-04 通过：执行 P5。
- DG-06 通过：执行 P6。
- DG-05 通过：按 HDR、ICC、META、ANIM 分独立里程碑执行 P7。

### 批次 5：收尾

执行 P8，形成最终验收报告。

## 风险登记

| 风险 | 触发任务 | 缓解 | 回滚 |
|---|---|---|---|
| 并行收益被串行段限制 | P4 | 先测 Amdahl 上限；只试点高收益格式 | 默认 Single，移除分派 |
| 并行分配测量漏计 worker | P4 | 进程总分配 + 隔离测试进程 | 回滚并行入口 |
| native 破坏确定性/分发 | P5 | 编码默认 BCL；显式启用；版本锁定 | 关闭 native 选项 |
| 新 API 造成二进制破坏 | P3 | 旧签名保留；兼容测试；PublicAPI | 停用新重载 |
| limits 放宽导致工作集失控 | P3 | 只能收紧；checked/long；分配前校验 | 恢复 ImageLimits 默认 |
| SIMD-512 在目标外硬件降频 | P6 | 默认关闭；按硬件启用 | 回到 256 档 |
| HDR/ICC/动画范围失控 | P7 | 每项独立 ADR、oracle、里程碑 | 不激活对应模块 |
