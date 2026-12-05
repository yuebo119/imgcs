# ADR-025：API 面修剪与命名收敛

- 状态：已接受（2026-12-05）
- 决策人：项目负责人（「按问题清单完整修复」授权）
- 关联：ADR-007、ADR-011、ADR-017、ADR-023、ADR-024

## 背景

2026-12-05 API 审计的修剪项，逐条已确认是冗余、歧义或一致性缺口，不是设计方向问题。

| 项 | 现象 |
|---|---|
| `ResizeMode.Pad` | 与 `Fit` 同义（枚举注释自认），`ImageOps` 两个值落同一分支；`Pad()` 支持自定义背景色，`ResizeMode.Pad` 恒透明黑 |
| `PngCompression` | 值是档位（Default/Best），`TiffCompression`/`ExrCompression` 值是算法（None/Deflate/Lzw），同名后缀两个维度 |
| `JpegSampling.Grayscale` | 灰度是通道数，与 YCbCr 采样率不同维度，混在一个枚举 |
| `ImageInfo.RgbaByteCount` | 名字暗示 RGBA，实际是「源按 RGBA8 展开的字节数」；`PixelFormat != Rgba32` 时与输出缓冲长度不一致 |
| `ImageCodec.GetBytesPerPixel` | 语义属于 `PixelFormat`，却挂在编解码门面 |
| ICO/CUR 双路径 | 单图入口只校验宽高，多帧入口校验 stride、长度与热点；源长度不足时单图路径由 `Slice` 抛异常而非返回 `InvalidArgument` |

## 决策

### 1. 删除 `ResizeMode.Pad`

`Pad` 与 `Fit` 合并为 `Fit`（等比放入框内，余量透明）。`Stretch` 的值从 4 改为 3，枚举连续。需要自定义背景色时用 `ImageOps.Pad` 或先 `Resize` 再 `Pad`。

理由：同义枚举值让调用方误以为两个值有行为差异，也让 `switch` 必须维护两个 case。`ResizeMode.Pad` 恒透明黑与 `PadOptions` 的可配置背景是同一语义的两套实现。

### 2. `PngCompression` → `PngCompressionLevel`

枚举改名，属性 `PngEncodeOptions.Compression` → `CompressionLevel`。语义明确为「强度档位」而非「算法」，与 `TiffCompression`、`ExrCompression` 区分。

### 3. `ImageInfo.RgbaByteCount` → `Rgba8ByteCount`

名字带上 8 位，明确它描述的是「按 RGBA8 展开的字节数」，不随 `DecodeOptions.PixelFormat` 变化。调用方按目标布局分配时用 `Width × Height × GetBytesPerPixel(PixelFormat)`。

### 4. `JpegSampling` 保持单枚举

不拆成 `ColorMode` + `Sampling` 两个字段。理由：拆分会让编码器入口多一个参数位或选项字段，而 `Grayscale` 与三个采样档在编码分支里是同一层互斥选择。改为在枚举与成员注释中说明「取值是输出形态，Grayscale 选中时其它采样档不参与」。

### 5. `GetBytesPerPixel` 保留在门面

不改放到 `PixelFormat` 扩展类：唯一实现点在 `ImgCs.Primitives` 的 `PixelFormatInfo`（解码门面与 Imaging 共用，ADR-017），而 `ImgCs.Abstractions` 是依赖叶子，不能反向引用 Primitives。放到扩展类需要两份 switch，违反单一事实源。方法注释记录该约束。

### 6. ICO/CUR 共用源校验

提取 `IsValidIconSource(pixels, width, height, stride, hotspotX, hotspotY, isCursor)`，单图入口与多帧入口都调用。单图入口的错误形态从「`Slice` 抛 `ArgumentOutOfRangeException`」改为「返回 `false` + `InvalidArgument`」，与可恢复失败的约定一致。单图入口保留：它收 `ReadOnlySpan<byte>`，而 `IconFrame` 存 `ReadOnlyMemory<byte>`，Span 无法转成 Memory。

## 后果

- `ResizeMode` 少一个值，`ImageOps` 少一个 case。
- PNG 编码选项的属性名变化，调用方需同步（初始版本，不留兼容层）。
- `ImageInfo` 的属性名更准确；`Rgba8ByteCount` 与 `DecodeOptions.PixelFormat` 的关系在文档中写清。
- 图标编码的非法输入统一走错误码，不再有异常路径。

## 验证

1. `dotnet build ImgCs.slnx -c Release`：0 警告 0 错误。
2. 全量 999 测试全绿。
3. `PublicAPI.Shipped.txt` 与源码一致（`ResizeMode` 值、`PngCompressionLevel`、`Rgba8ByteCount`）。
4. 全仓 grep `ResizeMode.Pad`、`PngCompression.`、`RgbaByteCount` 在源码与交付文档零残留（`docs/design/` 历史评审文档保留原文）。
