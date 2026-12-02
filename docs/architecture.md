# 架构方案

> 本文件定义分层、数据流、内存与内核策略。每条架构选择在 `docs/decisions/` 有对应 ADR。
> 架构判据来自两条：这条选择是否减少总工作量，以及它是否让热点路径变短。

## 1. 设计原则（按影响排序）

| 序 | 原则 | 落地方式 |
|---|---|---|
| 1 | 数据流决定性能上限 | 先定解码三段与编码三段的缓冲策略，再写算法 |
| 2 | 热点路径零中间层 | 每个热循环内不得有仅做转发的方法调用；中间层在实测证明有收益时才保留 |
| 3 | 内存形态先于指令优化 | 条带化、池化、零拷贝边界先做；SIMD 宽度与内联后做 |
| 4 | 可测量才可优化 | 每个格式接入基准工程与分项阈值，不测的格式不优化 |
| 5 | 内核按数据通路分组，不按格式分组 | JPEG 与 WebP 有损共用色彩转换与上采样内核 |
| 6 | AOT 是默认发布形态 | 分派用静态或泛型特化，热路径无接口分派；每批用 AOT 产物验收，JIT 只作迭代对照 |

## 2. 项目分层

```
src/
├── ImgCs.Abstractions/     公共契约：格式枚举、错误码、选项基类、像素格式
├── ImgCs.Primitives/       最小原语：缓冲池、颜色量化、像素布局推导（全 internal）
├── ImgCs.Core/             跨格式共享内核：位流、Huffman、Deflate 封装、色彩、SIMD 基元
├── ImgCs.Codecs.Jpeg/      JPEG 编解码
├── ImgCs.Codecs.Png/       PNG 编解码
├── ImgCs.Codecs.Gif/       GIF 编解码
├── ImgCs.Codecs.Bmp/       BMP 编解码（含 ICO/CUR 头部识别，不做解码）
├── ImgCs.Codecs.Tiff/      TIFF 编解码
├── ImgCs.Codecs.Webp/      WebP 编解码
├── ImgCs.Codecs.Qoi/       QOI 编解码
├── ImgCs.Codecs.Tga/       TGA 编解码
├── ImgCs.Codecs.Pbm/       PBM/PGM/PPM 编解码
├── ImgCs.Codecs.Icon/      ICO/CUR/ANI 图标容器（内嵌 PNG 与 DIB）
├── ImgCs.Codecs.Exr/       OpenEXR scanline 浮点 HDR 编解码
├── ImgCs.Imaging/          图像处理层：缩放/裁剪/Pad/旋转翻转/缩略图/滤镜（上层可选模块）
└── ImgCs/                  门面：格式识别、分发、统一 API
```

依赖方向严格单向：`ImgCs` → `Codecs.*` → `Core` → `Primitives` → `Abstractions`。同层 Codecs 之间零引用，需要共享时下沉到 Core。`ImgCs.Imaging` 是上层可选模块，只依赖 Core、Primitives 与 Abstractions；Core 与 Codecs 不得反向引用它（ADR-013、ADR-017）。

### 2.1 Core 的定位与两处已知妥协

`ImgCs.Primitives` 是更小的一层：只放与格式无关、且 Imaging 也需要的最小原语（缓冲池、颜色量化、像素布局推导），全部 `internal`，经 `InternalsVisibleTo` 对外。拆出它的直接动机是让「只想要图像处理」的消费者不必连带引入编解码代码（ADR-017）。

`ImgCs.Core` 是**平台无关的共享原语**层：像素操作、位流、校验和、压缩封装与 SIMD 基元。一个类型留在 Core 还是迁回格式项目，按**语义**判断，不按当前引用计数判断——引用计数会把通用原语误迁，等第二个消费者出现再迁回，规则本身制造抖动（ADR-009 决策 2）。

| Core 类型 | 行数 | 引用面（2026-11-27 实测） | 语义归属 |
|---|---:|---|---|
| `PixelOps` | 583 | 8 个 Codec 文件 | 跨格式共用，合法 |
| `ZlibCompressor` | 115 | Png、Tiff | 跨格式共用，合法 |
| `Crc32` | 241 | 仅 Png 3 处 | 通用校验原语（PNG/GZIP/ZIP 同族算法），不属 PNG |
| `JpegHuffmanTable` | 214 | 仅 Jpeg | JPEG 语义，**已知妥协** |
| `EntropyBitReader` | 165 | 仅 Jpeg | JPEG 语义，**已知妥协** |

`BufferPool` 与 `WuQuantizer` 已于 ADR-017 迁至 `ImgCs.Primitives`：它们的消费者横跨 Core、Codecs 与 Imaging 三层，语义上不属于任何编解码格式。

后两处妥协有实测依据：把这两个类型迁回 Jpeg 程序集后，背靠背四批 A/B 显示渐进式解码变慢 1 至 2 ms，迁移已回滚（`perf-falsified-index.json` 的 BL-42）。复活条件是「判定形态改为 AOT 时重测」，JIT 口径下不再尝试；按「语义正确」重提迁移前先读 ADR-009 决策 2 与 BL-42。

## 3. 解码数据流（三段）

| 段 | 职责 | 内存形态 |
|---|---|---|
| 1 解析 | 读容器头与段表，产出尺寸、色彩类型、压缩参数 | 只读输入，无分配 |
| 2 解码 | 熵解码与反变换，产出中间表示（系数块或像素平面） | 条带缓冲，按行块滚动，不驻留整图 |
| 3 写出 | 色彩转换、采样率变换、写入目标缓冲 | 直写 `TryDecodeInto` 的目标，无中转 |

约束：段 2 与段 3 之间的中间表示默认不超过两行 MCU 高度。需要更大缓冲的能力（渐进式 JPEG 的整图系数、GIF 帧合成、TIFF 平铺块）必须在 ADR 登记缓冲上限与释放点，不得静默突破。

## 4. 编码数据流（三段）

| 段 | 职责 | 内存形态 |
|---|---|---|
| 1 规范化 | 输入 RGBA8 → 目标色彩空间/采样率 | 条带缓冲 |
| 2 变换 | DCT/LZW/滤波/量化 | 块级临时量，栈上 |
| 3 熵编码 | 位流写出 | 输出缓冲两段式：先算上界，再写 |

约束：段 3 的输出缓冲必须支持"容量不足时返回所需大小"的两段式调用。

## 5. 内存策略

| 机制 | 规则 |
|---|---|
| 小缓冲 | ≤ 1 MB 用 `ArrayPool<byte>.Shared`，租借必归还，禁止持有跨调用 |
| 大缓冲 | > 1 MB 用自管池，按档位分级（256 KB / 1 MB / 4 MB / 16 MB），池有上限与溢出信号 |
| 超池缓冲 | 超过最高档 16 MB 且无法条带化的缓冲（渐进式 JPEG 系数平面）走直分配，不经池；每次使用须在 ADR 登记上限与释放点 |
| 条带化 | 解码中间平面按行块滚动；编码输入按行块读取 |
| 零拷贝 | `TryDecodeInto` 直接写调用方缓冲；仅在采样率变换需要时使用行级临时量 |
| 禁止 | 热路径内的 LINQ、闭包捕获、装箱、`params` 数组、字符串拼接 |

## 6. 内核策略

| 项 | 规则 |
|---|---|
| SIMD 分档 | 标量基准路径 + `Vector256`（x64 主路径）+ `Vector128`（兼容与 ARM64）；不启用 AVX-512 |
| AOT 分派 | 内核选择用泛型特化或 `static readonly`，热循环内不用接口与虚调用；内联决策以 AOT 实测为准，JIT 反汇编只作参考 |
| 位流 | `ref struct` 读写器，状态用局部值变量传递，不经字段反复读写 |
| 内联 | 只在实测证明有效的点加 `AggressiveInlining`；热循环不允许存在仅转发的中间方法 |
| 栈 | 热方法体内禁止 `stackalloc`（会让整方法变动态栈帧）；需要时移入独立小方法 |
| 静态状态 | 静态状态必须线程安全且不承载调用间可观察语义；热循环内不读可变静态字段；开关使用 `static readonly` 或泛型特化 |
| 分支 | 数据随机处用无分支写法；可预测处保留分支 |
| 禁止 | 反射、`dynamic`、运行时代码生成、指针链全面替换（按点实测裁决） |

### 6.1 像素链路类型契约（2026-11-27 建）

原则：每段的类型由该段的数据域与并行度上限决定，不追统一宽度。链路里只允许在段边界转换一次，禁止 byte→int→byte 往返。

| 格式 | 解码链路类型流 | 编码链路类型流 | 依据 |
|---|---|---|---|
| JPEG | byte 流 → 系数 int32 → IDCT `Vector256<int>` → 平面 byte → 色彩 `Vector128<short>`（Q7）→ 上采样 `Vector256<ushort>`（16 lane） | RGBA byte → 采样 `Vector128<int>`/`<short>` → FDCT `Vector256<int>` → 系数容器 int16 | 系数与二趟 scratch 量程需 int32（int16 存储已实测净负）；IDCT Vector128 比 Vector256 慢 2.69×；Q7 是 int16 色彩通路的上限 |
| PNG | byte 流 → inflate byte（跨度入口，零拼接）→ 反滤波 `Vector128<short>`（bpp=4，一轮一像素）→ 目标 byte | byte → 行滤波 → zlib byte | 反滤波并行度上限等于通道数 4，256 位的 8 lane 装不满；128 位是该段唯一正确宽度 |
| GIF | byte 索引 → LZW 串行 → 调色板 32 位查表 → 目标 byte | RGBA byte → 量化 → LZW → byte | 数据域 8 位，升 16 位只增流量 |
| WebP 无损 | 位流 → 8 位快表 → ARGB `uint` 累加器 → 逆变换同通道 SWAR → 输出 `Vector128` shuffle | RGBA byte → 预测/减绿 → 位流 | 单通道运算，SWAR 与 32 位累加器已覆盖 |
| WebP 有损 | 位流 → 布尔解码 → 系数 int（409×128=52352 超 int16）→ 标量紧凑 IDCT → YUV→RGBA `Vector256` | 首版不做（D-07） | 系数上界超 int16；IDCT 向量化 0.48× 已证伪 |
| QOI / BMP / TGA / PBM | byte 或 uint 直读直写，操作码或行程分派 | 同上 | 8 位格式，链路内不设 16 位中间表示 |

宽度选择规则：满 8 lane 的吞吐段用 `Vector256`；受通道数限制装不满的段（PNG 反滤波 bpp=4）用 `Vector128`；16 位段优先 `Vector128<short>` 走单泵通路。全链路统一 `Vector128<ushort>` 在 QOI alpha 扫描（0.267 对 0.131 ms）与 JPEG IDCT（1.042 对 0.388 ms）两处有实测反证，不采纳。

## 6.2 解码限界（2026-12-01，ADR-011）

`DecodeOptions` 是唯一公开安全上限类型，以 `readonly struct` 承载 `MaxEdge`、`MaxPixels`、`MaxInputBytes`。`default` 与 `DecodeOptions.Default` 都等价于项目硬上限。

- `TryReadInfo`、`TryDecodeInto`、`TryDecode` 只保留带 `in DecodeOptions options = default` 的标准签名。
- 九格式统一接收栈上 `DecodeRequest`，解析一次头部后由 `TryPrepare` 校验输入、尺寸与目标容量。
- 分配型解码在同一格式入口内完成解析、分配与解码，不再先读头再调用第二入口。
- 源与目标容量校验分别由 `SourceGuard` / `DestinationGuard` 负责，末行不计 stride 填充。
- 核心 API 不提供 Stream 适配、能力查询、默认选项工厂或旧重载。

## 6.3 解析计划与诊断（2026-12-01，ADR-011）

- BMP、TGA、GIF 与 WebP 容器头改为值类型，解析不再分配 Header 对象；GIF 全局调色板直接引用输入切片。
- PNG `PngPlan` 与 TIFF `TiffPlan` 使用栈上计划，调色板、透明块、条带、平铺与色图直接引用输入；PNG 多 IDAT 段按块遍历喂给 inflate。
- VP8 有损输入仍保留整份拷贝。零拷贝尝试要求把布尔解码器改为 `ref struct`，触发跨调用链转义限制；该深水区改动已回退，不与 API 迁移混提交。
- 生产环境实验开关已移除；VP8L 失败原因改为类型化枚举。基准仍保留内部诊断字段用于 A/B 与段归因，写入受既有诊断开关控制。

## 7. 格式模块内部结构

| 项 | 规则 |
|---|---|
| 入口 | 每个格式只暴露 `XxxCodec` 的 `TryDecode(in DecodeRequest, out DecodeResult)` / `TryEncode(in EncodeRequest<TConfig>, out EncodeResult)` / `GetMaxEncodedSize`；不保留标量参数旧入口 |
| 拆分阈值 | 单文件超过 150 行且承担两类以上职责时才拆；拆出的文件按职责命名，不按层建空壳 |
| 双流形态 | 有损与无损走不同子流的格式（WebP 的 VP8/VP8L）按子流开子目录 |
| 内核 | `Kernels/` 一算法一文件，文件头登记 `kernel:` 与 `falsified:`（见第 11 节） |
| 编排 | 解码与编码主流程文件只做流程编排；具体算法留在 `Kernels/` 并对热路径加内联 |

已知例外：`GifCodec.cs` 含编解码、LZW 与量化四类且带多组诊断字段，属真职责混合；负责人 2026-11-26 裁决只改文档不重排（ADR-009 决策 4）。保留意见：GIF 量化段与 LZW 段优化时需要独立定位，文件内区域划分的成本高于文件边界；若 GIF 编码进入优化轮，先复查拆分。

## 8. 错误处理

| 类别 | 语义 | 实现 |
|---|---|---|
| 输入不合法（截断、魔数错、参数越界） | 可恢复失败 | 返回 `false` 并写 `DecodeError` 枚举 |
| 编程错误（空引用、非法参数组合） | 抛异常 | `ArgumentNullException` / `ArgumentOutOfRangeException` |
| 资源不足（缓冲不够） | 可恢复失败，返回所需大小 | `EncodeRequirement` 结构 |
| 内部不变量破坏 | 抛异常，属缺陷 | `InvalidOperationException`，并在测试中覆盖 |

禁止：吞异常返回默认值；用异常表达正常控制流。

## 9. 扩展点：新增一个格式的接入清单

1. `docs/format-scope.md` 矩阵补行。
2. 新建 `ImgCs.Codecs.Xxx` 项目，引用 Core 与 Abstractions。
3. 实现 `XxxCodec` 入口与内部 Parser / Decoder / Encoder；内核放 `Kernels/` 并按第 10 节加文件头登记。
4. 接入门面的格式识别与分发。
5. 接入基准工程，并在 `perf-thresholds.md` 补行。
6. 写能力矩阵测试与截断/畸形用例。

缺任一步视为未完成，不计入完成度。

## 10. 内核治理

`src/**/Kernels/*.cs` 每个文件头必须有两行登记：

```csharp
// kernel: jpeg.fdct
// falsified: BL-21 BL-32 BL-37 BL-69
```

- `kernel` 形如 `格式.段[.子段]`，全库唯一。
- `falsified` 是该内核已实测过的死路与下界编号，空格分隔；没有记录写 `none`。
- 编号单一事实源是 `perf-falsified-index.json`。`node tools/kernel-index.mjs` 生成 `docs/kernel-registry.md`；`node tools/kernel-index.mjs --check` 校验文件头合法、编号可查、登记表与源码一致（接入 `tools/verify.sh`）。
- 目的：改内核前先看文件头，「这条路试过吗」从翻台账变成看代码。

## 11. 验证体系

| 编号 | 载体 | 拦什么 |
|---|---|---|
| V1 | `tests/ImgCs.Tests/FacadeContractTests.cs`：枚举驱动 12 格式往返（ANI 只解不编；编码 → 检测 → 读头 → 解码） | 门面任一分派漏改、能力表与枚举不一致 |
| V2 | 同上 `ProductFitsDeclaredBound`：每格式 × 每选项，产物 ≤ `GetMaxEncodedSize`，少一字节必须失败 | 上界公式失效（现状余量 12 倍以上，这条把余量做成断言） |
| V3 | `tests/ImgCs.Tests/ParallelDeterminismTests.cs`：8 线程并发编解码，产物与像素逐字节等于串行 | 非 `[ThreadStatic]` 的可变静态状态、池的重复归还与别名 |
| V5 | `tools/kernel-index.mjs --check` | 内核无登记、台账与代码脱钩 |

V1 的覆盖边界：只用本库编码器产流，验证自洽；外部流与畸形输入由 `ExternalCorpusTests` 与 `RobustnessTests` 独立覆盖，两者互不替代。

V3 的实际收获：首轮跑出了 PBM 编码在上界不足路径上的**重复归还**（同一数组两次进 `ArrayPool`，随后被两个并发租借者同时持有），已修（`PbmCodec.TryEncode`）。ADR-009 原文「V3 风险已否证、不需要改动即可通过」的判断不成立，修正记录见该 ADR 第 14 节。

## 12. 优化验证一条命令

```bash
node tools/ab-verify.mjs --kernel jpeg-fdct --baseline HEAD~1
```

口径：基线侧用 `git worktree` 检出并独立构建，24 轮交替（偶数轮基线先跑、奇数轮当前先跑），取末 6 轮中位；噪声带取两侧末 6 轮相对半极差与 2% 噪声门的大者，比值落在带内直接判「不可判定」，不给方向。

输出两栏：段级（`--kernel` 探针）与端到端（`--e2e <格式>`，`--quick` 口径，只报方向，不进 `perf-thresholds.md` 判定表）。`--calibrate` 用已确认的正收益改动（CRC32 去边界检查）验证工具能测出方向。

一处与 ADR-009 决策 5 的偏差：ADR 写「同进程交替」，但两份构建是同名程序集，同一进程无法并存加载；实现退一步用**同一批次内进程级交替**（perf-test-system v2 的既定做法），跨批漂移由交替顺序与末 6 轮中位控制。需要真正的同进程两实现对照时，用 bench 里已有的 `--kernel *-ab` 沙盒。

## 13. ADR 索引

| 编号 | 决策 |
|---|---|
| ADR-001 | 分层形态与依赖方向 |
| ADR-002 | SIMD 分档：标量 + Vector256 主路径 + Vector128 兼容，不启用 AVX-512 |
| ADR-003 | 内存策略：两级池 + 条带化 + 零拷贝边界 |
| ADR-004 | 测量形态：多实现对同一语料同轮采集（2026-11-19 对照体系退役，见 ADR-008） |
| ADR-005 | 有损变换用整数实现，确定性承诺跨平台逐字节 |
| ADR-006 | 首版用 BCL 压缩封装，inflate 段预登记结构下限 |
| ADR-007 | 公开 API 契约：静态门面、解码直写、两段式编码、选项一次解析 |
| ADR-008 | 对照体系退役：性能对比唯一基准为 bench/baselines/ 外部基线表 |
| ADR-009 | 架构 v2：保留 switch 加枚举契约测试、Core 边界只做文档标注、API 只加 Stream 两入口；新增内核登记（第 10 节）与优化验证一条命令（第 12 节） |
| ADR-010 | 约束内的极致化目标：增量公开 API、先证据后改造、条件能力默认关闭 |
| ADR-011 | 统一标准 API：移除兼容层、强类型编码入口、内部请求/结果收敛 |
| ADR-012 | ICO/CUR/ANI 图标容器：PNG 条目复用、DIB 独立解码、ANI 首帧 |
| ADR-013 | 图像处理层 ImgCs.Imaging：Q16 定点两趟重采样、alpha 独立通道 |
| ADR-014 | EXR 编解码：scanline RGBA half/float、NONE/RLE/ZIPS/ZIP、专用浮点 API |
| ADR-015 | WebP 有损编码：最小关键帧 VP8 编码器（I16-only）spike；PSNR/耗时达标、体积未达 |
| ADR-016 | 重开 DG-05 四项：8 位解码布局 PixelFormat、Imaging 最小滤镜集、TIFF 平铺编码与浮点专用 API、PNG 有损调色板 |
| ADR-017 | Imaging 通用化：新建 Primitives 层解耦 Core、滤镜支持 5 种像素布局、滤镜集扩到 17 项（含卷积与合成） |
| ADR-018 | 元数据透传（ICC/EXIF/XMP + Orientation）、16 位输出布局、Imaging 层 SIMD 化、PNG 按需行窗口区域解码 |
| ADR-019 | 流式 I/O 入口、动画帧枚举（GIF/WebP/APNG）、JPEG 1/8 DCT 缩放、TIFF 多页 |
| ADR-020 | JPEG 缩放补全（4:2:0 与 1/2、1/4 档，缩减 IDCT）、BigTIFF 解码 |
| ADR-021 | API 面收敛：浮点入口统一为 Float 后缀、删除 `TryEncodeStream`、方向语义只对 JPEG、区域坐标按输出坐标系 |
| ADR-022 | 架构 v3 提案：能力表单一事实源、统一解码 `DecodeJob`、16 位直写、固定文件职责、SharedSource 按需启用。设计见 `docs/architecture-v3.md`，未生效 |
| ADR-JPEG-PROG | 渐进式 JPEG 整图系数缓冲：上限 256 MB、释放点与超池登记 |
| ADR-TGA-32-33 | TGA 类型 32/33 首版显式拒绝与复活条件 |
| ADR-PNG-FILTER | PNG 编码逐行自适应滤波（选滤波类型） |
| ADR-GIF-QUANT | GIF 编码 256 色调色板量化 |

全量索引与待立项决策见 `docs/decisions/README.md`。

## 14. 诊断代码规范（2026-12-01 建）

诊断（段归因、分布统计、快照导出）只在基准工程探针里消费；生产路径必须零分配、零计时。

| 规则 | 载体 |
|---|---|
| 计时器只在开启时创建：`Diagnostics.Timing ? Stopwatch.StartNew() : null`，关闭态不分配对象 | `tools/diagnostic-guard.mjs`（verify.sh 第 9 步，fail-closed） |
| 诊断字段（`LastPhaseMs`、`FilterHistogram`、`MbBitsLog` 等）只在 `Diagnostics.Timing` 为真时写入 | 同上 |
| 段归因命令在执行前统一置 `Diagnostics.Timing = true`（bench Program.cs 的 `--kernel` 入口） | bench |
| 例外：`GifCodec` 的 `phaseWatch` 无条件计时，随 ADR-009 §6 的 GIF 例外在编码进入优化轮时处理 | diagnostic-guard 白名单 |

已知内部命名项（非缺陷，记录以免重复排查）：编解码实现的部分 `stride` 形参保留原名单词，公开门面已统一为 `sourceStride` / `destinationStride`；QOI 与 WebP 编码没有选项参数。
