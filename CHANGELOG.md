# 更新日志

## v0.1.0（2026-12-06）

首个公开版本。

### 新功能

- 13 种格式：JPEG、PNG、GIF、BMP、TIFF、WebP（无损）、QOI、TGA、PBM 的编解码；ICO/CUR 的单尺寸与多尺寸编码；ANI 首帧解码；EXR 的 half/float 编解码。
- 解码入口：整图分配、直写缓冲、区域裁剪、按页解码（TIFF 多页）、流式读取；8 种输出布局（Rgba32/Bgra32/Rgb24/Bgr24/Gray8/Rgba64/Rgb48/Gray16）。
- 元数据：ICC、EXIF、XMP 原始块读取；EXIF Orientation 转正；JPEG DCT 缩放（1/2、1/4、1/8）。
- 动画帧枚举：GIF、动画 WebP、APNG，每帧已合成到整画布。
- 图像处理（`ImgCs.Imaging`）：缩放（Nearest/Bilinear/Bicubic/Lanczos2/Lanczos3）、裁剪、填充、缩略图、按目标比例裁剪、90 度倍数旋转与翻转、任意角度旋转、仿射、17 项滤镜与合成（亮度/对比度/饱和度/色相/伽马/色彩平衡/着色/灰度/反色/棕褐色/不透明度/高斯模糊/锐化/像素化/四种混合模式/亮度或 alpha 遮罩）、颜色量化。
- 强类型编码入口与两段式上界查询（`GetMaxEncodedSize` / `GetMaxEncodedSizeFloat`），目标不足时回填实际所需长度。
- Native AOT 优先：全库 AOT 分析器零警告，span 入口零分配。

### 优化

- SIMD 热路径：JPEG 色彩转换与 FDCT、PNG 反滤波与 16 位展开、WebP 无损逆预测与逆色彩、GIF 调色板查表。
- 解码共享缓冲池：小缓冲走 `ArrayPool`，大缓冲走自管分档池；编码侧复用容器缓冲。
- zlib 对不可压缩内容自动切存储块，避免为确认不可压缩白费压缩时间。

### 问题修复

- 首个版本，无对外修复项。

已知限制：

- WebP 有损编码未公开（内部实现，体积与 PSNR 未达既定判据）。
- 仅 `net11.0`；ARM64 确定性验证环境未建立，跨平台承诺为部分验证。
- 16 位源解码未启用（返回 `UnsupportedFeature`），16 位输出布局由 8 位源升位。
- 不支持 AVIF、JPEG 2000、BigTIFF 编码、EXR tiled/PIZ/DWA、JPEG CMYK 与 12 位、GIF 动画编码、多线程并行。
