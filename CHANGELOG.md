# 更新日志

## 未发布

### 新功能

- 无。

### 优化

- 工具链单语言化：全部构建、门禁、图表与测量脚本由 Node.js（19 个 `.mjs`）与 shell（7 个 `.sh`）迁移为 .NET file-based C# 应用（`tools/scripts/`，命令形态 `dotnet tools/scripts/<名称>.cs`）。仓库不再需要 Node 运行时；git hooks 保留三行 sh 垫片（git 协议要求），逻辑在 C#。

### 问题修复

- 无。

## v0.1.0（2026-12-06）

首个公开版本。

### 新功能

- 13 种格式：JPEG、PNG、GIF、BMP、TIFF、WebP（无损与有损）、QOI、TGA、PBM 的编解码；ICO/CUR 的单尺寸与多尺寸编码；ANI 首帧解码；EXR 的 half/float 编解码。
- WebP 有损编码：`TryEncodeWebpLossy` 与 `WebpLossyEncodeOptions`（ADR-026）。产物是标准 VP8、可被独立解码器读回、编码确定性逐字节一致；体积与 PSNR 低于参考实现，属已知差距。
- GIF 动画编码：`TryEncodeGifFrames` 与 `GetMaxEncodedSizeGifFrames`，每帧独立局部调色板，循环次数可设（ADR-030）；与 `TryEnumerateFrames` 输出直接对接。
- 解码入口：整图分配、直写缓冲、区域裁剪、按页解码（TIFF 多页）、流式读取；8 种输出布局（Rgba32/Bgra32/Rgb24/Bgr24/Gray8/Rgba64/Rgb48/Gray16）。
- 元数据：ICC、EXIF、XMP 原始块读取；EXIF Orientation 转正；JPEG DCT 缩放（1/2、1/4、1/8）。
- 动画帧枚举：GIF、动画 WebP、APNG，每帧已合成到整画布。
- 图像处理（`ImgCs.Imaging`）：缩放（Nearest/Bilinear/Bicubic/Lanczos2/Lanczos3）、裁剪、填充、缩略图、按目标比例裁剪、90 度倍数旋转与翻转、任意角度旋转、仿射、17 项滤镜与合成（亮度/对比度/饱和度/色相/伽马/色彩平衡/着色/灰度/反色/棕褐色/不透明度/高斯模糊/锐化/像素化/四种混合模式/亮度或 alpha 遮罩）、颜色量化。
- 强类型编码入口与两段式上界查询（`GetMaxEncodedSize` / `GetMaxEncodedSizeFloat`），目标不足时回填实际所需长度。
- Native AOT 优先：全库 AOT 分析器零警告，span 入口零分配。

### 优化

- 高分辨率图像解码更快，JPEG、PNG、WebP 与 GIF 的热路径单独优化。
- 重复解码时临时内存复用更充分，峰值分配更平稳。
- 压缩不可压缩内容时自动切换存储块，不再空耗压缩时间。

### 问题修复

- 首个版本，无对外修复项。

已知限制：

- WebP 有损编码的体积与 PSNR 低于参考实现，属已知差距（ADR-026）；继续优化是独立里程碑。
- 仅 `net11.0`；ARM64 的单元测试与 AOT 探针由 CI 覆盖，性能承诺只覆盖 x64。
- 16 位输出布局只接受 8 位源；16 位源请求 16 位布局返回 `UnsupportedFeature`（按 8 位布局降位解码可用）。
- 不支持 AVIF、JPEG 2000、BigTIFF 编码、EXR tiled 编码与 PIZ/DWA、JPEG CMYK 与 12 位、APNG 与动画 WebP 编码、多线程并行。
- 商业发行或二进制发布前需确认 VP8L 相关专利许可（ADR-028）。
