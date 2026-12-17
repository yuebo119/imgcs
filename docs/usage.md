# 使用指南

> 本文件是 [README](../README.md) 的展开版，收录各入口的完整参数、边界条件与错误语义。
> 只描述公开 API 的实际行为；能力边界的权威矩阵在 [format-scope.md](format-scope.md)。

## 1. 解码

### 1.1 入口一览

| 入口 | 输出 | 适用场景 |
|---|---|---|
| `TryReadInfo` | `ImageInfo` | 只读头信息，不完整解码 |
| `TryReadInfoStream` | `ImageInfo` | 从 `Stream` 流式读头，只读必要前缀 |
| `TryDecode` | 新分配的 `byte[]` RGBA8 | 最简调用 |
| `TryDecodeInto` | 调用方缓冲 | 零分配、复用缓冲 |
| `TryDecodeFirstFrame` / `TryDecodeFirstFrameInto` | 新分配的 `byte[]` / 调用方缓冲 | 任意图片取首帧：多页 TIFF 第 0 页、动画 WebP / GIF / APNG 首帧 |
| `TryDecodeRegion` | 调用方缓冲 | 只取像素矩形 |
| `TryDecodePage` | 调用方缓冲 | 多页 TIFF |
| `TryDecodeStream` | 新分配的 `byte[]` | 输入来自 `Stream` |
| `TryDecodeFloat` / `TryDecodeFloatInto` | float 数组 / float 缓冲 | EXR 与浮点 TIFF |

### 1.2 安全上限

需要收紧输入字节、边长或像素总数时，传入 `DecodeOptions`；省略时使用项目硬上限：

```csharp
var options = new DecodeOptions
{
    MaxInputBytes = 16 * 1024 * 1024,
    MaxEdge = 4096,
    MaxPixels = 8_000_000,
};

if (ImageCodec.TryDecodeInto(data, destination, stride, out var info, out var error, options))
{
    // destination 已写入 RGBA8 像素。
}
```

`DecodeOptions` 只能收紧项目硬上限，不能放宽。输入字节或尺寸超限返回 `DecodeError.DimensionTooLarge`；目标缓冲不足返回 `DestinationTooSmall`。`DecodeOptions.Default` 等价于 `default`。

### 1.3 输出布局

默认输出 RGBA8。需要其它布局时设 `DecodeOptions.PixelFormat`：

- 8 位布局：`Rgba32`（默认）、`Bgra32`、`Rgb24`、`Bgr24`、`Gray8`
- 16 位布局：`Rgba64`、`Rgb48`、`Gray16`

```csharp
var rgb24 = new byte[width * height * 3];
if (ImageCodec.TryDecodeInto(data, rgb24, width * 3, out var info, out var error,
        new DecodeOptions { PixelFormat = PixelFormat.Rgb24 }))
{
    // rgb24 为紧凑 RGB 像素。
}

// 16 位输出：保留 16 位源的精度，8 位源按 v * 257 升位铺满 0..65535。
var rgba64 = new byte[width * height * 8];
if (ImageCodec.TryDecodeInto(data, rgba64, width * 8, out info, out error,
        new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }))
{
    // 每通道 16 位无符号，小端序。
}
```

Rgba32 走零拷贝直写；其它布局先解到 RGBA8 再经 SIMD 内核转换，因此多一次中间缓冲与一次转换拷贝。`stride` 按目标布局的每像素字节数计算，用 `ImageCodec.GetBytesPerPixel(PixelFormat)` 取值（位深为该值乘 8，未定义的枚举值返回 0）。

16 位布局只接受 8 位源：源位深大于 8 时返回 `UnsupportedFeature`，不做有损中转（ADR-022）。

### 1.4 元数据与方向

`TryReadMetadata` 读取 ICC / EXIF / XMP 原始块与 EXIF Orientation，不解析字段、不做色彩空间转换：

```csharp
if (ImageCodec.TryReadMetadata(data, out var metadata, out var error))
{
    if (metadata.HasIccProfile) { /* metadata.IccProfile.Span 是原始 profile 字节 */ }
    if (metadata.Orientation != 1) { /* EXIF 方向 2..8 */ }
}
```

覆盖 PNG（`iCCP` / `eXIf` / XMP 的 `iTXt`）、JPEG（`APP1` Exif 与 XMP、`APP2` ICC 多段拼接）、TIFF（tag 274/700/34665/34675）、WebP（`ICCP` / `EXIF` / `XMP ` 块）。其它格式返回空快照且 `error` 为 `None`，不是失败。

返回的 `ReadOnlyMemory<byte>` 引用输入缓冲（PNG 的 `iCCP` 例外，zlib 解压结果必然是新数组）；需要长期持有请自行 `ToArray()`。

按 EXIF 方向自动转正：

```csharp
ImageCodec.TryDecodeInto(data, pixels, stride, out info, out error,
    new DecodeOptions { ApplyOrientation = true });
```

置 `true` 时对 Orientation 2..8 重排像素，5..8 宽高互换；对 JPEG、PNG、TIFF 与 WebP 生效（ADR-036），浮点 TIFF（`TryDecodeFloat` / `TryDecodeFloatInto`）同样生效（ADR-037）。TIFF 默认按原存储方向解码并在 `ImageInfo.Orientation` 报告方向。`TryReadInfo` 在该开关下返回输出坐标系尺寸，两段式分配不会因宽高互换被判 `DestinationTooSmall`。

### 1.5 区域解码

`TryDecodeRegion` 输出指定像素矩形，布局随 `DecodeOptions.PixelFormat`：

```csharp
var region = new PixelRegion(x: 16, y: 16, width: 64, height: 64);
var pixels = new byte[region.Width * region.Height * 4];
if (ImageCodec.TryDecodeRegion(data, region, pixels, region.Width * 4, out var info, out var error))
{
    // pixels 为该矩形内容。
}
```

策略按格式分级：PNG 在「整宽 + 8 位 RGBA」时走按需行窗口——反滤波仍须做到窗口末行（行间有依赖），但窗口外的展开与写出跳过；其余情形为整图解码后裁剪。越界返回 `InvalidData`，容量不足返回 `DestinationTooSmall`。

### 1.6 流式解码

`TryDecodeStream` 从 `Stream` 读取并解码：

```csharp
using var input = File.OpenRead("photo.jpg");
if (ImageCodec.TryDecodeStream(input, out var pixels, out var info, out var error))
{
    // pixels 为 RGBA8。
}
```

实现是「先读满整份输入，再走既有 span 路径」，因此**不保证零分配**：零分配承诺（NFR-02 的 <1KB 判据）只对 span 入口成立。输入长度受 `DecodeOptions.MaxInputBytes` 约束，超限返回 `DimensionTooLarge`。编码侧不提供 Stream 入口：用 `GetMaxEncodedSize` 算上界后调强类型 span 入口，再把结果写入流。

### 1.7 JPEG DCT 缩放

JPEG 可以只解 1/2、1/4 或 1/8 尺寸，跳过大部分 IDCT：

```csharp
var w = (width + 3) / 4;   // 1/4 缩放
var h = (height + 3) / 4;
var preview = new byte[w * h * 4];
if (ImageCodec.TryDecodeInto(jpeg, preview, w * 4, out var info, out var error,
        new DecodeOptions { ScaleDenom = 4 }))
{
    // info.Width/Height 已是缩放后尺寸。
}
```

`ScaleDenom` 接受 1（默认）、2、4、8：2 与 4 走 N×N 缩减 IDCT（只保留低频系数），8 只取每块的 DC。支持灰度、4:4:4、4:2:0 与 4:2:2；缩放后每像素语义上是「原 8×8 尺度的平均值」，因此极小尺寸也不会整体偏移。需要非整数倍时在此基础上再用 `ImageOps.Resize`。

生成缩略图的推荐形态（DX-02）：

```csharp
// 先用 1/8 拿到小预览，再按需 Resize 到目标尺寸；熵解码仍要扫完整条扫描，
// 省下的是 IDCT 与写出，耗时收益不随分母线性放大。
var thumbW = (width + 7) / 8;
var thumbH = (height + 7) / 8;
var preview = new byte[thumbW * thumbH * 4];
if (ImageCodec.TryDecodeInto(jpeg, preview, thumbW * 4, out var previewInfo, out var error,
        new DecodeOptions { ScaleDenom = 8 }))
{
    // previewInfo.Width/Height 为 1/8 尺寸，可直接喂给 ImageOps.Resize。
}
```

### 1.8 TIFF 多页

```csharp
if (ImageCodec.TryReadPageCount(data, out var pageCount, out var error))
{
    for (var page = 0; page < pageCount; page++)
    {
        var destination = new byte[width * height * 4];
        ImageCodec.TryDecodePage(data, page, destination, width * 4, out var info, out var pageError);
    }
}
```

既有 `TryDecode` 仍只解第 0 页，遇多页返回 `UnsupportedFeature`；取首图用 `TryDecodeFirstFrame`（返回第 0 页），逐页解码走 `TryDecodePage`（ADR-036）。`TryReadInfo` 对多页 TIFF 返回第 0 页头信息，`FrameCount` 保持 1，页数用 `TryReadPageCount` 查询。BigTIFF（魔数 43）的解码与经典 TIFF 共用同一入口，大端与小端均支持；BigTIFF **编码**不支持。TIFF 的 Orientation 2..8 按原存储方向解码并在 `ImageInfo.Orientation` 报告，`ApplyOrientation = true` 时按页转正。16 位 TIFF 源请求 `PixelFormat` 为 `Rgba64`、`Rgb48` 或 `Gray16` 时直接写出 16 位像素（ADR-037），不经 8 位降位中转。

### 1.9 流式 Identify

大图扫描只需尺寸、位深、方向等头信息时，用 `TryReadInfoStream` 从流渐进读取，不要求整文件入缓冲：

```csharp
using var stream = File.OpenRead(path);
if (ImageCodec.TryReadInfoStream(stream, out var info, out var error))
{
    // info 与对完整字节调用 TryReadInfo 一致；流位置停在实际读取处。
}
```

PNG / JPEG / TIFF 只读头部前缀即返回；WebP 按 RIFF 块扫描并跳过像素载荷（可 seek 流用 `Seek`，不可 seek 流读取丢弃），只保留头部元数据块。可 seek 流的剩余长度超过 `DecodeOptions.MaxInputBytes` 返回 `DimensionTooLarge`；取消返回 `Cancelled`。

## 2. 编码

### 2.1 两段式调用

编码按格式调用强类型入口，选项为 `readonly struct`：

```csharp
var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
var output = new byte[bound];
if (ImageCodec.TryEncodePng(rgba, width, height, stride, PngEncodeOptions.Default,
        output, out var written, out var error))
{
    // output[..written] 是 PNG 产物。
}
```

JPEG、PNG、GIF、BMP、TIFF、TGA、PBM 各自接收对应选项；QOI 无选项；WebP 无损既有入口无选项，需要 effort 或元数据时用 `TryEncodeWebpLossless`。目标不足时返回 `false`、`EncodeError.DestinationTooSmall`，并回填所需字节数。

### 2.1.1 编码选项默认值（DX-03）

`Default` 等价于 `default`。所有默认值保持既有产物逐字节不变。

| 选项 | 字段 | 默认值 |
|---|---|---|
| `JpegEncodeOptions` | `Quality` / `Sampling` / `Metadata` / `MetadataPolicy` / `OptimizeHuffmanTables` | 85 / 4:2:0 / 空 / `KeepAll` / `false` |
| `PngEncodeOptions` | `ColorType` / `CompressionLevel` / `PaletteColors` / `Dither` / `Metadata` / `MetadataPolicy` / `BitDepth` | `Auto` / `Default` / 0（关闭）/ `false` / 空 / `KeepAll` / 0（自动） |
| `WebpLossyEncodeOptions` | `Quality` / `Metadata` / `MetadataPolicy` | 75 / 空 / `KeepAll` |
| `WebpLosslessEncodeOptions` | `Effort` / `Metadata` / `MetadataPolicy` | `Default` / 空 / `KeepAll` |
| `WebpAnimationEncodeOptions` | `Quality` / `Lossless` / `LoopCount` / `Metadata` / `MetadataPolicy` | 75 / `false` / 0（无限）/ 空 / `KeepAll` |
| `GifEncodeOptions` | `Transparency` / `PaletteColors` / `Dither` | `true` / 256 / `false` |
| `GifAnimationEncodeOptions` | `LoopCount` / `PaletteColors` / `Dither` | 0（无限）/ 256 / `false` |
| `ApngEncodeOptions` | `LoopCount` / `CompressionLevel` / `Metadata` / `MetadataPolicy` | 0（无限）/ `Default` / 空 / `KeepAll` |
| `TiffEncodeOptions` | `Compression` / `Tiling` / `TileWidth` | `None` / `false` / 256 |
| `TgaEncodeOptions` | `UseRle` | `true` |
| `BmpEncodeOptions` | `Force32Bit` | `false` |
| `PbmEncodeOptions` | `Ascii` | `false` |

`GetMaxEncodedSize` 不含元数据开销。带元数据编码时按 `DestinationTooSmall` 回填值二次分配，或按元数据长度自行扩容。

元数据写回（ADR-035）：JPEG、PNG、WebP（含有损、无损与动画）与 APNG 接受 `ImageMetadata`；EXIF 的 Orientation 写入前归一为 1；ICC 声明 CMYK 或灰度时跳过，并经 `ImageCodec.LastEncodeWarnings` 报告。默认空元数据不改变任何产物字节。

核心 API 只接收 `ReadOnlySpan<byte>` 与 `Span<byte>`；流式入口只有解码侧 `TryDecodeStream`（ADR-019），编码侧不提供 Stream 形态。

编码入口接受 `Rgba32`（默认）与 `Bgra32` 源布局，其余布局返回 `InvalidArgument`；`Bgra32` 在入口转一次，产物与同像素 RGBA8 输入逐字节相等。

ICO/CUR 支持单尺寸与多尺寸编码，多尺寸时由调用方提供各尺寸帧（可用 `ImageOps.Resize` 生成）。

### 2.2 PNG 有损调色板

PNG 默认无损。需要更小体积时设 `PaletteColors`（2–256），编码器用 Wu 量化生成调色板并写索引色：

```csharp
var options = new PngEncodeOptions { PaletteColors = 64, Dither = true };
var output = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png)];
if (ImageCodec.TryEncodePng(rgba, width, height, width * 4, options, output, out var written, out var error))
{
    // output[..written] 为索引色 PNG，颜色数不超过 64。
}
```

只对全不透明输入生效：含透明像素时自动落回无损形态并保留 alpha。`PaletteColors` 为 0 时关闭该功能；2 至 256 之外的取值在选项 `init` 抛 `ArgumentOutOfRangeException`（ADR-027 选项三层规则）。

### 2.3 TIFF 平铺与浮点

`TiffEncodeOptions` 增 `Tiling` 与 `TileWidth`（16–256，须为 16 的倍数）输出平铺布局；浮点 TIFF 走专用 float 入口，与 EXR 形态一致：

```csharp
var tiled = new TiffEncodeOptions { Tiling = true, TileWidth = 128, Compression = TiffCompression.Deflate };

var product = new byte[ImageCodec.GetMaxEncodedSizeFloat(width, height, ImageFormat.Tiff)];
if (ImageCodec.TryEncodeFloat(pixels, width, height, width * 4, TiffFloatEncodeOptions.Default,
        product, out var written, out var error))
{
    // product[..written] 为 SampleFormat=IEEEFP、32 位的 TIFF。
}
```

通用 RGBA8 解码对浮点 TIFF 返回 `UnsupportedFeature`，不做 tone mapping。

## 3. 浮点入口（EXR 与 TIFF）

EXR 与浮点 TIFF 共用一套 float API（stride 以 float 计），按数据魔数分派：

```csharp
var product = new byte[ImageCodec.GetMaxEncodedSizeFloat(width, height, ImageFormat.Exr)];
if (ImageCodec.TryEncodeFloat(pixels, width, height, width * 4, ExrEncodeOptions.Default,
        product, out var written, out var error))
{
    // product[..written] 是 EXR 产物。
}

if (ImageCodec.TryDecodeFloat(product.AsSpan(0, written), out float[] rgba, out var info, out error))
{
    // rgba 为 RGBA float。
}
```

编码时目标格式由选项类型决定（`ExrEncodeOptions` 写 EXR，`TiffFloatEncodeOptions` 写 TIFF）。通用 `TryDecode` / `TryDecodeInto` 对 EXR 与浮点 TIFF 返回 `UnsupportedFeature`，不做 tone mapping。

## 4. 动画帧枚举

`TryEnumerateFrames` 枚举 GIF、动画 WebP（ANMF）与 APNG 的全部帧，每帧是**已合成到画布**的完整 RGBA8，调用方不需要处理 disposal 或 blend：

```csharp
var frames = new List<AnimationFrame>();
if (ImageCodec.TryEnumerateFrames(data, frames, out var canvasInfo, out var error))
{
    foreach (var frame in frames)
    {
        // frame.Pixels 是画布大小的 RGBA8；frame.DelayMilliseconds 是显示时长。
    }
}
```

接口收 `ICollection<AnimationFrame>` 而非返回数组：每帧都是整画布大小，100 帧 1080p 约 830 MB。需要低内存时传自定义集合实现，只保留当前帧。静态图返回单帧。

DX-01：只为判断「是不是动画」时不要调 `TryEnumerateFrames`——静态图也会完整解码一次。用 `TryReadAnimationInfo` 读帧数（只读容器头）或 `TryReadInfo` 的 `FrameCount`。

动画语义（IR-20）：

| 项 | 语义 |
|---|---|
| `DelayMilliseconds` | 毫秒。GIF 存百分之一秒，解码时 ×10；编码时按 `(ms + 5) / 10` 四舍五入到 1/100 秒，写回后可能差 ±5 ms |
| `LoopCount` | 0 表示无限循环（GIF 的 NETSCAPE2.0、APNG 的 `num_plays`、WebP 的 ANIM 一致）；有限次数在各格式上限内截断 |
| disposal | GIF 支持 4 种（0 未指定、1 保留、2 恢复背景、3 恢复前一帧）；APNG 支持不处置、恢复背景、恢复前一帧三种；WebP 支持不处置与恢复背景。枚举输出一律是已合成像素，调用方不需要处理 |
| blend | APNG 的源替换与叠加、WebP 的不混合与混合，在枚举阶段已应用；编码输入是已合成整画布 |
| 静态图 | `TryEnumerateFrames` 返回单帧，`FrameCount` 为 1 |

只读动画头（帧数、画布、循环次数）不解码像素：

```csharp
if (ImageCodec.TryReadAnimationInfo(data, out var info, out var error))
{
    // info.FrameCount、info.LoopCount（0 = 无限）、info.Width/Height
}
```

GIF 的循环次数来自循环应用扩展，APNG 来自 `acTL`，WebP 来自 `ANIM`；静态图返回 1 帧、循环 0。动画 WebP 的 `TryReadInfo` 也返回 VP8X 画布信息，`TryDecode` / `TryDecodeInto` 对「只含 ANMF」的容器返回 `UnsupportedFeature`（不是 `InvalidData`）；需要动画 WebP 首帧时用 `TryDecodeFirstFrame`（只解码首个 `ANMF`，不解码也不校验后续帧）或 `TryEnumerateFrames`。`TryDecodeFirstFrame` 对多页 TIFF 取第 0 页，对静态图等价于 `TryDecode`。

### 4.1 动画帧编码

三种格式的帧序列编码入口输入同一契约：每帧 `AnimationFrame.Pixels` 是**已合成到画布**的整画布 RGBA8（直接对接 `TryEnumerateFrames` 的输出）。编码器内部按相邻帧差写变化矩形（IR-08）：无变化帧写 1×1 占位，局部变化只编码变化区域；GIF 的 disposal 为 1（保留），APNG 与 WebP 用不处置加源替换。

```csharp
var frames = new List<AnimationFrame>();
ImageCodec.TryEnumerateFrames(source, frames, out _, out _);

var bound = ImageCodec.GetMaxEncodedSizeWebpFrames(info.Width, info.Height, frames.Count);
var product = new byte[bound];
if (ImageCodec.TryEncodeWebpFrames(frames.ToArray(), info.Width, info.Height,
        new WebpAnimationEncodeOptions { Quality = 80, LoopCount = 0 }, product, out var written, out var error))
{
    // product[..written] 是 RIFF/VP8X/ANIM/ANMF 动画 WebP。
}

// APNG：同样的帧输入，输出 IHDR+acTL+fcTL/IDAT/fdAT。
var apngBound = ImageCodec.GetMaxEncodedSizePngFrames(info.Width, info.Height, frames.Count);
var apng = new byte[apngBound];
ImageCodec.TryEncodePngFrames(frames.ToArray(), info.Width, info.Height,
        new ApngEncodeOptions { LoopCount = 0, CompressionLevel = PngCompressionLevel.Default },
        apng, out var apngWritten, out var apngError);

// GIF 沿用 ADR-030 的入口。
ImageCodec.TryEncodeGifFrames(frames.ToArray(), info.Width, info.Height,
        new GifAnimationEncodeOptions { LoopCount = 0 }, gif, out var gifWritten, out var gifError);
```

单帧输入退化为同参数静态编码（APNG 不写 acTL；WebP 不写 VP8X/ANIM/ANMF）。跨格式动画转换（GIF↔APNG↔WebP）不做。

## 5. 图像处理（ImgCs.Imaging）

入口统一收 `ImageView`（像素 + 尺寸 + 步长 + 布局）。

### 5.1 几何操作

```csharp
using ImgCs.Imaging;

var scaled = new byte[newWidth * newHeight * 4];
if (ImageOps.Resize(new ImageView(rgba, width, height, width * 4), scaled,
        newWidth, newHeight, newWidth * 4, ResizeOptions.Default, out var error))
{
    // scaled 已写入 RGBA8。
}
```

采样器可选 `Nearest`、`Bilinear`、`Bicubic`、`Lanczos2`、`Lanczos3`（默认）。几何操作按 4 字节通道独立处理，接受 `Rgba32` 与 `Bgra32`；其它布局返回 `UnsupportedFeature`，不会静默按 4 字节解释。布局契约见 [ADR-023](decisions/ADR-023-image-view-layout-contract.md)。

| 能力 | 入口 |
|---|---|
| 任意角度旋转（外接框输出、框外透明） | `ImageOps.GetRotateSize` / `ImageOps.Rotate` |
| 仿射变换（六参数矩阵） | `ImageOps.GetAffineSize` / `ImageOps.Affine` |
| 颜色量化（Wu 正交二分，可选 Floyd-Steinberg 抖动） | `ImageOps.Quantize` |

`ResizeToMode` 的四个 mode（Stretch/Fit/Fill/Crop）都返回并写满目标尺寸：Fit 等比放入、Fill 填满后裁剪、Crop 先按目标比例居中裁剪再缩放。

### 5.2 滤镜

17 项滤镜，支持 5 种 8 位像素布局。布局随 `ImageView.Format` 传入，与解码输出布局是同一个枚举，解码后可直接喂滤镜：

```csharp
// 解码到 BGRA32，再直接做灰度化，无需中间转换。
ImageCodec.TryDecodeInto(data, bgra, width * 4, out var info, out var decodeError,
    new DecodeOptions { PixelFormat = PixelFormat.Bgra32 });
ImageOps.Grayscale(new ImageView(bgra, width, height, width * 4, PixelFormat.Bgra32),
    output, width * 4, out var error);
```

| 分组 | 滤镜 | 主要参数 |
|---|---|---|
| 逐像素 | `Grayscale` `Invert` `Sepia` | — |
| 逐像素 | `Brightness` `Contrast` `Saturation` | 百分比 −100..100 |
| 逐像素 | `Gamma` | 0.1..10 |
| 色彩变换 | `Hue` | 角度 −180..180 |
| 色彩变换 | `ColorBalance` | 三通道各 −100..100 |
| 色彩变换 | `Colorize` | 色相 + 饱和度 |
| 色彩变换 | `Opacity` | 0..100 |
| 色彩变换 | `Sigmoid` | 陡度 0.1..20 + 拐点 0..1 |
| 卷积 | `GaussianBlur` | σ 0.1..50 |
| 卷积 | `UnsharpMask` | σ + 强度 0..500 + 阈值 0..255 |
| 组合 | `Pixelate` | 块边长 1..256 |
| 组合 | `Overlay` | 4 种混合模式 + 不透明度 |
| 组合 | `Mask` | alpha 或亮度遮罩 + 不透明度 |

### 5.3 布局能力边界

- 3 通道布局（`Rgb24`/`Bgr24`）没有 alpha 存储位，`Opacity` 返回 `UnsupportedFeature`。
- `Gray8` 上没有色彩概念，`Hue`/`Saturation`/`Sepia`/`Colorize`/`ColorBalance` 返回 `UnsupportedFeature`。
- `Overlay` 与 `Mask` 要求第二张图与源同尺寸，布局由第二个 `ImageView.Format` 声明（接受与源相同的 5 种 8 位布局）。尺寸不一致或布局不支持返回 `InvalidArgument`，不做隐式缩放；`MaskSource.Alpha` 要求源与遮罩布局都带 alpha 通道。

## 6. 线程与内存

- 编解码与图像处理都不自行创建线程，可安全放到任意线程调用；同一实例不保证并发安全（无实例状态）。
- span 解码入口在目标缓冲足够时零分配；非 Rgba32 布局有一次中间 RGBA 转换。
- 16 位布局另有转换缓冲；`TryDecodeStream` 先整读输入，不保证零分配。
- 编码侧复用容器缓冲池，产物写入调用方缓冲。
