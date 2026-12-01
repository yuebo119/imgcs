# ADR-007：公开 API 契约

- 状态：已采纳（2026-11-19）
- 决策人：项目负责人（D-04 裁决落地）
- 关联：`docs/requirements.md` 2.3、FR-A-01 至 FR-A-04、`docs/task-plan.md` D-04、T-M0-03、T-M0-04

## 背景

门面形态决定每个热路径入口的固定开销，也决定 AOT 下哪些调用能内联。9 个格式共用同一门面，若门面按接口分派、每次调用新建选项对象，64×64 小图上固定开销会主导耗时。本 ADR 回答五问并记录放弃的选项。

## 决策一：门面形态

`public static class ImgCs.ImageCodec`，全部方法为静态方法，按 `ImageFormat` 做 `switch` 分派到各格式的静态入口。

理由：

1. 静态调用在 AOT 下可内联；接口或抽象类分派在 AOT 下不内联，与 NFR-04 冲突。
2. 门面不持有状态，静态方法天然满足 NFR-05（无调用间可观察的静态语义）。
3. 格式分发用枚举 `switch`，编译期生成的跳转表开销为常数，不随格式数线性增长。

放弃的选项：`IImageCodec` 接口注册表（虚调用热路径、AOT 不内联）、按格式暴露实例类（需构造与生命周期语义）、`System.Drawing` 兼容形态（引入非托管依赖）。

## 决策二：解码签名

```csharp
bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error, DecodeOptions options)
bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error)
bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, DecodeOptions options)
bool TryDecode(ReadOnlySpan<byte> data, out byte[] rgba, out ImageInfo info, out DecodeError error)
```

- 输出统一 RGBA8；`destinationStride` 为字节步长，必须 ≥ `Width × 4`。
- `TryDecodeInto` 直写调用方缓冲（D-04、FR-D-02），目标不足返回 `false` + `DestinationTooSmall`，不抛异常。
- 头部读取与完整解码走同一解析入口，`TryReadInfo` 只解析而不解码像素（FR-D-03）。
- 2026-12-01 按 ADR-010 增加 `DecodeLimits`、`DecodeOptions` 与两个 options 重载。旧签名原样保留并转发到 `DecodeOptions.Default`；默认单例走快速路径，不增加头部解析或分配。严格限界只在门面校验，输入字节或尺寸超限返回 `DimensionTooLarge`。
- 新增重载可能使 `var read = ImageCodec.TryReadInfo;` 这类无目标类型方法组无法推断；需要方法组时显式声明委托类型。这是增量重载的已知源码兼容边界，二进制旧签名不受影响。

> 上述兼容条款与签名列表已由 ADR-011（2026-12-01）取代。现行 API 只保留带 `in DecodeOptions options = default` 的标准解码签名，旧重载与 Stream 入口已删除；历史依据保留，不再作为实施要求。

放弃的选项：返回新分配的 `byte[]` 作为唯一入口（无法满足零分配）、`Stream` 入口（首版以内存中的 span 为准，流适配可后加）、目标按行 `Span<byte>` 回调（调用方需闭包，热路径分配不可控）。

## 决策三：编码两段式签名

```csharp
int GetMaxEncodedSize(int width, int height, ImageFormat format, EncodeOptions? options)
bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, ImageFormat format,
               EncodeOptions? options, Span<byte> destination, out int bytesWritten, out EncodeError error)
```

- `GetMaxEncodedSize` 返回保守上界；`TryEncode` 在目标不足时返回 `false` + `BufferTooSmall`，并把所需大小写入 `bytesWritten`（FR-E-04）。
- 首段「算上界」与第二段「写字节」在同一实现内共用容量计算，不允许两处各写一份。
- `sourceStride` 为输入 RGBA8 的字节步长，必须 ≥ `Width × 4`。

放弃的选项：`Stream` 输出（AOT 下虚调用、无法先算容量）、原地扩容 `byte[]`（分配不可控）。

## 决策四：选项继承

公开侧：一个基类 `EncodeOptions`（只含 `Quality`），每格式一个 `sealed` 子类（`JpegEncodeOptions`、`PngEncodeOptions` 等），全部属性 `init`。

内部侧：门面在入口处把选项对象一次读取为各格式的 `internal readonly struct`（字段为局部量），热循环内不再触碰选项对象，也不做类型测试。

理由：选项只在入口读一次，读取开销与图尺寸无关；`init` 属性保证调用间无共享可变状态。子类只做承载，不覆写任何成员，不产生虚调用。

放弃的选项：在线程静态上挂「当前选项」（线程安全不可控）、把选项字段散落到各方法的多个参数（签名膨胀且易漏校验）、运行时字典查选项（分配与哈希开销进入入口）。

## 决策五：错误码集合

`DecodeError`：`None`、`InvalidSignature`、`Truncated`、`InvalidData`、`UnsupportedFeature`、`DimensionTooLarge`、`DestinationTooSmall`、`Incomplete`。

`EncodeError`：`None`、`UnsupportedFormat`、`UnsupportedFeature`、`InvalidArgument`、`DimensionTooLarge`、`BufferTooSmall`、`CannotEncode`。

> 错误码集合已由 ADR-011 更新：`UnsupportedFormat` 因通用编码入口删除而移除；其余成员继续有效。本节保留历史列表。

语义分工：可恢复失败（输入不合法、缓冲不足、能力外）返回 `false` 加错误码；编程错误（空 span 尺寸非法组合、负步长）抛 `ArgumentOutOfRangeException`；内部不变量破坏抛 `InvalidOperationException`（`docs/architecture.md` 第 8 节）。基线错误码集合自本条起冻结，新增只能追加，不复用旧值。

## 能力声明表（T-M0-04 核对记录）

门面暴露 `IsDecodeSupported` / `IsEncodeSupported`，与 `docs/format-scope.md` 第 2 节矩阵逐格一致：

| 格式 | 解码 | 编码 | 依据 |
|---|---|---|---|
| JPEG | 支持（基线/扩展/渐进式/重启间隔；CMYK、12 位、算术编码显式拒绝） | 支持（基线，4:4:4 与 4:2:0，灰度） | format-scope 2.1、2.2 |
| PNG | 支持（全部色彩类型、1/2/4/8/16 位、Adam7） | 支持（灰/RGB/RGBA/调色板） | 同上 |
| GIF | 支持（首帧、调色板 ≤256、透明索引） | 支持（单帧、256 色） | 同上 |
| BMP | 支持（1/4/8/16/24/32 位、未压缩/RLE4/RLE8/位域） | 支持（24/32 位未压缩） | 同上 |
| TIFF | 支持（条带与平铺、无压缩/LZW/Deflate/PackBits、Predictor 1/2、Orientation 1） | 支持（RGB 8 位、无压缩与 Deflate、只写条带） | 同上 |
| WebP | 支持（VP8、VP8L、ALPH，静态） | 支持（VP8L 无损；有损不做，D-07） | 同上 |
| QOI | 支持（全部操作码） | 支持 | 同上 |
| TGA | 支持（类型 1/2/3/9/10/11/32/33） | 支持（类型 2、10） | 同上 |
| PBM | 支持（P1 至 P6，ASCII 与二进制） | 支持（P5/P6 二进制） | 同上 |

矩阵外的组合（JPEG 算术编码、CMYK、12 位；TIFF 多页/BigTIFF/Orientation 2 至 8；动画 GIF/WebP；WebP 有损编码）由对应实现返回 `UnsupportedFeature` / `UnsupportedFormat`，不静默产出像素。

> 能力声明表已由 ADR-011 删除；矩阵外组合现行统一返回 `UnsupportedFeature`。本节保留为历史能力核对记录。

## TGA 识别启发式

TGA 没有固定魔数。识别规则：字节 1（颜色表类型）∈ {0,1}，字节 2（图像类型）∈ {0,1,2,3,9,10,11,32,33}，字节 16（位深）∈ {8,15,16,24,32}，字节 17（描述符）高两位为属性位深且不大于位深。全部成立才判为 TGA。误判用例：构造 BMP/ICO 前缀与 TGA 头部同形的样本，断言不会被误判为 TGA（`FormatDetectionTests`）。

## 后果

- 所有依赖注入式的扩展（如自定义格式）不在首版范围；新增格式必须改门面 switch 与能力表。
- 编码两段式的容量计算成为格式实现的一部分，测试须覆盖「容量恰好」与「容量差 1」两种边界。
- `PublicAPI.Unshipped.txt` 随本 ADR 落地锁定第一批类型（FR-A-04）。

## 检查方式

1. `dotnet build -c Release` 中 PublicAPI 分析器 0 警告。
2. `dotnet test --filter Category=FormatDetection` 覆盖 9 格式魔数与 TGA 启发式误判样本。
3. 能力表与 `format-scope.md` 第 2 节逐格核对记录即本节表格。
