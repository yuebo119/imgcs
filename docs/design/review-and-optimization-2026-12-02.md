# 架构与代码评审 + 极致优化方案

> 日期：2026-12-02
> 评审对象：`feat/extreme-redesign` 分支，HEAD `c959f64`
> 方法：serena 符号定位 + 源码直接取证。覆盖门面 11 个分部文件、Abstractions 全部契约、Core 全部 20 个文件、Primitives 与 Imaging 的 API 面、11 个 codec 的入口与代表性实现、测试组织与 6 个门禁脚本、构建配置与 4 份架构文档。
> 未覆盖：33,380 行 src 的逐行通读（抽样率约 35%）、bench 工程内部实现、`docs/decisions/` 全部 ADR 正文。未直接读到的判断标 [推断]。
> 本文是评审结论与优化方案的单一载体；实施进度登记到 `.ai/state.md`，不在此文更新。

---

## 1. 结论摘要

**总评 8.4 / 10**。工程纪律远高于同规模 C# 库：分层由测试机械强制，公开 API 由分析器锁定，每个性能取舍有实测编号与复活条件。主要缺口不在架构选择，在交付形态、资源所有权、契约一致性三处。

| 序 | 发现 | 级别 | 位置 |
|---|---|---|---|
| 1 | `PlatformTarget=x64` 全局生效，与 NFR-06「x64 与 ARM64 一致」直接矛盾，ARM64 产物无法加载 | **P0** | `Directory.Build.props:19` |
| 2 | `TryDecodeStream` 在读取失败路径泄漏池缓冲（6 条 return 路径未归还） | **P1** | `src/ImgCs/ImageCodec.Stream.cs:39`、`:51` |
| 3 | `src/` 下 15 个项目默认可打包，内部实现会作为 15 个 nupkg 发布 | P1 | 各 `*.csproj` |
| 4 | `ImageLimits` 在 state.md 声称已抽出，代码中不存在；编码路径借用 `DecodeOptions.Default` 做尺寸校验（22 处引用） | P2 | `src/ImgCs.Core/EncodeRequest.cs:20` |
| 5 | `PooledBuffer` 在 architecture.md §5 声称存在，代码中不存在 | P2 | `docs/architecture.md:90` |
| 6 | `Diagnostics.Timing` 是普通静态可变字段，与 V3 测试要拦的「非 ThreadStatic 可变静态状态」同类 | P2 | `src/ImgCs.Core/Diagnostics.cs:20` |
| 7 | 编码选项非法值有四种处理策略并存（抛异常 / 错误码 / clamp / 静默忽略） | P2 | 见 §6.3 |

前三条是可机械验证的事实（属性继承链、grep、csproj 读取），第 7 条是对照 5 个选项类型与 3 个编码器校验位置得出。

---

## 2. 事实基线

| 项 | 值 | 来源 |
|---|---|---|
| 源码规模 | 265 文件 / 33,380 行，最大项目 Webp 7,439 行 | `find` 统计 |
| 测试规模 | 115 文件 / 14,482 行，856 项 | `.ai/state.md` |
| 目标框架 | `net11.0`，`LangVersion=latest`，`Nullable=enable` | `Directory.Build.props` |
| AOT | `IsAotCompatible=true`，RID 发布自动 `PublishAot`，三个分析器全开 | `src/Directory.Build.props` |
| 警告策略 | `TreatWarningsAsErrors=true`，`AnalysisLevel=latest` | `Directory.Build.props` |
| 公开 API 锁定 | `PublicApiAnalyzers 5.6.0` + Shipped/Unshipped 文件 | `Directory.Packages.props` |
| 门禁 | `verify.sh` 14 步（构建/测试/架构/AOT/EPSL/bench/名称/内核/诊断/API/能力矩阵/文件规模/命名/架构不变量） | `tools/verify.sh` |
| 依赖方向 | `DependencyDirectionTests` 7 条 + `arch-invariants.mjs` 4 条 | `tests/ImgCs.ArchitectureTests/` |
| 运行时依赖 | 产品代码零 NuGet 运行时依赖（NFR-08） | 各 csproj |

这套基线成熟度高于多数商业库。评审重点因此放在「已建立纪律之后还剩什么」。

---

## 3. 十维评审

评分为评审判断，非测量值。每维给出主要证据与扣分理由。

### 3.1 可维护性 9/10

七类职责有文档定义与文件规模门禁（400 行，基线只许收敛）。内核文件头 `// kernel: jpeg.fdct` 加 `// falsified: BL-21 BL-32`，把「这条路试过没有」从翻台账变成读代码；`tools/kernel-index.mjs --check` 让登记表与源码不可能脱钩。

扣分在文档漂移两处（`PooledBuffer`、`ImageLimits`）。按项目自己的准则「三方一致，grep 旧事实值零残留」，这两处属门禁缺口：文档中的类型名没有存在性校验。第二处是门面 10 个 `TryEncodeXxx` 方法体完全同构（`src/ImgCs/ImageCodec.Encode.cs:17-102`），每新增格式改两处（门面加能力表）。

### 3.2 健壮性 8/10

可恢复失败一律 `Try` 加错误码，编程错误抛异常，边界在 `DecodeRequest.TryPrepare`、`SourceGuard`、`DestinationGuard` 三处收敛。畸形输入有独立测试目录与 30 分钟 × 9 格式模糊测试记录。`ParallelDeterminismTests` 用 8 线程验证产物逐字节等于串行，直接针对 `[ThreadStatic]` 与池的最危险失败模式。

扣分是确凿的池泄漏：

```csharp
// src/ImgCs/ImageCodec.Stream.cs:39
if (!TryReadAll(source, options, out var buffer, out var length, out error)) return false;
try { return TryDecode(...); }
finally { if (buffer.Length > 0) BufferPool.Return(buffer); }
```

`TryReadAll` 在 `Rent` 之后有 6 条 `return false` 路径（流提前结束、扩容超限、累计超限、空流、`IOException`、`NotSupportedException`），`buffer` 已通过 `out` 赋值但调用方在 `try` 之前返回。每次失败泄漏 80 KB 起，`BufferPool.OutstandingRentals` 单调上升。`StreamIoTests.cs:59/67/81` 覆盖了这些分支的返回值，没有断言池计数，所以门禁测不出。

次要项：`ComponentPlane.Dispose` 非幂等（`src/ImgCs.Codecs.Jpeg/ComponentPlane.cs:40`），重复调用会把同一数组两次送入池。当前只有 `finally` 一处调用，风险低，但 `IDisposable` 契约要求幂等，且项目历史上踩过双重归还导致像素漂移的坑。

### 3.3 可读性 9/10

命名遵守领域语言：`PixelDestination`、`OutputDomain`、`DecodeCapability`、`RowStart/RowEnd` 无需注释即可理解。注释写「为什么」且带实测数字，例如 `QoiCodec.WritePixel` 上方记录三次尝试的耗时对比，`BufferPool.TierOwned` 上方记录旧记账缺陷导致的 5.45 MB/轮重分配。

扣分局部：`CodecCapabilityTable.cs` 末行 `public static ReadOnlySpan<CodecEntry> Entries => Table;}` 缺换行；`QoiCodec.EncodeCore` 里 `System.Runtime.CompilerServices.Unsafe.Add` 全限定名重复十余次，可读性低于文件其余部分。

### 3.4 可扩展性 8/10

扩展点 7 步清单（`docs/architecture.md` §13），缺任一步视为未完成。能力表是单一事实源，`capability-matrix.mjs --check` 保证文档矩阵与代码表一致，`CapabilityTableTests` 保证表与门面行为一致。

扣分在两点。`CodecEntry.MaxSourceBits` 与 `CodecCapabilityTable.MaxSourceBits(ImageFormat)` 全仓无消费者，是死字段，且 `MaxSourceBits=16` 的声明与 ADR-022「16 位源请求 16 位布局显式拒绝」的现行行为没有对应关系。`DecodeCapability.Depth16` 是保留位，无格式声明，与上一条叠加后能力模型里存在两个「看起来支持、实际不用」的槽位。

### 3.5 灵活性 7/10

`DecodeOptions` 的「约束类必须生效 / 形态类不适用时忽略」二分（§8.2）是清晰的契约。`ScaleDenom` 只对 JPEG 生效且 init 校验 1/2/4/8。

扣分集中在编码选项的非法值策略不一致：

| 选项 | 非法值行为 | 位置 |
|---|---|---|
| `DecodeOptions.MaxEdge` | init 抛 `ArgumentOutOfRangeException` | `DecodeOptions.cs:58` |
| `JpegEncodeOptions.Quality` | encoder 内返回 `EncodeError.UnsupportedFeature` | `JpegEncoder.cs:57` |
| `WebpLossyEncodeOptions.Quality` | `Math.Clamp(quality, 0, 100)` 静默修正 | `Vp8Encoder.cs:271` |
| `PngEncodeOptions.PaletteColors` | 越界值静默忽略，退化到 Auto 路径 | `PngEncoder.cs:281` |
| `TiffEncodeOptions.TileWidth` | encoder 内返回 `EncodeError.InvalidArgument` | `TiffCodec.cs:347` |

同一类错误四种反馈，调用方无法从契约推断行为。

### 3.6 简洁性 8/10

没有 DI 容器、Service Locator、`IEnumerable` 管道、为将来预留的抽象。`EmptyEncodeConfig` 用空结构体承担「无选项」语义，比 `Nullable<T>` 或空接口直接。`DecodeResult` 用两个引用字段的联合承载 byte/float 两域，零装箱。

扣分是两处可以更直接。`EncodeOptions` 用 `int?`/`bool?` 表示未设置（`JpegEncodeOptions._quality`、`GifEncodeOptions._transparency`、`TgaEncodeOptions._useRle`），`DecodeOptions` 用 0 哨兵，两套风格并存，且 `Nullable<int>` 在 struct 里占 8 字节。`FormatDetector` 的 12 个魔数用 `byte[]` 静态字段加 `SequenceEqual`（`FormatDetector.cs:28-39`），改成 `static ReadOnlySpan<byte>` 属性可让常量进只读数据段。

### 3.7 合理性 9/10

项目最强的一维。每个反直觉选择都有实测依据与复活条件：Core 里的 JPEG 类型是「已知妥协」且附 BL-42 的 A/B 数据；Imaging 双形态保留附 BL-138 的证伪数据；AVX-512 关闭附 Zen4 双泵实测；`TryEncodeWebpLossy` 存在但体积未达标，D-07 记录出口判据。

对「为什么不这样做」的记录密度超过对「这样做了」的记录密度，这是健康的。

### 3.8 兼容性 8/10

net11 加 AOT 加 `InvariantGlobalization` 的组合对容器部署友好。SIMD 走 `Vector128/256` 通用 API 为主，x86 专用路径有 `SimdCaps` 守卫（`ColorConvert.cs:28-31` 是标准形态：`Avx2 → Sse41 → Vector256 → Vector128` 四级回退），ARM64 会落到通用路径。抽查 JPEG 色彩转换与 WebP 预测器，守卫层级正确。

扣分在构建配置。`PlatformTarget=x64` 让所有产品程序集标记为 AMD64，ARM64 原生进程无法加载，`dotnet publish -r linux-arm64` 会因 RID 架构冲突失败。这与 NFR-06 的跨平台确定性承诺直接矛盾，也解释了「ARM64 无验证环境」为何一直悬着：即使有环境，产物也加载不了。另一项是无异步 API，`TryDecodeStream` 同步阻塞 `Stream.Read`，ADR-019 已裁决不做真流式，可只加 `TryDecodeStreamAsync` 包装。

### 3.9 可复用性 9/10

`ImgCs.Imaging` 只依赖 Primitives 加 Abstractions，不连带编解码代码，由 `DependencyDirectionTests.Imaging_ReferencesPrimitivesAndAbstractionsOnly` 机械强制。`ImgCs.Primitives` 全 internal 加 IVT，消费者不会误用半成品原语。`ImageOps` 的 17 项滤镜与 8 项几何操作覆盖常见图像处理需求。

扣分：`ImgCs.Abstractions` 与 `ImgCs` 使用同一个根命名空间 `ImgCs`。程序集分离了，但 `using ImgCs;` 同时引入契约与门面，消费者无法只引契约。若将来单独发包给插件作者，命名空间应改为 `ImgCs.Abstractions`。这是发布前唯一低成本窗口。

### 3.10 可测试性 8/10

静态门面直接可测（无需容器），internal 加 IVT 让测试触达 codec 内部，`Conformance` 用枚举驱动 13 格式往返（新增格式漏接入必红），`Capability` 按能力域组织，`Robustness` 独立于功能测试。`ParallelDeterminismTests` 测的是「产物是否逐字节等于串行」，不是「有没有抛异常」。

扣分三点。门面直接依赖具体 codec 静态类，无端口抽象，无法在门面层注入故障，测试只能构造畸形输入走真实 codec，这是 AOT-first 的必然代价，不该改，但应在文档中明确测试策略。`Diagnostics.Timing` 静态字段在 xUnit 并行下是测试间干扰源。架构测试的 `Primitives_IsInternalOnly` / `Core_IsInternalOnly` 用正则扫源码（`DependencyDirectionTests.cs:44`），注释或字符串里的 `public class` 会误报，项目已引用 `Microsoft.CodeAnalysis`，可改用语法树。

---

## 4. DDD / Clean Architecture 适用性

判断：这个项目不适合套用 DDD 战术模式。没有聚合根、领域事件、仓储、上下文映射的业务语义，强行引入只增加层数与分配。可映射的是战略设计与依赖规则。

| 原则 | 项目现状 | 判断 |
|---|---|---|
| 限界上下文 | 11 个 `ImgCs.Codecs.*` 项目，同层零引用，共享下沉 Core | 成立，由 csproj 强制 |
| 共享内核 | `Primitives` 加 `Core` | 成立，Core 有扩权倾向 |
| 防腐层 | `Abstractions` 只含数据契约，无行为 | 成立 |
| 依赖倒置 | 未使用，门面静态 switch 直接依赖具体 codec | 有意放弃，有 ADR-007/009/022 裁决 |
| 端口与适配器 | 无端口接口 | 同上 |
| 值对象优先 | `DecodeRequest`/`PixelSource`/`ImageInfo`/`DecodeOptions` 全是 `readonly struct` 或 `readonly ref struct` | 成立，实现彻底 |
| 领域语言 | `ImageInfo`/`PixelFormat`/`DecodeError` 清晰；`Truncated` 与 `Incomplete` 边界模糊 | 一处语言瑕疵 |
| 单一事实源 | 能力表、内核编号、证伪索引、公开 API 都有单一事实源 | 成立，项目最强项 |

对依赖倒置的放弃判断为正确。Clean Architecture 的端口价值在「替换实现」与「隔离测试」，代价是一次虚调用与一个接口类型。本项目 AOT-first 要求热路径无接口分派（架构原则 6），codec 不是可替换策略而是格式规范实现，测试通过真实输入而非替身。需要补的是文档层面的显式裁决：目前没有一节说明「为什么不用端口」，只有原则 6 间接提到 AOT。建议在 `docs/architecture.md` 新增「被放弃的 Clean 架构要素」，把无端口、无 DI、无领域事件三条与理由、复活条件写清，否则后来者会反复提出同一建议。

Core 的扩权是真实风险。`docs/architecture.md` §2.1 自己承认 `JpegHuffmanTable`（281 行）与 `EntropyBitReader`（223 行）是「已知妥协」，原因是 JIT 不跨程序集内联（BL-42），这条实测接受。但准入标准只有一句「按语义判断，不按引用计数判断」，属纯文档约定。建议机械化：Core 新增类型必须在至少 2 个 Codec 中使用，或附 ADR 编号，可由 `arch-invariants.mjs` 扫描引用程序集数。

---

## 5. C# / .NET 11 特性清单

### 5.1 已用且用得好

| 特性 | 用量 | 评价 |
|---|---|---|
| `ref struct` / `readonly ref struct` | 12 / 6 处 | 请求与结果全部栈上，零堆分配 |
| `Span<T>` / `MemoryMarshal` / `Unsafe` | 714 / 13 / 171 处 | 直写目标缓冲，`ReadUnaligned` 消除边界检查（CRC32 1.43× 的来源） |
| `Vector128/256` 加 `SimdCaps` | 全库 | 四级回退链，x86 专用路径有守卫 |
| `stackalloc` | 54 处 | 均在独立小方法内，避免动态栈帧 |
| `ZLibDecoder`（.NET 11 跨度 API） | 4 处 | PNG/TIFF 零拷贝 inflate，实测 1.10 到 1.23× |
| 集合表达式 | 多处 | 能力表、魔数、空数组初始化 |
| `BinaryPrimitives` | 110 处 | 字节序显式 |
| `AggressiveInlining` | 50 处 | 只在实测有效点加 |
| xUnit v3 加 Microsoft.Testing.Platform | 全测试 | `global.json` 的 `test.runner` 配置正确 |

### 5.2 未用但适用

| 特性 | 适用点 | 收益 | 风险 |
|---|---|---|---|
| `[Experimental("IMGCS0001")]` | `TryEncodeWebpLossy`（D-07 spike 产物） | 编译期阻止误用 | 无 |
| `System.Threading.Lock` | `Resampler.GetTable` 的 `lock`（`Resampler.cs:234`） | 比 monitor 快，语义清晰 | 无 |
| `static ReadOnlySpan<byte>` 属性 | `FormatDetector` 的 12 个魔数 | 常量进只读数据段 | 无 |
| `field` 关键字（C# 14） | `DecodeOptions`/`EncodeOptions` 的 init 校验 | 少一层私有字段声明 | 需确认 `readonly struct` 加 `init` 的组合行为 |
| `OverloadResolutionPriority` | 若保留 `TryEncodeFloat` 重载 | 缓解 `default` 歧义 | 治标，改名更彻底 |

### 5.3 已评估或明确不适用

- `FrozenDictionary`：能力表用数组索引，比字典快；Resampler 缓存可变写入，不适用。
- `SearchValues<byte>`：魔数匹配是前缀比较，不是字符集搜索。
- `TensorPrimitives`：手写 SIMD 已按布局特化，泛型 API 有 BL-138 同族风险。
- `LibraryImport` / `UnsafeAccessor`：无 P/Invoke，无私有成员反射。
- `TimeProvider`：诊断要求零开销门控，间接调用会破坏契约。
- `InlineArray`、`params ReadOnlySpan<T>`、`allows ref struct`：无对应场景。
- `ZLibEncoder`：已实测慢 6.44× 且产物不同，否决有据。

### 5.4 第三方边界

`Crc32` 自实现 244 行（PCLMULQDQ 折叠加 16 表回退），.NET 有 `System.IO.Hashing.Crc32`（官方包，同样走硬件加速）。自实现的理由是 NFR-08 禁第三方运行时包加净室，但 NFR-08 是否覆盖 Microsoft 官方包需确认。若覆盖，保留自实现；若不覆盖，建议做一次同批 A/B，因为 244 行加 16 KB 表的维护成本不低。

---

## 6. 缺陷清单

### 6.1 P0

**6.1.1 `PlatformTarget=x64` 与 NFR-06 矛盾**

- 位置：`Directory.Build.props:19`，`src/` 下 15 个项目全部继承
- 事实：PE 头标记 AMD64 的程序集无法被 ARM64 原生进程加载；`dotnet publish -r linux-arm64` 因 RID 架构冲突失败
- 需求：`docs/requirements.md` NFR-06「x64 与 ARM64 一致」
- 动作：根 props 删除该行；`bench/Directory.Build.props` 与 `tools/Directory.Build.props` 各自补 `<PlatformTarget>x64</PlatformTarget>`；`src/` 与 `tests/` 保持默认 AnyCPU
- 验收：`dotnet publish src/ImgCs/ImgCs.csproj -r linux-arm64 -c Release` 成功；`verify.sh` 新增该命令作为第 15 步

### 6.2 P1

**6.2.1 `TryDecodeStream` 池泄漏**

- 位置：`src/ImgCs/ImageCodec.Stream.cs:39`，`TryReadAll` 在 `:51` 起
- 判据：`Rent` 后 6 条失败路径直接返回，调用方 `finally` 覆盖不到
- 动作：

```csharp
var buffer = Array.Empty<byte>();
try
{
    if (!TryReadAll(source, options, out buffer, out var length, out error)) return false;
    return TryDecode(buffer.AsSpan(0, length), out pixels, out info, out error, options);
}
finally
{
    if (buffer.Length > 0) BufferPool.Return(buffer);
}
```

- 验收：新增测试，失败调用前后 `BufferPool.OutstandingRentals` 相等

**6.2.2 包面暴露内部程序集**

- 位置：`src/` 下全部 csproj，`IsPackable` 默认 true
- 事实：`dotnet pack` 产出 15 个 nupkg，其中 11 个 Codecs 加 Core、Primitives 是内部实现
- 动作：`src/Directory.Build.props` 加默认 `<IsPackable>false</IsPackable>`；`ImgCs`、`ImgCs.Abstractions`、`ImgCs.Imaging` 各自设 true 并补 `PackageId`、`Description`、`RepositoryUrl`、`PackageReadmeFile`、`GenerateDocumentationFile`、`EmbedUntrackedSources`、`ContinuousIntegrationBuild`
- 验收：`dotnet pack -c Release` 产物恰好 3 个 nupkg，加门禁比对白名单

### 6.3 P2

| 编号 | 问题 | 位置 | 动作 |
|---|---|---|---|
| 6.3.1 | `ImageLimits` 不存在，编码路径借用 `DecodeOptions.Default` | `EncodeRequest.cs:20` 加 22 处 codec | 抽出 `ImageLimits`（public，放 Abstractions），Core 与 Imaging 共用 |
| 6.3.2 | `PooledBuffer` 文档承诺未实现 | `docs/architecture.md:90` | 实现 `ref struct PooledBuffer`（见 §7.2），或改文档为实际 API |
| 6.3.3 | `Diagnostics.Timing` 静态可变 | `Diagnostics.cs:20` | 改 `[ThreadStatic]`，跑 `--kernel` 探针确认无回归 |
| 6.3.4 | 编码选项非法值四策略 | 见 §3.5 | 统一为「结构性非法 init 抛，环境性失败返回错误码」，例外写文档 |
| 6.3.5 | `MaxSourceBits` 死字段 | `CodecCapabilityTable.cs:76` | 删除，或接入 16 位拒绝判据 |
| 6.3.6 | 命名空间与程序集不匹配 | `ImgCs.Abstractions` | 发布前改为 `ImgCs.Abstractions` |
| 6.3.7 | `TryEncodeFloat` 按 options 类型分派 | `ImageCodec.Float.cs:62` | 改 `TryEncodeFloatTiff` / `TryEncodeFloatExr` |
| 6.3.8 | `TryEnumerateFrames` 用 `ICollection<T>` 输出 | `ImageCodec.Animation.cs:18` | 改 `Span<AnimationFrame>` 加 `out int frameCount` |
| 6.3.9 | `ImageOps` 只有 Span 版 | `ImageOps.cs` | 加 `byte[]` 重载，或明确只提供 Span API |
| 6.3.10 | `EncodeError` 缺值 1 | `EncodeError.cs:10` | 未发布前重排，或注释保留理由 |
| 6.3.11 | `Truncated` 与 `Incomplete` 语义重叠 | `DecodeError.cs` | 写判定表，codec 内统一 |
| 6.3.12 | `TryDecodeFloat` 硬编码 `error = None` | `ImageCodec.Float.cs:34` | 改 `error = result.Error` |

### 6.4 P3

| 编号 | 问题 | 位置 |
|---|---|---|
| 6.4.1 | `ConvertAllocate` 忽略 `ConvertLayout` 返回值 | `FacadePost.cs:80` |
| 6.4.2 | `ApplyOrientation` 整图二次分配不走池 | `FacadePost.cs:100` |
| 6.4.3 | 16 位拒绝在整图分配之后 | `ImageCodec.cs:54`、`:87` |
| 6.4.4 | `ComponentPlane.Dispose` 非幂等 | `ComponentPlane.cs:40` |
| 6.4.5 | 架构测试用正则扫源码 | `DependencyDirectionTests.cs:44` |
| 6.4.6 | `CodecCapabilityTable` 末行缺换行 | `CodecCapabilityTable.cs:158` |
| 6.4.7 | `FormatDetector` 用 `byte[]` 静态字段 | `FormatDetector.cs:28` |
| 6.4.8 | `ImageOps.MaxPixelCount` 与 `DecodeOptions` 重复定义 | `ImageOps.cs:13` |
| 6.4.9 | `TryReadPageCount` 不接受 `DecodeOptions` | `ImageCodec.Pages.cs:14` |
| 6.4.10 | `InvariantGlobalization` 对类库无作用 | `Directory.Build.props:15` |
| 6.4.11 | `NoWarn=NU1701` 全局压制 | `Directory.Build.props:20` |

---

## 7. 极致优化方案

### 7.0 极致的定义

对这个项目，极致不等于更多抽象、更少行数、更高 SIMD 宽度。它等于三件事：

| 判据 | 含义 | 当前状态 |
|---|---|---|
| 约束边界内零妥协 | NFR-01 到 NFR-08 每条都有能真的失败的机械载体 | 6/8 有载体，NFR-06 被构建配置直接违反 |
| 消费者零成本 | 引用即用，AOT 安全，裁剪安全，跨平台，包面最小 | 跨平台与包面两项不成立 |
| 内部无隐性契约 | 资源、状态、错误都有类型承载，不靠注释提醒 | 池配对靠人工，诊断状态靠约定 |

性能已不是主要矛盾。项目经一百二十余轮实测，慢键全部有书面下界与证伪记录，剩余差距在算法层且已证伪（JPEG 熵符号生成 0.6 周期/迭代、WebP-lossy 每系数固定成本）。继续抠微形态的边际收益接近零。真正的空间在交付形态、资源类型化、契约收敛、验证升级四处。

### 7.1 主线 A：交付形态

**A1 修 `PlatformTarget`**（见 §6.1.1）。

**A2 包边界**。发布三个包：`ImgCs`（门面加全部 codec）、`ImgCs.Abstractions`（契约）、`ImgCs.Imaging`（图像处理）。不发布 Core、Primitives、11 个 Codecs。

不建议按格式拆包（`ImgCs.Codecs.Png` 单独发布）。门面的静态 switch 引用全部 codec，裁剪器无法去掉未用格式，拆包不减小 AOT 产物，只增加版本管理成本。复活条件是「单包 AOT 产物超过消费者可接受阈值」。

**A3 公开 API 文档强制**。`GenerateDocumentationFile=true` 后，`TreatWarningsAsErrors` 让 CS1591 变构建失败，补齐报出的成员。这批文档成为 IDE 提示与包内 XML 的来源。

**A4 清理无效配置**。移除 `InvariantGlobalization`（应用级属性，对类库无作用）与 `NoWarn=NU1701`（压制会掩盖真实依赖问题）。

### 7.2 主线 B：资源与状态的类型化

P1 泄漏的根因不是疏忽，是池的所有权靠人工配对。58 处 `Rent` 对 64 处 `Return`，任何异常路径都可能漏。类型化是唯一能机械消除这类缺陷的办法，且 `docs/architecture.md` §5 已承诺 `PooledBuffer` 这个类型。

**B1 实现 `PooledBuffer`**：

```csharp
namespace ImgCs.Primitives.Memory;

/// <summary>
/// 池缓冲的所有权包装。ref struct 保证不可装箱、不可存字段、不可跨 await，
/// 把「租借必归还」从人工契约变成编译器保证。
/// 注意：ref struct 可在栈上被复制，复制后两侧 Dispose 会双重归还；
/// 禁止把本类型赋值给第二个变量。
/// </summary>
internal readonly ref struct PooledBuffer
{
    private readonly byte[]? _array;
    private readonly int _requestedLength;

    public PooledBuffer(int minimumSize)
    {
        _array = BufferPool.Rent(minimumSize);
        _requestedLength = minimumSize;
    }

    /// <summary>请求长度视图。完整性判据用这个，不用 Capacity。</summary>
    public Span<byte> Span => _array.AsSpan(0, _requestedLength);

    /// <summary>池实际容量，可能大于请求长度。仅用于依赖「容量 ≥ 请求」的调用方。</summary>
    public Span<byte> Capacity => _array;

    public void Dispose() => BufferPool.Return(_array!);
}
```

**B2 分格式迁移调用点**，每格式一次提交，每次跑 `ab-verify --e2e <格式> --quick`：

| 批次 | 范围 | 调用点 | 说明 |
|---|---|---|---|
| 1 | Stream 入口 | 3 | 先修 P1 泄漏 |
| 2 | Qoi / Pbm / Bmp / Tga | 4 | 单文件，低风险 |
| 3 | Png / Gif | 12 | 有手工 `finally`，改 `using` 后更短 |
| 4 | Jpeg / Tiff / Webp / Exr | 30+ | 有跨方法传递，逐个确认所有权转移 |

`PooledBuffer` 不能作为类字段（`ComponentPlane` 需要跨方法持有），这类场景保留 `byte[]` 加幂等 `Dispose`。方案不追求全部类型化，只追求异常路径不再可能漏归还。

**B3 诊断状态改 `[ThreadStatic]`**。`V3` 测试的目标是拦截「非 `[ThreadStatic]` 的可变静态状态」，`Diagnostics.Timing` 正是这类状态。上线前跑 `--kernel` 探针确认 TLS 访问在噪声带内；出带则退回静态字段加 `volatile`，并在文档登记例外。

**B4 `ComponentPlane.Dispose` 幂等**。

### 7.3 主线 C：契约收敛

**C1 抽出 `ImageLimits`**：

```csharp
namespace ImgCs.Abstractions;

/// <summary>全库图像尺寸上限的单一事实源（perf-budgets.md 第 1 节）。</summary>
public static class ImageLimits
{
    public const int MaxEdge = 65535;
    public const long MaxPixels = 100_000_000;

    public static bool IsValid(int width, int height) =>
        width > 0 && height > 0 &&
        width <= MaxEdge && height <= MaxEdge &&
        (long)width * height <= MaxPixels;
}
```

替换 `EncodeRequest.TryPrepare`、22 处 codec 的 `DecodeOptions.Default.IsValid`、`ImageOps.MaxPixelCount`。`DecodeOptions.IsValid` 保留为公开 API，内部改为全局上限叠加实例上限。验收：`grep -rn "DecodeOptions.Default.IsValid" src | wc -l` 归零。

**C2 编码选项校验二分**，写进 `docs/architecture.md` §12 并用测试锁定：

| 错误类型 | 反馈 | 理由 |
|---|---|---|
| 结构性非法（枚举越界、范围越界、组合矛盾） | `init` 抛 `ArgumentOutOfRangeException` | 调用方代码缺陷，越早暴露越好 |
| 环境性失败（目标不足、尺寸超限、格式不支持该组合） | 返回 `EncodeError` | 运行时条件，可恢复 |

按此调整 `PaletteColors`（静默忽略改 init 校验）与 `WebpLossyEncodeOptions.Quality`（clamp 改 init 校验）。`JpegEncodeOptions.Quality` 与 `TiffEncodeOptions.TileWidth` 保持 encoder 内返回错误码，作为规则的有意例外写进文档。

**C3 错误分类**。加扩展方法，不改枚举：

```csharp
public static class DecodeErrorExtensions
{
    public static bool IsInputError(this DecodeError error) =>
        error is DecodeError.InvalidSignature or DecodeError.Truncated
              or DecodeError.InvalidData or DecodeError.Incomplete;

    public static bool IsResourceError(this DecodeError error) =>
        error is DecodeError.DimensionTooLarge or DecodeError.DestinationTooSmall;
}
```

同时在 `docs/architecture.md` §12 加 `Truncated` 与 `Incomplete` 的判定表，并统一 codec 内的用法。

**C4 API 面收敛**：见 §6.3.7 到 §6.3.12。

**C5 命名空间改名**：`ImgCs.Abstractions` 程序集内的类型命名空间改为 `ImgCs.Abstractions`，发布前完成。

### 7.4 主线 D：性能收口与剩余项

**D1 性能转为回归门禁**。`perf-thresholds.md` 的判定列从逐轮推进转为回归门禁：基线表冻结为发布基线，防回潮线（同批比值 ×1.15 两批判红）接入 CI 每周任务。新增性能工作只在触发条件命中时启动（门禁红、新格式、新语料、算法新文献）。

**D2 剩余三项真实优化**：

| 项 | 位置 | 预期 |
|---|---|---|
| `TryDecodeStream` 缓冲复用 | `ImageCodec.Stream.cs` | 修泄漏后同线程复用 80 KB 块 |
| `ApplyOrientation` 池化 | `FacadePost.cs:100` | 消除整图二次分配 |
| 16 位拒绝前置 | `ImageCodec.cs:54`、`:87` | 避免无用整图分配 |

三项都不改算法、不改产物。

**D3 明确不做**：

- 不把非 RGBA8 布局下沉到 codec。让每个 codec 支持 8 种输出布局会让代码量翻倍，RGBA8 枢纽格式已由 ADR-016/018 裁决。
- 不用 `[MethodImpl(AggressiveOptimization)]` 规避 PGO 敏感性。它会禁用 Dynamic PGO，对 PNG 解码是负收益（实测 PGO 帮助 26%）。
- 不引入 `TensorPrimitives` 替换手写 SIMD。BL-138 已证明泛型 API 在当前 JIT 下未做常量传播。
- 不做多目标（net8/net9）。`Vector256`、`ZLibDecoder`、`ref struct` 接口依赖 net11，多目标会让内核退化到标量。
- 不把 10 个 `TryEncodeXxx` 合并成泛型 `static abstract` 接口。收益是少 50 行，代价是泛型实例化、AOT 产物增大、公开 API 变成 `TryEncode<T>`。
- 不把 Imaging 双形态模板化。BL-138 已实测证伪。
- 不把门面改成接口加 DI。违反 AOT-first，codec 不存在第二实现。
- 不合并 `PixelOps` 的 Scalar/128/256 三档。三档是 AOT 分派与测试对拍的基础。

### 7.5 主线 E：验证体系升级

当前 14 步门禁缺四类能拦本次发现的检查。

| 编号 | 门禁 | 拦什么 |
|---|---|---|
| E1 | 资源平衡测试：失败路径后 `OutstandingRentals` 不变 | P1 类池泄漏 |
| E2 | 文档类型存在性：文档中反引号包裹的 PascalCase 标识符必须在 `src/` 存在 | `PooledBuffer`、`ImageLimits` 类漂移 |
| E3 | 包面门禁：`dotnet pack` 产物清单等于白名单 | 15 包回归 |
| E4 | 跨平台构建：`dotnet publish -r linux-arm64` 必须成功 | `PlatformTarget` 回归 |
| E5 | 架构测试改 Roslyn 语法树；加 SIMD 守卫检查 | 正则误报；未守卫的 x86 内在函数 |
| E6 | 变异测试接回 CI：修 Stryker 配置，或把自建 `mutation-replay` 接入每周任务（只跑 Core 与 Abstractions） | 无效测试 |
| E7 | 属性不变量：解码→编码→解码幂等（用 `[Theory]` 加随机生成器，不引第三方包） | 往返逻辑漏洞 |

---

## 8. 执行顺序

| 阶段 | 内容 | 验收 | 预估 |
|---|---|---|---|
| P0 | A1 修 `PlatformTarget` 加 E4 门禁；B1 实现 `PooledBuffer` 加 B2 批次 1 加 E1 测试 | `dotnet publish -r linux-arm64` 成功；泄漏测试由红转绿 | 1 天 |
| P1 | A2 包边界、A3 XML 文档、A4 清理；C1 `ImageLimits`；B3 诊断改 `[ThreadStatic]`；B4 Dispose 幂等 | `dotnet pack` 恰好 3 包；`DecodeOptions.Default.IsValid` 归零；CS1591 清零 | 3 天 |
| P2 | C2 选项校验、C3 错误分类、C4 API 收敛、C5 命名空间、C6 死字段 | 公开 API 变更一次提交完成，`verify.sh` 全绿 | 3 天 |
| P3 | B2 批次 2 到 4；D2 三项优化；E2/E3/E5/E6/E7 门禁 | 每格式 `ab-verify` 无回归；门禁全绿 | 1 周 |
| 发布前 | 许可定案（未决 2）、相似性审查（未决 8）、`PackageLicenseExpression`、API 冻结（Shipped 文件定稿） | 发布清单全勾 | 按法务节奏 |

P0 与 P1 可并行（A 主线与 B/C 主线无耦合）。P2 的 C5 命名空间改动必须与 C4 的 API 改名同批完成，避免两次破坏性变更。

---

## 9. 风险与回滚

| 动作 | 风险 | 回滚 |
|---|---|---|
| A1 移除 `PlatformTarget` | bench 在 AnyCPU 下可能选错 JIT 形态 | bench/tools 显式设 x64，只影响这两个工程 |
| B1/B2 池类型化 | ref struct 不能被类字段持有，`ComponentPlane` 需保留 `byte[]` | 按格式分批，每批独立可回滚 |
| B3 诊断 `[ThreadStatic]` | TLS 访问可能进入热路径 | 跑 `--kernel` 探针，出带则退回静态字段并登记例外 |
| C5 命名空间改名 | 全仓 `using` 变更，破坏性 | 发布前做，一次完成；发布后不可逆，必须在 A2 之前 |
| C2 选项校验 | 消费者传非法值从静默变抛异常 | 未发布，无兼容负担；文档写清二分规则 |

---

## 10. 评审边界与未验证项

| 项 | 状态 |
|---|---|
| 逐行通读 33K 行 src | 未做，抽样率约 35% |
| ARM64 实际运行 | 无环境。SIMD 守卫正确性靠人工审查，未实测 |
| AOT 产物行为 | 未在本轮运行 `verify.sh`，结论引自 `state.md` 与 `architecture.md` |
| 性能数字 | 未重测，报告中的倍数均引自源码注释与 `state.md`，属项目自测值 |
| `bench/` 工程内部 | 未读，`CaseRunner` 预热修复引自 `state.md` |
| ADR 正文 | 只读索引与摘要，未读 22 份 ADR 全文 |
| 第三方包合规 | 未核对 NFR-08 措辞与 `System.IO.Hashing` 的关系，这是 §5.4 的前置条件 |

**建议的验收动作**：

1. `bash tools/verify.sh` 确认当前基线全绿，作为改动前快照
2. 修 P1 后，`node tools/ab-verify.mjs --e2e png --quick` 确认流式入口无回归
3. 修 B3 后，`node tools/ab-verify.mjs --kernel <探针> --baseline HEAD~1` 确认诊断门控无回归
4. 抽 `ImageLimits` 后，`grep -rn "DecodeOptions.Default.IsValid" src | wc -l` 应归零

---

## 11. 一句话总结

架构选择（静态门面、无接口、无 DI、AOT-first、单线程、双形态滤镜）都有实测支撑，不该改。要改的是四件工程债：产物锁死 x64 与跨平台承诺矛盾、包面暴露 15 个内部程序集、池的所有权靠人工配对导致真实泄漏、契约在选项校验与错误语义上不统一。做完这四件，再补五类门禁把结论机械化，这个库从「工程纪律优秀」进入「交付形态完整」。性能不必再追，它已在结构边界上。
