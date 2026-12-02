# 评审结论与优化实施方案

> 版本：v2.0（2026-12-02）。v1 是评审报告，v2 改为可执行任务清单：评审证据压缩到 §1 与 §2，实施主体在 §3 到 §8。
> 评审对象：`feat/extreme-redesign` 分支，HEAD `c959f64`。
> 方法：serena 符号定位 + 源码直接取证。覆盖门面 11 个分部文件、Abstractions 全部契约、Core 全部 20 个文件、Primitives 与 Imaging 的 API 面、11 个 codec 的入口与代表性实现、测试组织与 6 个门禁脚本、构建配置与 4 份架构文档。
> 未覆盖：33,380 行 src 的逐行通读（抽样率约 35%）、bench 工程内部实现、`docs/decisions/` 全部 ADR 正文。未直接读到的判断标 [推断]。
> 实施进度登记到 `.ai/state.md`（该目录有独立 git 库，不进主库提交），本文只维护任务定义与验收判据。

---

## 0. 执行约定

### 0.1 状态与规模

| 标记 | 含义 |
|---|---|
| `READY` | 无阻塞，可立即执行 |
| `GATED` | 需先通过指定决策门，门未过不动工 |
| `DONE` | 验收命令通过 |
| S / M / L | S=1 到 2 文件；M=3 到 5 文件；L=跨模块或改变发布形态 |

完成唯一依据是任务行的验收命令通过，或文档任务完成定义逐条核对通过。不以「已改完」或「看起来对」作为完成。

### 0.2 统一验收命令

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
node tools/capability-matrix.mjs --check

# 性能回归（仅改动 src 热路径时）
node tools/ab-verify.mjs --kernel <kernel> --baseline HEAD~1 --json
node tools/ab-verify.mjs --e2e <format> --quick
```

### 0.3 提交约定

每个任务一次提交，提交信息格式 `类型：描述`，附 `docs/design/review-and-optimization-2026-12-02.md#<任务ID>`。改动 `src/` 的提交说明依据的规范章节或 ADR 编号。性能相关提交附四项：基准键、改动前后同批比值、产物哈希是否变化、是否触达阈值。

---

## 1. 结论与依据

**总评 8.4 / 10**。工程纪律远高于同规模 C# 库：分层由测试机械强制，公开 API 由分析器锁定，每个性能取舍有实测编号与复活条件。主要缺口在交付形态、资源所有权、契约一致性三处，不在架构选择。

| 序 | 发现 | 级别 | 位置 | 判据 |
|---|---|---|---|---|
| 1 | `PlatformTarget=x64` 全局生效，与 NFR-06「x64 与 ARM64 一致」矛盾 | P0 | `Directory.Build.props:19` | 属性继承链 + PE 架构语义 |
| 2 | `TryDecodeStream` 读取失败路径泄漏池缓冲 | P1 | `src/ImgCs/ImageCodec.Stream.cs:39`、`:51` | `Rent` 后 6 条 return 路径未归还 |
| 3 | `src/` 下 15 个项目默认可打包 | P1 | 各 `*.csproj` | `IsPackable` 未设 |
| 4 | `ImageLimits` 文档声称存在，代码中不存在；编码路径借用 `DecodeOptions` | P2 | `src/ImgCs.Core/EncodeRequest.cs:20` 等 22 处 | grep 零命中 |
| 5 | `PooledBuffer` 文档声称存在，代码中不存在 | P2 | `docs/architecture.md:90` | grep 零命中 |
| 6 | `Diagnostics.Timing` 是普通静态可变字段 | P2 | `src/ImgCs.Core/Diagnostics.cs:20` | 与 V3 测试目标同类 |
| 7 | 编码选项非法值有四种处理策略 | P2 | 见 §1.1 | 5 个选项类型对照 |

### 1.1 编码选项校验现状

| 选项 | 非法值行为 | 位置 |
|---|---|---|
| `DecodeOptions.MaxEdge` | init 抛 `ArgumentOutOfRangeException` | `DecodeOptions.cs:58` |
| `JpegEncodeOptions.Quality` | encoder 内返回 `EncodeError.UnsupportedFeature` | `JpegEncoder.cs:57` |
| `WebpLossyEncodeOptions.Quality` | `Math.Clamp(quality, 0, 100)` 静默修正 | `Vp8Encoder.cs:271` |
| `PngEncodeOptions.PaletteColors` | 越界值静默忽略，退化到 Auto 路径 | `PngEncoder.cs:281` |
| `TiffEncodeOptions.TileWidth` | encoder 内返回 `EncodeError.InvalidArgument` | `TiffCodec.cs:347` |

---

## 2. 十维评分与方案修正

### 2.1 评分

评分为评审判断，非测量值。依据见 v1 评审记录，此处只列结论与主要扣分项。

| 维度 | 分 | 主要扣分项 |
|---|---|---|
| 可维护性 | 9 | 两处文档漂移；门面 10 个同构入口 |
| 健壮性 | 8 | 池泄漏；`ComponentPlane.Dispose` 非幂等 |
| 可读性 | 9 | 局部格式瑕疵；`QoiCodec` 全限定名密集 |
| 可扩展性 | 8 | `MaxSourceBits` 死字段；`Depth16` 保留位无声明 |
| 灵活性 | 7 | 编码选项校验四策略 |
| 简洁性 | 8 | `int?` 与 0 哨兵两套风格；`byte[]` 静态魔数 |
| 合理性 | 9 | 无（记录密度健康） |
| 兼容性 | 8 | `PlatformTarget=x64`；无异步入口 |
| 可复用性 | 9 | 命名空间与程序集不匹配（已撤销改名，见 2.2） |
| 可测试性 | 8 | 无端口注入；`Diagnostics` 静态态；架构测试用正则 |

### 2.2 对 v1 建议的修正

v1 有三条建议在复核后被撤销或收窄。实施以本节为准。

| v1 建议 | 处理 | 理由 |
|---|---|---|
| C5 把 `ImgCs.Abstractions` 命名空间改为 `ImgCs.Abstractions` | **撤销** | 两个包的类型同处 `ImgCs` 命名空间不会冲突，消费者只引契约包时 `using ImgCs;` 不变。改名会让消费者每次写两个 using，破坏性大于收益。若将来出现插件作者场景，另立 ADR |
| `TryEnumerateFrames` 的 `ICollection<T>` 改 `Span<AnimationFrame>` | **撤销** | `AnimationFrame` 是 `readonly struct` 含 `ReadOnlyMemory<byte>`，XML 注释明确 `ICollection<T>` 是为大动图流式消费设计。改 Span 会要求调用方预分配全部帧，与设计意图相反 |
| `ApplyOrientation` 整图缓冲全面池化 | **收窄** | `TryDecode` 返回的数组所有权归调用方，不能归还池。只在 `TryDecodeInto` 路径池化中间缓冲（任务 O-20） |
| `ImageOps` 加 `byte[]` 重载 | **降级为可选** | 消费者一行 `AsSpan()` 即可，8 个新公开方法换不来实质收益 |
| 性能防回潮线「接入 CI 每周任务」 | **改为本地周检** | 仓库无 CI 配置。先做 `tools/perf-weekly.sh`，CI 引入时挂载 |

---

## 3. 实施总览

### 3.1 依赖关系

```
O-01 PlatformTarget ──> O-05 跨平台门禁
O-02 PooledBuffer ────> O-03 Stream 迁移 ──> O-04 资源平衡测试
O-06 包边界 ──────────> O-23 包面门禁
O-07 XML 文档（依赖 O-06 的 GenerateDocumentationFile）
O-08 ImageLimits ─────> O-11 文档存在性门禁
O-13 选项校验 ────────> 无（独立）
O-14 错误分类 ────────> 无（独立）
O-15/O-16/O-17 API 收敛 ──> 同批提交（公开 API 一次性变更）
O-19 池迁移 ──────────> 依赖 O-02，按格式分批
O-20 Orientation 池化 ─> 依赖 O-02
O-22 架构测试 Roslyn ─> 独立（需加包）
```

### 3.2 批次与出口判据

| 批次 | 任务 | 出口判据 |
|---|---|---|
| P0（1 天） | O-01 到 O-05 | `dotnet publish -r linux-arm64` 成功；泄漏测试由红转绿；`verify.sh` 全绿含新步骤 |
| P1（3 天） | O-06 到 O-12 | `dotnet pack` 恰好 3 个 nupkg；CS1591 清零；`DecodeOptions.Default.IsValid` 归零；文档漂移门禁绿 |
| P2（3 天） | O-13 到 O-18 | 公开 API 变更一次提交完成；`verify.sh` 全绿；能力矩阵门禁绿 |
| P3（1 周） | O-19 到 O-25 | 每格式 `ab-verify` 无回归；新增门禁全绿；变异测试有效信号大于 0 |
| 发布前 | O-26 | 许可定案、相似性审查、API 冻结 |

P0 与 P1 可并行。P2 的 O-15/O-16 必须同批提交，避免两次公开 API 破坏性变更。

---

## 4. 任务清单

### P0：正确性与交付底线

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| O-01 | READY | 无 | S | `Directory.Build.props`、`bench/Directory.Build.props`、`tools/Directory.Build.props` | 根 props 删除 `<PlatformTarget>x64</PlatformTarget>`；bench 与 tools 各自补该属性；`src/` 与 `tests/` 保持默认 AnyCPU。完成定义：ARM64 交叉发布成功 | `dotnet publish src/ImgCs/ImgCs.csproj -r linux-arm64 -c Release` 退出码 0 |
| O-02 | READY | 无 | S | `src/ImgCs.Primitives/Memory/PooledBuffer.cs`（新建） | 实现 `ref struct PooledBuffer`（代码见 §5.2），`View` 为请求长度视图，`Capacity` 为池容量，`Dispose` 幂等 | `dotnet build -c Release` 0 警告；新类型被 DEBUG 池门禁覆盖 |
| O-03 | READY | O-02 | S | `src/ImgCs/ImageCodec.Stream.cs` | `try/finally` 上移到 `TryReadAll` 调用之前（代码见 §5.3）；`TryReadAll` 不再负责归还 | 泄漏测试（O-04）由红转绿 |
| O-04 | READY | O-03 | S | `tests/ImgCs.Tests/Capability/StreamIoTests.cs` | 新增 `FailedDecode_DoesNotLeakPooledBuffers`：截断流、超限流、抛 `IOException` 的流各调一次，断言 `OutstandingRentals` 前后相等 | 修复前该测试红，修复后绿 |
| O-05 | READY | O-01 | S | `tools/verify.sh`、`docs/architecture.md` §15 | 新增第 16 步「跨平台构建」：`dotnet publish -r linux-arm64`；`architecture.md` 的「十四步」改为「十五步」并列出新步骤 | `bash tools/verify.sh` 全绿 |

### P1：交付形态与契约根因

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| O-06 | READY | 无 | M | `src/Directory.Build.props`、三个发布项目 csproj、`README.md` | `src/` 默认 `IsPackable=false`；`ImgCs`、`ImgCs.Abstractions`、`ImgCs.Imaging` 设 true 并补元数据（代码见 §5.4）；`ImgCs` 用自定义 target 收集 11 个 codec 的 DLL 进同一包 | `dotnet pack -c Release` 产出 3 个 nupkg；解压 `ImgCs` 包，`lib/net11.0/` 含 15 个 DLL |
| O-07 | READY | O-06 | M | 三个发布项目 csproj、公开 API 源文件 | 开启 `GenerateDocumentationFile=true`；按 CS1591 清单补 XML 注释 | `dotnet build -c Release` 0 警告；`bin/Release/net11.0/ImgCs.xml` 存在 |
| O-08 | READY | 无 | M | `src/ImgCs.Abstractions/ImageLimits.cs`（新建）、`EncodeRequest.cs`、22 处 codec、`ImageOps.cs` | 新建 public `ImageLimits`（代码见 §5.5）；替换 `DecodeOptions.Default.IsValid` 与 `ImageOps.MaxPixelCount`；`DecodeOptions.IsValid` 改为全局上限叠加实例上限 | `grep -rn "DecodeOptions.Default.IsValid" src | wc -l` 输出 0 |
| O-09 | READY | 无 | S | `src/ImgCs.Core/Diagnostics.cs` | `Timing` 改 `[ThreadStatic]`；bench `--kernel` 入口确认同线程设置 | `ab-verify --kernel <探针> --baseline HEAD~1` 在噪声带内 |
| O-10 | READY | 无 | S | `src/ImgCs.Codecs.Jpeg/ComponentPlane.cs` | `Dispose` 加 `_disposed` 幂等保护 | 新增测试：连续 `Dispose` 两次不抛、池计数只减一次 |
| O-11 | READY | O-08 | S | `docs/architecture.md`、`.ai/state.md`、`tools/doc-symbol-check.mjs`（新建）、`verify.sh` | 修正 `PooledBuffer` 描述为实际 API；删除或落实 state.md 的 `ImageLimits` 描述；新增文档类型存在性门禁并接入 verify.sh 第 17 步 | `node tools/doc-symbol-check.mjs --check` 绿 |
| O-12 | READY | 无 | S | `Directory.Build.props` | 移除 `InvariantGlobalization` 与 `NoWarn=NU1701` | `dotnet build -c Release` 仍 0 警告 |

### P2：契约收敛

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| O-13 | READY | 无 | M | `EncodeOptions.cs`、`PngEncoder.cs`、`Vp8Encoder.cs`、`docs/architecture.md` §12 | 写入二分规则：结构性非法在 init 抛，环境性失败返回错误码；`PaletteColors` 与 `WebpLossyEncodeOptions.Quality` 改为 init 校验；`JpegEncodeOptions.Quality` 与 `TileWidth` 登记为例外 | 新增测试覆盖 4 个选项的非法值；`verify.sh` 全绿 |
| O-14 | READY | 无 | M | `src/ImgCs.Abstractions/DecodeErrorExtensions.cs`（新建）、`docs/architecture.md` §12 | 新增 `IsInputError` / `IsResourceError`；补 `Truncated` 与 `Incomplete` 判定表；统一 codec 内用法 | 新增测试覆盖 7 个错误值的分类；文档表格存在 |
| O-15 | READY | 无 | S | `ImageCodec.Float.cs`、`PublicAPI.Unshipped.txt`、调用点 | `TryEncodeFloat` 两个重载改名 `TryEncodeFloatTiff` / `TryEncodeFloatExr`；同步 tests 与 bench 调用点 | `dotnet build` 0 警告；PublicAPI 分析器绿 |
| O-16 | READY | O-15 | S | `EncodeError.cs`、`PublicAPI.Unshipped.txt` | 枚举值重排为连续（`UnsupportedFeature=1` 起），或加注释说明保留 1 的理由。二选一，与 O-15 同批提交 | PublicAPI 文件同步；能力测试绿 |
| O-17 | READY | 无 | S | `CodecCapabilityTable.cs` | 删除 `MaxSourceBits` 字段、getter 与 13 处构造参数 | `dotnet build` 0 警告；能力矩阵门禁绿 |
| O-18 | READY | 无 | S | `CodecCapabilityTable.cs`、`FormatDetector.cs`、`FacadePost.cs`、`ImageCodec.Pages.cs` | 末行换行；魔数改 `static ReadOnlySpan<byte>` 属性；`ConvertAllocate` 检查 `ConvertLayout` 返回值；`TryReadPageCount` 补带 options 的重载或加注释说明 | `dotnet build` 0 警告；FormatDetectionTests 绿 |

### P3：深化与验证升级

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| O-19 | READY | O-02 | L | Qoi / Pbm / Bmp / Tga / Png / Gif / Jpeg / Tiff / Webp / Exr 的 Rent 点 | 按批次迁移到 `PooledBuffer`：批次 1 四个单文件格式，批次 2 Png/Gif，批次 3 Jpeg/Tiff/Webp/Exr。类字段持有场景（`ComponentPlane`）保留 `byte[]` | 每批次 `ab-verify --e2e <格式> --quick` 无回归；资源平衡测试绿 |
| O-20 | READY | O-02 | M | `FacadePost.cs`、`ImageCodec.cs` | 只在 `TryDecodeInto` 路径把 Orientation 中间缓冲改为 `PooledBuffer`；`TryDecode` 返回值路径保持 `new byte[]` | `ProcessAllocationTests` 中大图 + Orientation 的分配下降；产物不变 |
| O-21 | READY | 无 | S | `ImageCodec.cs` | 16 位布局请求时先 `TryReadInfo` 判 `BitsPerChannel`，超 8 直接拒绝，避免整图分配 | 新增测试：16 位 PNG + `Rgba64` 请求失败且分配接近 0 |
| O-22 | READY | 无 | M | `tests/ImgCs.ArchitectureTests/`、`Directory.Packages.props` | 加 `Microsoft.CodeAnalysis.CSharp` 包；两个 `IsInternalOnly` 测试改用语法树；新增 SIMD 守卫检查（`Sse2.`/`Avx2.`/`Ssse3.` 调用必须被 `SimdCaps` 或 `IsSupported` 支配） | 架构测试绿；对已知误报样本（注释含 `public class`）不误报 |
| O-23 | READY | O-06 | S | `tools/pack-check.mjs`（新建）、`verify.sh` | 校验 `dotnet pack` 产物清单等于 `ImgCs`、`ImgCs.Abstractions`、`ImgCs.Imaging`；接入 verify.sh 第 18 步 | 故意多打包一个项目时门禁红 |
| O-24 | GATED | 调查结论 | M | `stryker-config.json` 或 `tools/mutation-replay` | 先调查 `effectiveMutants=0` 的原因（`mutate` 过滤、`threshold-break`、目标框架）。修复 Stryker 配置，或把自建 mutation-replay 接入周检。决策门：哪种形态能产出大于 0 的有效变异体 | 一周任务内有效变异体大于 0，且有至少一个被测试杀死 |
| O-25 | READY | 无 | M | `tests/ImgCs.Tests/Conformance/` | 属性不变量：无损格式「解码→编码→解码」像素逐字节相等；有损格式 PSNR 不低于门槛；随机尺寸与随机种子（`[Theory]` + 固定种子集合，不引第三方包） | 新测试绿；人为破坏编码器时变红 |

### 发布前

| ID | 状态 | 依赖 | 规模 | 载体 | 工作与完成定义 | 验收 |
|---|---|---|---|---|---|---|
| O-26 | GATED | 法务 | L | `THIRD-PARTY-NOTICES.md`、`LICENSE`、三个包 csproj | 许可定案（未决 2）；相似性审查（未决 8）；填 `PackageLicenseExpression`；`PublicAPI.Shipped.txt` 定稿（Unshipped 迁移） | 发布清单逐条勾选；`dotnet pack` 产物含许可与 README |

---

## 5. 关键任务实施细节

### 5.1 O-01 PlatformTarget

```xml
<!-- Directory.Build.props：删除 -->
- <PlatformTarget>x64</PlatformTarget>
```

```xml
<!-- bench/Directory.Build.props 与 tools/Directory.Build.props：各加一行 -->
<PlatformTarget>x64</PlatformTarget>
```

`tests/` 不加。测试项目用 AnyCPU 才能在 ARM64 环境运行，这正是 NFR-06 需要的验证形态。

验收补充：`dotnet publish` 成功后，用 `powershell -c "[BitConverter]::ToString([IO.File]::ReadAllBytes('<dll>')[0x84..0x85])"` 确认 PE Machine 不是 `4C 01`（AMD64）。

### 5.2 O-02 PooledBuffer

```csharp
namespace ImgCs.Primitives.Memory;

/// <summary>
/// 池缓冲的所有权包装。ref struct 保证不可装箱、不可存字段、不可跨 await，
/// 把「租借必归还」从人工契约变成编译器保证。
/// 限制：ref struct 可在栈上被赋值给第二个变量，复制后两侧 Dispose 会双重归还；
/// 禁止把本类型赋值给第二个变量（DEBUG 池门禁会抛）。
/// </summary>
internal ref struct PooledBuffer
{
    private byte[]? _array;
    private readonly int _requestedLength;

    public PooledBuffer(int minimumSize)
    {
        _array = BufferPool.Rent(minimumSize);
        _requestedLength = minimumSize;
    }

    /// <summary>请求长度视图。完整性判据用这个，不用 Capacity。</summary>
    public Span<byte> View => _array.AsSpan(0, _requestedLength);

    /// <summary>池实际容量，可能大于请求长度。仅用于依赖「容量 ≥ 请求」的调用方。</summary>
    public Span<byte> Capacity => _array;

    public void Dispose()
    {
        var array = _array;
        if (array is null) return;
        _array = null;
        BufferPool.Return(array);
    }
}
```

`View` 与 `Capacity` 取代 `BufferPool.Rent(int, out Span<byte>)` 的双参数重载。迁移完成后该重载可以删除，或保留到 O-19 结束再删。

### 5.3 O-03 Stream 泄漏修复

```csharp
// src/ImgCs/ImageCodec.Stream.cs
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

`TryReadAll` 的签名不变，失败路径仍通过 `out buffer` 传出已租借的数组，由调用方统一归还。这一改动把 6 条泄漏路径收敛为一条 `finally`。

### 5.4 O-06 包边界

```xml
<!-- src/Directory.Build.props -->
<IsPackable>false</IsPackable>
```

```xml
<!-- src/ImgCs/ImgCs.csproj -->
<PropertyGroup>
  <IsPackable>true</IsPackable>
  <PackageId>ImgCs</PackageId>
  <Description>纯托管 C# 图像编解码库，NativeAOT 优先。</Description>
  <PackageTags>image;codec;jpeg;png;webp;tiff;aot</PackageTags>
  <RepositoryUrl>...</RepositoryUrl>
  <PackageReadmeFile>README.md</PackageReadmeFile>
  <GenerateDocumentationFile>true</GenerateDocumentationFile>
  <EmbedUntrackedSources>true</EmbedUntrackedSources>
  <ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>
  <TargetsForTfmSpecificBuildOutput>$(TargetsForTfmSpecificBuildOutput);IncludeCodecAssemblies</TargetsForTfmSpecificBuildOutput>
</PropertyGroup>

<Target Name="IncludeCodecAssemblies" DependsOnTargets="ResolveReferences">
  <ItemGroup>
    <BuildOutputInPackage Include="@(ReferenceCopyLocalPaths->WithMetadataValue('ReferenceSourceTarget','ProjectReference'))" />
  </ItemGroup>
</Target>
```

`ImgCs.Abstractions` 与 `ImgCs.Imaging` 同样设 `IsPackable=true`，不需要自定义 target（它们没有内部 ProjectReference）。

实施注意：`dotnet pack` 后必须解压检查 `lib/net11.0/` 是否含全部 codec DLL。若缺失，改用 `TargetsForTfmSpecificContentInPackage` 或 `IncludeBuildOutput` 组合，不要凭配置推断。

### 5.5 O-08 ImageLimits

```csharp
namespace ImgCs;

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

替换点：`EncodeRequest.TryPrepare`（1 处）、codec 内 `DecodeOptions.Default.IsValid`（21 处）、`ImageOps.MaxPixelCount`（1 处）。`DecodeOptions.IsValid` 改为 `ImageLimits.IsValid(width, height) && width <= MaxEdge && height <= MaxEdge && (long)width * height <= MaxPixels`（实例上限叠加）。

### 5.6 O-20 Orientation 池化作用域

只改 `TryDecodeInto` 的非直写分支：

```csharp
// 需要中转的情形：中间缓冲归本方法所有，转换后立即归还。
using var scratch = new PooledBuffer((int)allocResult.Info.RgbaByteCount);
var source = scratch.View;
// 把 allocResult.AllocatedRgba 的内容拷入 source，或让 TryDecodeCore 直接写入
```

若 `TryDecodeCore` 的 `DecodeAllocate` 模式无法写入外部缓冲，先拷贝再转换，收益是消除大图峰值分配。`TryDecode` 路径不动。

---

## 6. 公开 API 变更清单

任何公开 API 变更都会触发 `PublicApiAnalyzers` 的 RS0016（缺失条目）或 RS0017（多余条目），同步 `PublicAPI.Unshipped.txt` 后重新构建。

| 任务 | 变更 | 类型 | 同步动作 |
|---|---|---|---|
| O-08 | `ImageLimits` 新类与 3 个成员 | 新增 | Unshipped 加 1 类 3 行 |
| O-14 | `DecodeErrorExtensions` 新类与 2 个方法 | 新增 | Unshipped 加 1 类 2 行 |
| O-15 | `TryEncodeFloat` 改 `TryEncodeFloatTiff` / `TryEncodeFloatExr` | 改名 | Unshipped 删 2 行加 2 行 |
| O-16 | `EncodeError` 枚举值重排 | 值变化 | Unshipped 改 5 行 |
| O-18 | `TryReadPageCount` 带 options 重载（若采纳） | 新增重载 | Unshipped 加 1 行 |
| 撤销 | `ImgCs.Abstractions` 命名空间改名 | 不做 | 无 |

O-15 与 O-16 同批提交，`PublicAPI.Unshipped.txt` 一次改完，避免两次构建失败。

---

## 7. 门禁变更

新增四步，编号接在现有 14 步之后。`docs/architecture.md` §15 的「十四步」同步改为「十八步」，并列出新增项。

| 步骤 | 脚本 | 拦什么 | 任务 |
|---|---|---|---|
| 16 | `dotnet publish -r linux-arm64` | `PlatformTarget` 回归、跨平台发布断裂 | O-05 |
| 17 | `tools/doc-symbol-check.mjs --check` | 文档中出现但源码不存在的类型名 | O-11 |
| 18 | `tools/pack-check.mjs --check` | 包面回归（多于或少于 3 个包） | O-23 |
| 19 | `dotnet test --filter Category=ResourceBalance` | 失败路径池泄漏 | O-04（测试已在，门禁化） |

`tools/doc-symbol-check.mjs` 的判据：扫描 `docs/*.md` 与 `.ai/state.md` 中反引号包裹的 PascalCase 标识符，长度大于 4 且首字母大写者，必须在 `src/` 的源码中存在。允许列表用于文档中提及的外部类型（如 `Span`、`Vector256`）。

---

## 8. 风险与回滚

| 任务 | 风险 | 回滚 |
|---|---|---|
| O-01 | bench 在 AnyCPU 下可能选错 JIT 形态 | bench/tools 显式 x64，只影响这两个工程 |
| O-02/O-19 | ref struct 不能被类字段持有，`ComponentPlane` 需保留 `byte[]` | 按格式分批，每批独立提交、独立回滚 |
| O-06 | 单包收集 codec 输出的 target 在不同 SDK 版本行为可能不同 | 解压产物验证；失败则退回「发布 15 包 + 文档声明内部包」的临时形态 |
| O-07 | CS1591 数量未知，可能一次暴露大量缺失注释 | 先跑统计，按程序集分批补；必要时先 `NoWarn` 局部压制再逐批消除，但不得长期保留 |
| O-09 | TLS 访问可能进入热路径 | 跑 `--kernel` 探针，出带则退回静态字段并登记例外 |
| O-13 | 消费者传非法值从静默变抛异常 | 未发布，无兼容负担；文档写清二分规则 |
| O-16 | 枚举值变化影响序列化 | 未发布；若已有外部使用，改为保留 1 并加注释 |
| O-20 | 池化中间缓冲可能引入别名或重复归还 | 只用 `using` 局部作用域，不跨方法传递；资源平衡测试覆盖 |

---

## 9. 评审边界与未验证项

| 项 | 状态 |
|---|---|
| 逐行通读 33K 行 src | 未做，抽样率约 35% |
| ARM64 实际运行 | 无环境。O-01 只保证产物可加载，运行时行为仍需环境验证 |
| AOT 产物行为 | 未在本轮运行 `verify.sh`，结论引自 `state.md` 与 `architecture.md` |
| 性能数字 | 未重测，倍数均引自源码注释与 `state.md`，属项目自测值 |
| `bench/` 工程内部 | 未读，`CaseRunner` 预热修复引自 `state.md` |
| ADR 正文 | 只读索引与摘要，未读 22 份 ADR 全文 |
| 第三方包合规 | 未核对 NFR-08 措辞与 `System.IO.Hashing` 的关系；`Crc32` 自研保留，替换需另立任务 |

**执行前快照**：

```bash
bash tools/verify.sh                 # 记录当前基线
git rev-parse HEAD                   # 记录起点
node tools/ab-verify.mjs --calibrate # 确认测量工具可用
```
