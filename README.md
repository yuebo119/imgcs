# imgcs

纯托管 C# 图像编解码与图像处理库。面向 .NET 11，全库 Native AOT 兼容，多种格式，span 入口零分配，无第三方运行时依赖。

[![.NET](https://img.shields.io/badge/.NET-net11.0-512BD4)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

## 特性

- 13 种格式，除 ANI 外均可编码；解码输出 8 种像素布局（含 Gray8/Rgb24 直写与 PNG 16 位直出）
- 5 种重采样器与 17 项滤镜，覆盖缩放（可选 alpha 预乘）、裁剪、填充、旋转、仿射、量化与合成
- 元数据读写（ICC/EXIF/XMP，含位置剥离策略）、方向重排、区域解码、动画帧枚举与信息查询、APNG/WebP 动画编码（含帧差）、JPEG DCT 缩放（1/2、1/4、1/8）、TIFF 多页、取消令牌与精确编码大小测量
- 仅 `net11.0`，MIT 许可

## 格式支持

| 格式 | 解码 | 编码 |
|---|---|---|
| JPEG | 基线、扩展、渐进；YCbCr 4:4:4/4:2:2/4:2:0；灰度；CMYK/YCCK | 基线；4:4:4/4:2:0；灰度 |
| PNG | 1/2/4/8/16 位，5 种滤波，Adam7 | 8 位直彩与 1/2/4/8 位调色板，可选有损调色板，APNG 动画 |
| GIF | 单帧，全部帧枚举与 4 种 disposal | 单帧，动画（ADR-030） |
| BMP | 1/4/8/16/24/32 位，未压缩、RLE4、RLE8、位域 | 24/32 位未压缩 |
| TIFF | LZW/Deflate/PackBits，条带与平铺，多页，BigTIFF，32 位浮点 | 单页，None/Deflate/LZW，条带与平铺，浮点条带 None/Deflate |
| WebP | VP8 有损，VP8L 无损，ANMF 帧枚举，动画信息 | VP8L 无损，VP8 有损（ADR-026），动画（ADR-031） |
| QOI | 全部操作码 | 全部操作码 |
| TGA | 类型 1/2/3/9/10/11，RLE | 类型 2/10，24/32 位 |
| PBM | P1–P6，ASCII 与二进制 | P2/P3/P5/P6 |
| ICO | PNG 与 DIB 条目，多尺寸取面积最大 | PNG 条目，单尺寸与多尺寸 |
| CUR | 同 ICO | PNG 条目，热点可设 |
| ANI | 首帧 | 不支持 |
| EXR | HALF/FLOAT/UINT，NONE/RLE/ZIPS/ZIP，scanline 与单 level tiled | HALF/FLOAT，scanline，四种压缩 |

能力边界与显式排除项见 [format-scope.md](https://github.com/yuebo119/imgcs/blob/main/docs/format-scope.md)。

## 性能

单图 1920×1080 耗时（ms），越低越快；比值 <1 表示 imgcs 快于项目B。

| 格式 | 操作 | imgcs | 项目A | 项目B | imgcs / 项目B |
|---|---|---:|---:|---:|---:|
| JPEG | 解码 | 9.10 | 7.17 | 12.3 | 0.74× |
| PNG | 解码 | 9.77 | 12.9 | 11.0 | 0.89× |
| GIF | 解码 | 19.2 | 15.7 | 19.0 | 1.01× |
| WebP 无损 | 解码 | 9.17 | 4.60 | 9.15 | 1.00× |
| WebP 有损 | 解码 | 126.3 | 73.6 | 92.5 | 1.37× |
| TIFF Deflate | 解码 | 5.99 | 9.08 | 6.76 | 0.89× |
| JPEG | 编码 | 13.8 | 4.98 | 13.0 | 1.06× |
| PNG | 编码 | 19.2 | 42.3 | 29.3 | 0.65× |
| GIF | 编码 | 12.9 | 28.6 | 28.1 | 0.46× |
| WebP 无损 | 编码 | 60.2 | 513.5 | 166.8 | 0.36× |

<!-- name-scan: allowed start -->
项目A = Sdcb.SimdCodecs 2.1.0，项目B = ImageSharp 3.1.12，两者均通过公开 API 做黑盒对比。
<!-- name-scan: allowed end -->

![关键格式单图耗时对比](docs/assets/perf-overview.svg)

口径：同批交错采集取中位，JIT 运行形态，AOT 形态由 `bench/reports/` 的 aot-probe 单独验收；表内比值为 imgcs 耗时除以项目B 同批耗时，<1 表示 imgcs 更快；图为相对三者同批最快的倍数，1.00× 为最快。判定线与逐格式阈值见 [perf-thresholds.md](https://github.com/yuebo119/imgcs/blob/main/perf-thresholds.md)。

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

安装：

```bash
dotnet add package ImgCs             # 编解码
dotnet add package ImgCs.Imaging     # 重采样、滤镜、几何变换
```

三个包：`ImgCs`（入口）、`ImgCs.Abstractions`（公开契约）、`ImgCs.Imaging`（图像处理）。内部实现程序集随入口包投递，不单独成包。完整参数与错误语义见 [使用指南](https://github.com/yuebo119/imgcs/blob/main/docs/usage.md)。

## 平台与约束

| 项 | 说明 |
|---|---|
| 运行时 | 仅 `net11.0`；多目标需重跑 AOT 与性能口径 |
| 发布形态 | NativeAOT 优先，AOT/裁剪/单文件分析器零警告；托管发布同样支持 |
| 线程 | 库不创建线程，可在任意线程调用；内部诊断字段不对外暴露 |
| 依赖 | 零第三方运行时包，只依赖 BCL |
| 安全上限 | `DecodeOptions` 限制输入字节、边长与像素总数，只收紧不放宽 |
| 实现方式 | 净室：只读公开规范正文，不打开参考实现源码 |

已知限制：WebP 有损编码已公开，2026-12-07 后 q75 主判据全部通过（ADR-026）；AVIF 与 JPEG 2000 不识别，返回 `InvalidSignature`；BigTIFF 与 EXR tiled 无编码入口；多级 tiled、PIZ/DWA、JPEG 12 位、算术编码显式返回 `UnsupportedFeature`；JPEG 4:2:0 的色度上限与同参数主流编码器一致（棋盘/分界判据的处置见 ADR-034）；跨格式动画转换不做。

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

需要 .NET 11 SDK 与 Git Bash。验证入口串起构建、测试、AOT 探针、API 门禁与性能对账：

```bash
git clone https://github.com/yuebo119/imgcs.git
cd imgcs
dotnet build -c Release
dotnet test -c Release
dotnet tools/scripts/verify.cs
```

首次克隆后安装提交钩子（净室名称检查与提交级门禁）：

```bash
git config core.hooksPath tools/githooks
```

版本发布步骤与门禁判据见 [docs/release-process.md](https://github.com/yuebo119/imgcs/blob/main/docs/release-process.md)。

## 许可与专利

本项目以 MIT 许可发布，见 [LICENSE](LICENSE)。MIT 仅授予版权许可，不授予专利许可，也不包含专利权的明示或默示担保；NuGet 分发的二进制包同样适用。使用者实施本项目所需的专利许可由其自行评估与取得，项目维护者不提供专利许可、赔偿担保或可专利性保证。第三方许可声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
