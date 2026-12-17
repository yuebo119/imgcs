# 架构方案

> 状态：2026-12-02 合并版。原 `architecture.md`（运行代码描述）与 `architecture-v3.md`（能力驱动重设计）合并为本文件，v3 提案已全部落地，实现形态与本文一致。
> 本文件是架构的单一事实源。论证过程见 `docs/architecture-v3-argument.md`（ADR-022 附件），能力矩阵的机械承载见 `docs/capability-matrix.md`（由代码表生成）。

## 1. 设计原则

按影响排序，冲突时上位覆盖下位。

| 序 | 原则 | 落地方式 |
|---|---|---|
| 1 | 数据流决定性能上限 | 先定解码三段与编码三段的缓冲策略，再写算法 |
| 2 | 热点路径零中间层 | 每个热循环内不得有仅做转发的方法调用；中间层在实测证明有收益时才保留 |
| 3 | 内存形态先于指令优化 | 条带化、池化、零拷贝边界先做；SIMD 宽度与内联后做 |
| 4 | 可测量才可优化 | 每个格式接入基准工程与分项阈值，不测的格式不优化 |
| 5 | 内核按数据通路分组，不按格式分组 | JPEG 与 WebP 有损共用色彩转换与上采样内核 |
| 6 | AOT 是默认发布形态 | 分派用静态或泛型特化，热路径无接口分派；每批用 AOT 产物验收，JIT 只作迭代对照 |
| 7 | 能力单一事实源 | 能力位只在 `CodecCapabilityTable` 定义，门面、文档、测试从它派生 |
| 8 | 一次解析，一次校验 | 选项解析、输入校验、目标校验各只有一处实现 |
| 9 | 输出域在请求里 | 三种输出域由请求结构承载，codec 按域分支，不各开平行入口 |
| 10 | 热路径与使用者同程序集 | 出现在每符号或每像素循环里的类型必须编入使用者程序集 |
| 11 | 文件职责固定 | 七类职责，单文件 400 行上限，存量按基线只许收敛 |
| 12 | 妥协带证据与门禁 | 有实测反对的改造不做，登记原因与复活条件 |

## 2. 项目分层

```
src/
├── ImgCs.Abstractions/      公共契约：格式枚举、错误码、选项、像素格式、元数据、帧
│                            以及最小原语：缓冲池、布局推导、颜色量化、方向重排（internal）
├── ImgCs.Core/              入口级共享原语：能力表、守卫、请求/结果、SIMD 探测、压缩封装、诊断门
├── ImgCs.Codecs.*/          11 个格式项目，含 Kernels/
├── ImgCs.Imaging/           图像处理：几何、重采样、滤镜、合成、量化
└── ImgCs/                   门面：识别、能力查表、分派、后处理
```

依赖方向严格单向：`ImgCs → Codecs.* → Core → Abstractions`。同层 Codecs 之间零引用，需要共享时下沉到 Core。`ImgCs.Imaging` 只依赖 Abstractions，Core 与 Codecs 不得反向引用它。依赖方向由 `DependencyDirectionTests` 机械强制（条数以测试运行输出为准）。

### 2.1 Core 的定位与两处已知妥协

原语类型（缓冲池、`PixelFormatInfo`、`WuQuantizer`、`OrientationTransform`、`ExifReader`）编入 `ImgCs.Abstractions` 程序集，命名空间保持 `ImgCs.Primitives.*`，全部 `internal`，经 `InternalsVisibleTo` 对外（ADR-027）。单独的 `ImgCs.Primitives` 程序集已删除：它只被内部项目引用，独立投递会产生两个入口包各带一份同名 dll 的结构性问题。只安装 `ImgCs.Imaging` 的消费者仍能经 `PixelFormatExtensions.GetBytesPerPixel` 取到布局字节数。

源码共享机制（SharedSource）在 ADR-022 中评估过但未启用（BL-137 否决）；跨包共享只有 Abstractions 一层程序集引用。

`ImgCs.Core` 是平台无关的共享原语层。一个类型留在 Core 还是迁回格式项目，按语义判断，不按引用计数判断——引用计数会把通用原语误迁，等第二个消费者出现再迁回，规则本身制造抖动。

| Core 类型 | 行数（2026-12-06 快照） | 引用面 | 语义归属 |
|---|---:|---|---|
| `PixelOps` | 以 `file-size-check` 基线为准 | 10 个 Codec 文件（另有 2 处门面引用） | 跨格式共用，合法 |
| `ZlibCompressor` | 134 | Png、Tiff | 跨格式共用，合法 |
| `Crc32` | 244 | 仅 Png 4 文件 5 处 | 通用校验原语，不属 PNG |
| `JpegHuffmanTable` | 281 | 仅 Jpeg | JPEG 语义，**已知妥协** |
| `EntropyBitReader` | 223 | 仅 Jpeg | JPEG 语义，**已知妥协** |

后两处妥协有实测依据：迁回 Jpeg 程序集后，背靠背四批 A/B 显示渐进式解码慢 1 至 2 ms，迁移已回滚（BL-42）。根因是 JIT 不跨程序集内联。复活条件是「AOT 形态重测」。

### 2.2 源码共享机制（未启用）

src/SharedSource 目录（机制未启用，当前不存在）是为「热路径类型需要编入使用者程序集」准备的机制：若启用则不产出程序集，由目标项目用 `<Compile Include>` 链接。准入三条同时成立：类型出现在每符号或每像素循环里、语义不专属某一格式、链接后 `ab-verify` 方向为正。

当前状态：未启用。`Crc32` 的候选已按数量级否决（每次解码仅 1 到 4 次跨程序集调用，占比低于 0.001%，BL-137）；`EntropyBitReader` 与 `JpegHuffmanTable` 需 AOT 口径的工具链，当前 BDN 与诊断器无法 AOT 发布。

## 3. 解码数据流（三段）

| 段 | 职责 | 内存形态 |
|---|---|---|
| 1 解析 | 读容器头与段表，产出尺寸、色彩类型、压缩参数 | 只读输入，无分配；复杂容器用栈上 Plan 引用输入切片 |
| 2 解码 | 熵解码与反变换，产出中间表示（系数块或像素平面） | 条带缓冲，按行块滚动，不驻留整图 |
| 3 写出 | 色彩转换、采样率变换、写入目标缓冲 | 直写 `TryDecodeInto` 的目标，无中转 |

约束：段 2 与段 3 之间的中间表示默认不超过两行 MCU 高度。需要更大缓冲的能力（渐进式 JPEG 的整图系数、GIF 帧合成、TIFF 平铺块）必须在 ADR 登记缓冲上限与释放点，不得静默突破。

## 4. 编码数据流（三段）

| 段 | 职责 | 内存形态 |
|---|---|---|
| 1 规范化 | 输入 RGBA8 → 目标色彩空间/采样率 | 条带缓冲 |
| 2 变换 | DCT/LZW/滤波/量化 | 块级临时量，栈上 |
| 3 熵编码 | 位流写出 | 输出缓冲两段式：先算上界，再写 |

约束：段 3 的输出缓冲必须支持「容量不足时返回所需大小」的两段式调用。

## 5. 内存策略

| 机制 | 规则 |
|---|---|
| 小缓冲 | ≤ 1 MB 用 `ArrayPool<byte>.Shared`，租借必归还，禁止持有跨调用 |
| 大缓冲 | > 1 MB 用自管池，按档位分级（256 KB / 1 MB / 4 MB / 16 MB），池有上限与溢出信号 |
| 超池缓冲 | 超过最高档 16 MB 且无法条带化的缓冲（渐进式 JPEG 系数平面）走直分配，不经池；上限与释放点登记在 ADR-JPEG-PROG |
| 条带化 | 解码中间平面按行块滚动；编码输入按行块读取 |
| 零拷贝 | `TryDecodeInto` 直接写调用方缓冲；仅在采样率变换需要时使用行级临时量 |
| 池契约 | `PooledBuffer` 区分「请求长度」与「实际容量」，完整性判据用前者 |
| 禁止 | 热路径内的 LINQ、闭包捕获、装箱、`params` 数组、字符串拼接 |

## 6. 内核策略

| 项 | 规则 |
|---|---|
| SIMD 分档 | 标量基准路径 + `Vector256`（x64 主路径）+ `Vector128`（兼容与 ARM64）；不启用 AVX-512 |
| 批宽选择 | shuffle 类用 `Vector128`；比较/加载/算术类满 8 lane 用 `Vector256`；受通道数限制装不满的段（PNG 反滤波 bpp=4）用 `Vector128` |
| AOT 分派 | 内核选择用泛型特化或 `static readonly`，热循环内不用接口与虚调用 |
| 位流 | `ref struct` 读写器，状态用局部值变量传递，不经字段反复读写 |
| 内联 | 只在实测证明有效的点加 `AggressiveInlining`；热循环不允许存在仅转发的中间方法 |
| 栈 | 热方法体内禁止 `stackalloc`（会让整方法变动态栈帧）；需要时移入独立小方法 |
| 静态状态 | 静态状态必须线程安全且不承载调用间可观察语义；热循环内不读可变静态字段 |
| 分支 | 数据随机处用无分支写法；可预测处保留分支 |
| 禁止 | 反射、`dynamic`、运行时代码生成、指针链全面替换（按点实测裁决） |

## 7. 像素链路类型契约

原则：每段的类型由该段的数据域与并行度上限决定，不追统一宽度。链路里只允许在段边界转换一次，禁止 byte→int→byte 往返。

| 格式 | 解码链路类型流 | 编码链路类型流 | 依据 |
|---|---|---|---|
| JPEG | byte 流 → 系数 int32 → IDCT `Vector256<int>` → 平面 byte → 色彩 `Vector128<short>`（Q7）→ 上采样 `Vector256<ushort>`（16 lane） | RGBA byte → 采样 `Vector128<int>`/`<short>` → FDCT `Vector256<int>` → 系数容器 int32 | 系数与二趟 scratch 量程需 int32（int16 存储已实测净负）；IDCT Vector128 比 Vector256 慢 2.69×；Q7 是 int16 色彩通路的上限 |
| PNG | byte 流 → inflate byte（跨度入口，零拼接）→ 反滤波 `Vector128<short>`（bpp=4，一轮一像素）→ 目标 byte | byte → 行滤波 → zlib byte | 反滤波并行度上限等于通道数 4，256 位的 8 lane 装不满 |
| GIF | byte 索引 → LZW 串行 → 调色板 32 位查表 → 目标 byte | RGBA byte → 量化 → LZW → byte | 数据域 8 位，升 16 位只增流量 |
| WebP 无损 | 位流 → 8 位快表 → ARGB `uint` 累加器 → 逆变换同通道 SWAR → 输出 `Vector128` shuffle | RGBA byte → 预测/减绿 → 位流 | 单通道运算，SWAR 与 32 位累加器已覆盖 |
| WebP 有损 | 位流 → 布尔解码 → 系数 int（409×128=52352 超 int16）→ 标量紧凑 IDCT → YUV→RGBA `Vector256` | 已实现 internal 入口（ADR-026 M16；判据未达标前不声明 Lossy 能力位、选项与门面入口均 internal） | 系数上界超 int16；IDCT 向量化 0.48× 已证伪 |
| QOI / BMP / TGA / PBM | byte 或 uint 直读直写，操作码或行程分派 | 同上 | 8 位格式，链路内不设 16 位中间表示 |

## 8. 能力模型

### 8.1 CodecCapabilityTable

`src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs` 是能力矩阵的单一事实源。表按 `ImageFormat` 整数值索引（含 `Unknown` 占位行，行数以枚举为准），查表为数组索引。

```csharp
[Flags] internal enum DecodeCapability : ushort
{
    Info, Rgba8, Window, Depth16, Float32, Frames, Pages, Metadata, Orientation, Scale
}
[Flags] internal enum EncodeCapability : ushort
{
    Rgba8, Float32, Frames, Tiles, Lossy
}
internal readonly struct CodecEntry
{
    public readonly ImageFormat Format;
    public readonly DecodeCapability Decode;
    public readonly EncodeCapability Encode;
}
```

`Depth16` 是保留位，当前无格式声明：16 位源请求 16 位布局时门面返回 `UnsupportedFeature`，不做有损中转。

派生与校验：`dotnet tools/scripts/capability-matrix.cs --check` 校验 `docs/capability-matrix.md` 与代码表一致（`tools/scripts/verify.cs` 第 11 步）；`CapabilityTableTests` 校验表与门面行为一致（Rgba8/Float32 的成败、选项效果域、编码位）。

### 8.2 选项适用域

| 选项类别 | 字段 | 不适用时行为 |
|---|---|---|
| 约束类 | `MaxEdge`、`MaxPixels`、`MaxInputBytes` | 必须生效，所有入口一致 |
| 形态类 | `PixelFormat`、`ApplyOrientation`、`ScaleDenom` | 只对声明了对应能力位的格式生效；不生效时忽略，不报错 |

能力位的消费方式（B-3）：`Orientation` 位由门面消费，未声明时忽略开关且不走整图中转；`Scale` 位是文档位，行为由各 codec 自读选项。能力位声明必须与实现一致，由 `CapabilityTableTests` 校验。

## 9. 请求模型

解码请求是 `ImgCs.Core` 的 `DecodeRequest`（内部类型），承载两种输出域与五种范围。

| 组成 | 成员 | 说明 |
|---|---|---|
| 输入 | `Input` | 只读切片，无拷贝 |
| 模式 | `Mode` | `InfoOnly` / `DecodeInto` / `DecodeAllocate` |
| 输出域 | `Domain` | `Bytes8` / `Float32`（16 位布局走门面升位路径） |
| 目标 | `Destination`、`FloatDestination`、`FloatStride` | byte 与 float 两套视图 |
| 范围 | `RowStart`、`RowEnd` | 行窗口；区域与帧/页由门面换算 |

`TryPrepare`（byte 域）与 `TryPrepareFloat`（float 域）是唯一的校验与分配点，承担输入上限、尺寸上限、目标容量与分配。`DecodeResult` 的分配字段是 `byte[]` 与 `float[]` 两个引用字段的联合，零装箱。

## 10. 门面流水线

解码路径固定四步，全部在 `ImageCodec` 与 `FacadePost`：

```
1 Detect      FormatDetector.Detect(input)                      无分配
2 Check       CodecCapabilityTable.SupportsDecode(format, 需求能力)  不支持则零解析拒绝
3 Dispatch    static switch → XxxCodec.TryDecode(in DecodeRequest, out DecodeResult)
4 Post        FacadePost：布局转换 / EXIF 方向重排 / 区域裁剪
```

能力的判定规则：

| 请求 | 需求能力 |
|---|---|
| 读头 | `Info` |
| 整图 byte 域 | `Rgba8` |
| float 域 | `Float32`（另外走 `TryDecodeCoreFloat` 的按域路由） |
| 区域 + 整宽 | `Window`（仅 PNG 声明，走行窗口；其余格式整图解码后裁剪） |
| 多页 | `Pages` |
| 元数据 | `Metadata` |

门面保留静态 switch，不用函数指针表：门面每图调用一次，函数指针能省的分支在此量级可忽略。

## 11. 格式模块内部结构

每个格式项目按七类职责组织，按需实现：

| 位置 | 职责 | 必须 |
|---|---|---|
| `XxxCodec.cs` | 入口：`TryDecode(in DecodeRequest, out DecodeResult)`、`TryEncode(in EncodeRequest<T>, out EncodeResult)`、`GetMaxEncodedSize` | 是 |
| `XxxParser.cs` | 结构与头解析，产出栈上 Plan | 是 |
| `XxxDecoder.cs` | 解码主流程编排 | 解码格式 |
| `XxxEncoder.cs` | 编码主流程编排 | 编码格式 |
| `XxxFrameReader.cs` | 帧枚举与合成 | 多帧格式 |
| `XxxMetadata.cs` | 元数据块提取 | 有元数据的格式 |
| `XxxPlan.cs` / `XxxParser.cs` | 复杂容器计划（栈上，引用输入切片） | 复杂容器 |
| `Kernels/` | 一算法一文件，文件头 `kernel:` 与 `falsified:` | 有热内核的格式 |

单文件超过 400 行须在 `tools/file-size-baseline.txt` 登记，只许收敛。当前超限清单与逐文件行数由 `dotnet tools/scripts/file-size-check.cs` 输出，不在本文重复，避免文档与代码漂移。

各格式的现状：

| 项目 | 拆分状态 | 说明 |
|---|---|---|
| Png | 七职责齐全 | Parser / Decoder / Encoder / FrameReader / Metadata / Kernels |
| Jpeg | 类型边界加 partial 分片 | 入口、ZigZag、ComponentPlane、BitWriter 按类型拆出；progressive 按五区 partial 分片；Kernels 含 Upsample 与 ColorConvert 两组 |
| Webp | 类型边界加 partial 分片 | Vp8BoolDecoder、Vp8lBitReader、Vp8lHuffman 独立；Vp8Decoder 八分片；Vp8lDecoder 与 Vp8lEncoder 各六分片 |
| Tiff | 七职责 | Parser / Decoder / Codec / Metadata / LzwEncoder / Layout |
| Gif | 按职责分片（入口/解析/解码/编码等） | 已按编码与解码拆开（ADR-022 决策 11） |
| Bmp / Tga / Pbm / Qoi | 单文件 | 规模未触发拆分 |
| Icon | 五文件 | Parser / DibEntryDecoder / Encoder / AniParser / Types |
| Exr | 六文件 | Parser / Decoder / Encoder / Compression / Codec / Types |

### 11.1 Imaging 的双形态与布局契约

`ImgCs.Imaging` 的 12 项逐像素滤镜各有两份实现：`XxxRgba32` 是编译期常量偏移与 bpp 的快路径，`Xxx(..., layout)` 是按运行时布局取值的通用路径。入口按 `format == Rgba32` 分派一次。

双形态保留，模板化已证伪：以 `static abstract` 布局接口加泛型特化替代手写快路径的实验（`--kernel imaging-dualform`）显示，泛型版与运行时布局版同速，两者都比手写快路径慢（Grayscale 1.218 与 1.226，Brightness 1.112 与 1.103）。三版产物逐字节一致，说明差异来自 JIT 未把泛型常量传播到消除乘法与分支，不是语义问题（BL-138）。

复活条件：AOT 口径重测，或 JIT 对 `static abstract` 成员做常量传播。

28 个 `ImageOps` 入口统一收 `readonly ref struct ImageView`（像素 + 尺寸 + 步长 + 布局），布局从视图取，不再出现在独立参数位（ADR-023）。几何内核按 4 字节通道独立处理，接受 `Rgba32` 与 `Bgra32`；其它布局返回 `UnsupportedFeature`，不静默按 4 字节解释。`Quantize` 只接受 `Rgba32`（Wu 量化器按 RGBA 顺序取色）。`GetRotateSize` / `GetAffineSize` 只收尺寸，不读像素。

## 12. 错误处理

| 类别 | 语义 | 实现 |
|---|---|---|
| 输入不合法（截断、魔数错、参数越界） | 可恢复失败 | 返回 `false` 并写 `DecodeError` 枚举 |
| 编程错误（空引用、非法参数组合） | 抛异常 | `ArgumentNullException` / `ArgumentOutOfRangeException` |
| 资源不足（缓冲不够） | 可恢复失败，返回所需大小 | 返回 `false`，写 `EncodeError.DestinationTooSmall`，`bytesWritten` 带所需字节数 |
| 内部不变量破坏 | 抛异常，属缺陷 | `InvalidOperationException`，测试覆盖 |

禁止：吞异常返回默认值；用异常表达正常控制流。

选项的非法值按三层处理（ADR-027）：

1. **单字段值域**：在选项 `init` 抛 `ArgumentOutOfRangeException`，不进入编码器/处理入口。覆盖编码选项的 `JpegEncodeOptions.Quality`、`WebpLossyEncodeOptions.Quality`、`PngEncodeOptions.PaletteColors`、`TiffEncodeOptions.TileWidth`，以及 Imaging 的全部数值域选项（百分比、Gamma、Sigma、Opacity、BlockSize、MaxColors、角度）与各枚举字段的未定义值（``(TiffCompression)99`` 等）。
2. **跨字段或依赖尺寸的约束**：在入口返回错误码，因为单字段检查看不到其它字段与输入尺寸。例：`CurEncodeOptions` 的热点须落在图内、`TiffFloatEncodeOptions.Compression = Lzw` 在浮点域不支持、`TiffCodec` 对 LZW 之外的编码档位返回 `UnsupportedFeature`。
3. **枚举未定义值**：在 `init` 抛，与第一层同规则；已定义但当前不支持的取值（如浮点域 + LZW）走第二层。

规则判据：只看本属性即可判定的错误归 init；需要看其它属性或输入尺寸的归入口。

例外（B-1）：`DecodeOptions.PixelFormat` 的未定义值不在 init 抛，由入口返回 `UnsupportedFeature`。`PixelFormat` 是前向扩展枚举，旧库遇到新值应可恢复地拒绝；`PixelFormatExtensions.GetBytesPerPixel` 对未定义值返回 0，入口据此拒绝。该例外登记在 `arch-invariants` 的校验白名单里。

选项 struct 的默认值实现（B-10）：零值即默认的字段用普通字段（`bool`、默认 0 的数值）；非零默认用 nullable backing field 加 getter 兜底（如 `JpegEncodeOptions._quality`、`TiffEncodeOptions._tileWidth`）。

解码错误分类（`DecodeErrorExtensions`，调用方不必自己写 switch）：

| 错误值 | 分类 | 判据 |
|---|---|---|
| `InvalidSignature` | 输入错误 | 魔数不匹配任何已知格式 |
| `Truncated` | 输入错误 | 输入在结构声明完成前结束 |
| `InvalidData` | 输入错误 | 结构完整但内容非法 |
| `Incomplete` | 输入错误 | 头部可读但图像数据缺失或不足 |
| `DimensionTooLarge` | 资源错误 | 超过边长或像素总量限额 |
| `DestinationTooSmall` | 资源错误 | 调用方目标缓冲不足 |
| `UnsupportedFeature` | 能力边界 | 既非输入错误也非资源错误（格式合法但不支持） |

`IsInputError` 覆盖前四行，`IsResourceError` 覆盖第五、六行；`UnsupportedFeature` 与 `None` 两者都为 false。

### 12.1 三套错误枚举的数值约定

`DecodeError`、`EncodeError`、`ProcessingError` 是三个类型，但通用概念取同一数值（ADR-024）：`None = 0`、`InvalidData = 3`、`UnsupportedFeature = 4`、`DimensionTooLarge = 5`、`DestinationTooSmall = 6`、`InvalidArgument = 8`。层专属值追加在其后（`InvalidSignature = 1`、`Truncated = 2`、`Incomplete = 7`、`CannotEncode = 9`）。跨层日志与错误映射可以按数值归并。

### 12.2 能力缺失的语义

只读查询入口不因「格式没有该能力」失败：`TryReadPageCount` 对单页格式返回 1，`TryEnumerateFrames` 对静态图返回单帧，`TryReadMetadata` 对无元数据格式返回空快照，`TryReadInfo` 对多页 TIFF 返回第 0 页头信息（ADR-036）。转换类入口（`TryDecode`、`TryDecodePage`）维持 `UnsupportedFeature`；显式取首图走 `TryDecodeFirstFrame`。

## 13. 扩展点：新增一个格式

1. `docs/format-scope.md` 矩阵补行。
2. 新建 `ImgCs.Codecs.Xxx` 项目，引用 Core 与 Abstractions。
3. 实现 `XxxCodec` 入口与 Parser / Decoder / Encoder，内核放 `Kernels/` 并加文件头登记。
4. 在 `CodecCapabilityTable` 补一行。
5. 门面格式识别与分发（`FormatDetector` 与分派 switch）。
6. 接入基准工程，`perf-thresholds.md` 补行。
7. 写能力矩阵测试与截断/畸形用例。

缺任一步视为未完成，不计入完成度。

## 14. 内核治理

`src/**/Kernels/*.cs` 每个文件头必须有两行登记：

```csharp
// kernel: jpeg.fdct
// falsified: BL-21 BL-32 BL-37 BL-69
```

- `kernel` 形如 `格式.段[.子段]`，全库唯一。同一内核的多个分片各自登记独立标识（例如 `jpeg.upsample` 与 `jpeg.colortransform`）。
- `falsified` 是该内核已实测过的死路与下界编号，空格分隔；没有记录写 `none`。
- 编号单一事实源是 `perf-falsified-index.json`。`dotnet tools/scripts/kernel-index.cs` 生成 `docs/kernel-registry.md`；`--check` 校验文件头合法、编号可查、登记表与源码一致。

目的：改内核前先看文件头，「这条路试过吗」从翻台账变成看代码。

## 15. 验证体系

| 编号 | 载体 | 拦什么 |
|---|---|---|
| V1 | `tests/ImgCs.Tests/Conformance/FacadeContractTests.cs`：枚举驱动全格式往返（格式数以能力表为准） | 门面任一分派漏改、能力表与枚举不一致 |
| V2 | 同上 `AssertProductFitsDeclaredBound` 驱动的 `*_ProductFitsDeclaredBound` 用例：产物 ≤ `GetMaxEncodedSize`，少一字节必须失败 | 上界公式失效 |
| V3 | `Conformance/ParallelDeterminismTests.cs`：8 线程并发编解码，产物与像素逐字节等于串行 | 非 `[ThreadStatic]` 的可变静态状态、池的重复归还与别名 |
| V4 | `Capability/CapabilityTableTests.cs`：表与门面行为一致 | 能力声明漂移 |
| V5 | `tools/scripts/kernel-index.cs --check` | 内核无登记、台账与代码脱钩 |
| V6 | `tools/scripts/mutation-replay.cs`：按清单注入源码变异、跑测试、判 killed/survived（快速回归）；`stryker-config.json`：Stryker.NET 5.2.0 + `test-runner: mtp` 做完整变异分析 | 门禁本身失效（测试抓不住坏实现）。清单 `tools/mutation-replay.json`，调查与版本历史见 `docs/design/mutation-testing-2026-12-03.md` |

V1 的覆盖边界：只用本库编码器产流，验证自洽；外部流与畸形输入由 `Conformance/ExternalCorpusTests` 与 `Robustness/` 独立覆盖，两者互不替代。

周期审查两项，按月与 `agents-md-reality-check` 同批执行：

| 编号 | 审查项 | 判据 |
|---|---|---|
| R1 | 公开面形态一致性 | 每个编码入口有对应上界入口；每个解码域有对应 `Into` 变体；偏差登记原因 |
| R2 | 文档-契约三方对齐 | `README`、`format-scope.md`、`requirements.md` 的入口名与 `PublicAPI.Shipped.txt` 逐一对齐 |

`tools/scripts/verify.cs` 全量检查（步数以脚本步骤输出为准）：构建、测试、架构测试、AOT 发布与探针、EPSL 对账、bench 自检、名称扫描、内核登记、诊断门禁、公开 API 门禁、能力矩阵、文件规模、命名、架构不变量、跨平台构建（linux-arm64 发布，校验产物 PE Machine 为 ARM64；NFR-06）、文档符号存在性（`tools/scripts/doc-symbol-check.cs`，文档里的本库类型与成员名必须在源码中有定义，含代码块静态调用）、包面（`tools/scripts/pack-check.cs`，`dotnet pack` 恰好三个入口包）、变异回放、判定批有效性、错误模型一致性（`tools/scripts/error-model-check.cs`，三套错误枚举通用概念同数值）、阈值分布一致性（`tools/scripts/threshold-tally.cs`，§7 声明的四态分布与表格实测一致）。

架构不变量门禁（`tools/scripts/arch-invariants.cs`）查四件事，补齐其它门禁之外的空缺：

| 检查 | 判据 |
|---|---|
| codec 入口签名 | 所有 `TryDecode(in DecodeRequest, out DecodeResult)` 签名一致；容器格式（Icon）白名单 |
| 门面参数上限 | `ImageCodec` 的公开方法参数不超过 8 个 |
| 请求结构稳定 | `DecodeRequest` 字段只增不改，删除或改名即红 |
| 能力表覆盖 | 表条目与 `ImageFormat` 非 Unknown 值一一对应 |

## 16. 诊断代码规范

诊断（段归因、分布统计、快照导出）只在基准工程探针里消费；生产路径必须零分配、零计时。

| 规则 | 载体 |
|---|---|
| 计时器只在开启时创建：`Diagnostics.Timing ? Stopwatch.StartNew() : null`，或用 `PhaseTrace ? GetTimestamp() : 0` 加取时函数 | `tools/scripts/diagnostic-guard.cs`（`verify` 第 9 步，fail-closed） |
| 诊断字段只在 `PhaseTrace`/`Timing` 为真时写入 | 代码评审（`diagnostic-guard` 只机械检查 Stopwatch 字面量，不覆盖字段写入） |
| 段归因命令执行前统一置 `Diagnostics.Timing = true` | bench 的 `--kernel` 入口 |

原先 `GifCodec` 的 `phaseWatch` 是无条件计时的白名单例外，2026-12-02 随量化代码拆入 `Quantizer.cs` 时改为 `PhaseTrace` 门控，例外已消除。

段归因数值（各格式的 `LastPhaseMs`、PNG 的滤波直方图与 pass 耗时、CRC 段耗时等）声明为 `[ThreadStatic]`，与 `Timing` 开关同粒度，并行解码开启诊断时互不干扰。探针专用的深层直方图（Vp8 概率/子模式统计、token 分布等）仍为全局字段，只在单线程探针中读写。改为 ref struct 传递会让所有 codec 方法签名多一个参数，代价大于收益。

## 17. 优化验证一条命令

```bash
dotnet tools/scripts/ab-verify.cs --kernel jpeg-fdct --baseline HEAD~1
```

口径：基线侧用 `git worktree` 检出并独立构建，24 轮交替（偶数轮基线先跑、奇数轮当前先跑），取末 6 轮中位；噪声带取两侧末 6 轮相对半极差与 2% 噪声门的大者，比值落在带内判「不可判定」。

输出两栏：段级（`--kernel` 探针）与端到端（`--e2e <格式>`，`--quick` 口径，只报方向，不进 `perf-thresholds.md` 判定表）。`--calibrate` 用已确认的正收益改动验证工具能测出方向。

## 18. ADR 索引

| 编号 | 决策 |
|---|---|
| ADR-001 | 分层形态与依赖方向 |
| ADR-002 | SIMD 分档：标量 + Vector256 主路径 + Vector128 兼容，不启用 AVX-512 |
| ADR-003 | 内存策略：两级池 + 条带化 + 零拷贝边界 |
| ADR-004 | 测量形态：多实现对同一语料同轮采集（2026-11-19 对照体系退役，见 ADR-008） |
| ADR-005 | 有损变换用整数实现，确定性承诺跨平台逐字节 |
| ADR-006 | 首版用 BCL 压缩封装，inflate 段预登记结构下限 |
| ADR-007 | 公开 API 契约：静态门面、解码直写、两段式编码、选项一次解析 |
| ADR-008 | 对照体系退役：性能对比唯一基准为 `bench/baselines/` 外部基线表 |
| ADR-009 | 架构 v2：保留 switch 加枚举契约测试、Core 边界只做文档标注、新增内核登记与 `ab-verify` |
| ADR-010 | 约束内的极致化目标：增量公开 API、先证据后改造、条件能力默认关闭 |
| ADR-011 | 统一标准 API：移除兼容层、强类型编码入口、内部请求/结果收敛 |
| ADR-012 | ICO/CUR/ANI 图标容器：PNG 条目复用、DIB 独立解码、ANI 首帧 |
| ADR-013 | 图像处理层 ImgCs.Imaging：Q16 定点两趟重采样、alpha 独立通道 |
| ADR-014 | EXR 编解码：scanline RGBA half/float、NONE/RLE/ZIPS/ZIP、专用浮点 API |
| ADR-015 | WebP 有损编码：最小关键帧 VP8 编码器 spike；PSNR/耗时达标、体积未达 |
| ADR-016 | 8 位解码布局 PixelFormat、Imaging 最小滤镜集、TIFF 平铺编码与浮点、PNG 有损调色板 |
| ADR-017 | Imaging 通用化：新建 Primitives 层解耦 Core、滤镜支持 5 种像素布局、滤镜集扩到 17 项 |
| ADR-018 | 元数据透传、16 位输出布局、Imaging 层 SIMD 化、PNG 按需行窗口区域解码 |
| ADR-019 | 流式 I/O 入口、动画帧枚举、JPEG 1/8 DCT 缩放、TIFF 多页 |
| ADR-020 | JPEG 缩放补全（4:2:0 与 1/2、1/4 档）、BigTIFF 解码 |
| ADR-021 | API 面收敛：浮点入口统一为 Float 后缀、删除 `TryEncodeStream`、方向语义只对 JPEG |
| ADR-022 | 架构 v3：能力表单一事实源、请求三输出域、后处理收敛、七职责与固定门禁 |
| ADR-023 | 像素视图统一与几何布局契约：`ImageView`、Bgra32 接受面、Quantize 限 Rgba32 |
| ADR-024 | 错误模型数值统一与能力缺失语义：通用概念同数值、查询入口降级 |
| ADR-025 | API 面修剪与命名收敛：删除 `ResizeMode.Pad`，压缩档位与字节计数两项改名为 `PngCompressionLevel` 与 `Rgba8ByteCount`，图标源校验共用 |
| ADR-026 | WebP 有损编码产品化：判据单列（体积中位 ≤1.30 / 最差 ≤1.40、PSNR ≤0.5 dB、耗时 ≤3×）；2026-12-06 发布裁决提前公开；2026-12-07 阶段 2-4（环路滤波、系数概率更新、质量映射）后 q75 主判据全过 |
| ADR-027 | v1 架构终态与冻结：四层依赖、五项裁决、struct 布局基线化、长期不做清单、五条冻结不变量 |
| ADR-028 | WebP 无损专利风险处置：保留实现、MIT 只授版权、源码分发、商业发行前另行确认 |
| ADR-029 | EXR tiled 解码：单 level、四种压缩复用、只解不编、多级 tiled 拒绝 |
| ADR-030 | GIF 动画编码：帧序列入口 `TryEncodeGifFrames`、整画布帧 + 局部调色板、disposal=2、不做帧差 |
| ADR-031 | APNG 与动画 WebP 帧编码：整画布帧、复用静态编码器、单帧退化、容量上界 |
| ADR-032 | 动画信息查询与错误语义：`TryReadAnimationInfo`、GIF/APNG/WebP 帧数与循环、ANMF 的 Info/Decode 分流 |
| ADR-033 | CMYK/YCCK JPEG 解码：APP14 transform、乘性 CMYK 转换、ICC 只透传 |
| ADR-034 | JPEG 4:2:0 色度质量处置：行业同档实测与 45 dB 判据不可达的裁决 |
| ADR-035 | 对照实现包按需下载与动态注入：包引用不随源码上传，构建前从 NuGet 下载并注入 |
| ADR-036 | TIFF Orientation 开放、首帧统一入口 `TryDecodeFirstFrame` 与多页 `TryReadInfo` 降级 |
| ADR-037 | 浮点 TIFF 方向、TIFF 16 位直出与流式 Identify `TryReadInfoStream` |
| ADR-JPEG-PROG | 渐进式 JPEG 的系数缓冲形态与上限 |
| ADR-PNG-FILTER | PNG 编码滤波自适应策略 |
| ADR-GIF-QUANT | GIF 编码的 256 色中位切分量化 |
| ADR-TGA-32-33 | TGA 类型 32/33 首版显式拒绝与复活条件 |

全量索引与待立项决策见 `docs/decisions/README.md`。
