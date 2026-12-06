# imgcs

纯托管 C# 图像编解码与基础图像处理库。面向 .NET 11，全库 Native AOT 兼容，13 种格式，span 入口零分配，无第三方运行时依赖。

[![.NET](https://img.shields.io/badge/.NET-net11.0-512BD4)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

## 简介

imgcs 是面向 .NET 11 的 Native AOT 图像编解码库。AOT 是默认发布形态而非附加选项：全库启用 `IsAotCompatible`，AOT、裁剪与单文件分析器零警告，带 RID 的 `dotnet publish` 直接产出原生程序，产物由独立探针验证编解码往返。解码默认写出到调用方缓冲，span 入口零分配。实现从公开格式规范独立完成，不阅读参考实现源码；性能以 `bench/baselines/` 外部基线为唯一对照，逐格式逐操作设验收线。

- 13 种格式：JPEG、PNG、GIF、BMP、TIFF、WebP、QOI、TGA、PBM、ICO、CUR、ANI、EXR
- 8 种解码输出布局，5 种采样器与 17 项滤镜
- 元数据、区域解码、动画帧枚举、JPEG DCT 缩放、TIFF 多页
- 仅 `net11.0`，MIT 许可

## 格式支持

| 格式 | 解码 | 编码 | 覆盖范围 |
|---|:---:|:---:|---|
| JPEG | ✓ | ✓ | 基线/扩展/渐进解码；YCbCr 4:4:4、4:2:2、4:2:0；灰度 |
| PNG | ✓ | ✓ | 全部 5 种滤波、Adam7；1/2/4/8/16 位；可选有损调色板 |
| GIF | ✓ | ✓ | 单帧编解码；全部帧枚举与 4 种 disposal |
| BMP | ✓ | ✓ | 1/4/8/16/24/32 位；未压缩、RLE4、RLE8、位域 |
| TIFF | ✓ | ✓ | LZW/Deflate/PackBits；条带与平铺；多页；BigTIFF 解码；浮点 |
| WebP | ✓ | ✓ | VP8 有损与 VP8L 无损解码；无损编码；ANMF 帧枚举 |
| QOI | ✓ | ✓ | 全部操作码 |
| TGA | ✓ | ✓ | 类型 1/2/3/9/10/11；RLE |
| PBM | ✓ | ✓ | P1–P6，ASCII 与二进制 |
| ICO | ✓ | ✓ | PNG 与 DIB 条目；单尺寸与多尺寸 |
| CUR | ✓ | ✓ | 同 ICO，含热点 |
| ANI | ✓ | — | 首帧解码 |
| EXR | ✓ | ✓ | HALF/FLOAT/UINT；NONE/RLE/ZIPS/ZIP；scanline 与单 level tiled 解码 |

能力边界与显式排除项见 [format-scope.md](https://github.com/yuebo119/imgcs/blob/main/docs/format-scope.md)。

## 主要能力

| 域 | 内容 |
|---|---|
| 解码入口 | 分配式、直写缓冲、区域裁剪、按页、`Stream` 输入 |
| 输出布局 | RGBA8 零拷贝直写；Bgra32/Rgb24/Bgr24/Gray8；Rgba64/Rgb48/Gray16 |
| 元数据 | ICC、EXIF、XMP 原始块；EXIF Orientation 转正 |
| 动画 | GIF、动画 WebP、APNG 帧枚举，每帧已合成到画布 |
| 快速预览 | JPEG 1/2、1/4、1/8 缩减 IDCT 解码 |
| 图像处理 | 缩放、裁剪、填充、旋转、仿射、量化、17 项滤镜与合成 |

## 安装

```bash
dotnet add package ImgCs             # 编解码
dotnet add package ImgCs.Imaging     # 需要重采样、滤镜、几何变换时
```

三个包：`ImgCs`（入口）、`ImgCs.Abstractions`（公开契约）、`ImgCs.Imaging`（图像处理）。内部实现程序集随入口包投递，不单独成包。

## 快速开始

解码到调用方缓冲：

```csharp
using ImgCs;

byte[] image = File.ReadAllBytes("photo.jpg");
var format = ImageCodec.DetectFormat(image);
ImageCodec.TryReadInfo(image, out var info, out _);

var pixels = new byte[info.Width * info.Height * 4];
if (ImageCodec.TryDecodeInto(image, pixels, info.Width * 4, out var decoded, out var error))
{
    // decoded.Width × decoded.Height，紧凑 RGBA8。
}
```

编码：

```csharp
var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
var output = new byte[bound];
if (ImageCodec.TryEncodePng(pixels, width, height, width * 4, PngEncodeOptions.Default,
        output, out var written, out var error))
{
    File.WriteAllBytes("out.png", output.AsSpan(0, written).ToArray());
}
```

图像处理：

```csharp
using ImgCs.Imaging;

var scaled = new byte[newWidth * newHeight * 4];
if (ImageOps.Resize(new ImageView(pixels, width, height, width * 4), scaled,
        newWidth, newHeight, newWidth * 4, ResizeOptions.Default, out var resizeError))
{
    // scaled 为缩放后的 RGBA8。
}
```

完整参数、边界条件与错误语义见 [使用指南](https://github.com/yuebo119/imgcs/blob/main/docs/usage.md)。

## 平台与约束

| 项 | 说明 |
|---|---|
| 运行时 | 仅 `net11.0`。net8/net9 应用不能直接引用；多目标需重跑 AOT 与性能口径 |
| 发布形态 | NativeAOT 优先，AOT/裁剪分析器零警告；托管发布同样支持 |
| 线程 | 库不创建线程，可在任意线程调用；无跨调用共享的可变状态 |
| 依赖 | 零第三方运行时包；只依赖 BCL |
| 安全上限 | `DecodeOptions` 限制输入字节、边长与像素总数，只收紧不放宽 |
| 实现方式 | 净室：只读公开规范正文，不打开参考实现源码 |

已知限制：WebP 有损编码未公开；动画编码不做；AVIF、JPEG 2000、BigTIFF 编码、EXR tiled 编码与多级 tiled/PIZ/DWA、JPEG CMYK 与 12 位不支持，均显式报错。

## 文档

| 文档 | 内容 |
|---|---|
| [使用指南](https://github.com/yuebo119/imgcs/blob/main/docs/usage.md) | 全部入口、参数与错误语义 |
| [格式范围](https://github.com/yuebo119/imgcs/blob/main/docs/format-scope.md) | 每格式能力矩阵与排除项 |
| [架构](https://github.com/yuebo119/imgcs/blob/main/docs/architecture.md) | 分层、数据流、内存管理 |
| [性能方案](https://github.com/yuebo119/imgcs/blob/main/docs/performance-plan.md) | 测法、对照口径与验收线 |
| [合规](https://github.com/yuebo119/imgcs/blob/main/docs/compliance.md) | 净室边界与语料来源 |
| [决策记录](https://github.com/yuebo119/imgcs/tree/main/docs/decisions) | 每个架构选择的理由与被否选项 |

## 构建与验证

需要 .NET 11 SDK 与 Git Bash。验证入口一条命令串起构建、测试、AOT 探针、API 门禁与性能对账：

```bash
git clone https://github.com/yuebo119/imgcs.git
cd imgcs
dotnet build -c Release
dotnet test -c Release
bash tools/verify.sh
```

首次克隆后安装提交钩子（净室名称检查与提交级门禁）：

```bash
git config core.hooksPath tools/githooks
```

维护者的版本发布步骤与门禁判据见 [docs/release-process.md](https://github.com/yuebo119/imgcs/blob/main/docs/release-process.md)。

## 许可与专利

本项目以 MIT 许可发布，见 [LICENSE](LICENSE)。MIT 仅授予版权许可，不授予专利许可，也不包含专利权的明示或默示担保；NuGet 分发的二进制包同样适用。使用者实施本项目所需的专利许可由其自行评估与取得，项目维护者不提供专利许可、赔偿担保或可专利性保证。第三方许可声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 状态

版本历史与最新版本见 [CHANGELOG.md](CHANGELOG.md)；版本号单一事实源是 `Directory.Build.props`。
