# imgcs

一个从零实现的 C# 图像编解码与基础图像处理库，首版支持 13 种格式，目标是在同机同语料下不慢于公开的最快托管实现。

## 项目定位

| 项 | 内容 |
|---|---|
| 语言与运行时 | C# / .NET 11（`net11.0`） |
| 首版格式 | JPEG、PNG、GIF、BMP、TIFF、WebP、QOI、TGA、PBM、ICO、CUR、ANI、EXR |
| 性能目标 | 每个格式每个操作都有明确的对照实现与验收线 |
| 实现方式 | 净室：只读公开规范，不打开任何参考实现源码 |
| 许可 | MIT（见 [LICENSE](LICENSE)；开发侧对照实现的许可声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)） |
| 验收方式 | 无损格式逐字节对拍；有损格式按重建精度判据；性能同轮多实现对比 |
| 当前状态 | 以 `.ai/state.md` 的 status 与未决清单为准；任务与裁决状态见 `docs/task-plan.md` |

## 文档阅读顺序

| # | 文档 | 回答什么 |
|---|---|---|
| 1 | [docs/requirements.md](docs/requirements.md) | 要做什么、做到什么程度算完成 |
| 2 | [docs/format-scope.md](docs/format-scope.md) | 13 个格式各自支持到什么能力边界 |
| 3 | [docs/architecture.md](docs/architecture.md) | 代码怎么分层、数据怎么流、内存怎么管 |
| 4 | [docs/performance-plan.md](docs/performance-plan.md) | 性能怎么测、怎么比、什么时候停 |
| 5 | [docs/compliance.md](docs/compliance.md) | 哪些不能看、哪些不能实现、语料怎么来的 |
| 6 | [docs/decisions/](docs/decisions/) | 每个架构选择当时的理由与放弃的选项 |
| 7 | [docs/task-plan.md](docs/task-plan.md) | 执行入口：任务、依赖、验收命令与裁决记录 |
| 8 | [AGENTS.md](AGENTS.md) | 在本仓库工作时每次会话必须遵守的规则 |

## 目录约定

```
imgcs/
├── src/                      # 库代码（分层见 docs/architecture.md）
├── tests/                    # 单元与行为测试
├── bench/                    # 基准工程与语料
│   ├── ImgCs.Benchmarks/     # 基准用例
│   ├── results/              # 数据真源（入库）
│   ├── reports/              # 结论报告（不入库）
│   └── logs/                 # 过程日志（不入库）
├── docs/                     # 方案与需求文档
├── .ai/                      # 项目状态与性能台账
└── tools/                    # 语料生成、报告渲染等脚本
```

## 解码安全上限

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

## 编码入口

编码按格式调用强类型入口，选项为 `readonly struct`：

```csharp
var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
var output = new byte[bound];
if (ImageCodec.TryEncodePng(rgba, width, height, stride, PngEncodeOptions.Default, output, out var written, out var error))
{
    // output[..written] 是 PNG 产物。
}
```

JPEG、PNG、GIF、BMP、TIFF、TGA、PBM 各自接收对应选项；QOI 与 WebP 无损无选项。目标不足时返回 `false`、`EncodeError.BufferTooSmall`，并回填所需字节数。核心 API 只接收 `ReadOnlySpan<byte>` 与 `Span<byte>`，不提供 Stream 入口。ICO/CUR 支持单尺寸与多尺寸编码，多尺寸时由调用方提供各尺寸帧（可用 `ImageOps.Resize` 生成）。

WebP 有损编码提供 spike 级最小关键帧编码器：`TryEncodeWebpLossy(rgba, w, h, stride, new WebpLossyEncodeOptions { Quality = 75 }, dest, out written, out error)`。I16-only、无 B_PRED/环路滤波/RD 优化，质量与速度接近对照编码器但体积偏大（约 1.5–2×）；仅作可行性验证，产品级有损编码按 D-07 不做（见 `docs/decisions/ADR-015-webp-lossy-encode.md`）。

## EXR 浮点入口

EXR 是浮点 HDR 格式，使用专用 float API（stride 以 float 计）：

```csharp
var product = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Exr)];
if (ImageCodec.TryEncodeExr(pixels, width, height, width * 4, ExrEncodeOptions.Default, product, out var written, out var error))
{
    // product[..written] 是 EXR 产物。
}

if (ImageCodec.TryDecodeExr(product.AsSpan(0, written), out float[] rgba, out var info, out error))
{
    // rgba 为 RGBA float。
}
```

通用 `TryDecode` / `TryDecodeInto` 对 EXR 返回 `UnsupportedFeature`，不做 tone mapping。

## 图像处理

`ImgCs.Imaging` 提供缩放、裁剪、Pad、旋转翻转与缩略图，输入输出都是 RGBA8 加 stride：

```csharp
using ImgCs.Imaging;

var scaled = new byte[newWidth * newHeight * 4];
if (ImageOps.Resize(rgba, width, height, width * 4, scaled, newWidth, newHeight, newWidth * 4, ResizeOptions.Default, out var error))
{
    // scaled 已写入 RGBA8。
}
```

采样器可选 `Nearest`、`Bilinear`、`Lanczos3`（默认）。处理层是独立程序集，不依赖编解码门面；细节见 [ADR-013](docs/decisions/ADR-013-imaging-layer.md)。

## 当前进展

时点状态不写死在本文件，统一以 `.ai/state.md` 的 status 与未决清单为准；任务执行状态与裁决记录见 `docs/task-plan.md`。
