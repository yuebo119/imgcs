# 更新日志

## 未发布

### 新功能

- 无。

### 优化

- 无。

### 问题修复

- 无。

## v0.2.0（2026-12-08）

第二个公开版本。新增 CMYK/YCCK JPEG 解码、动画信息查询与 APNG/动画 WebP 编码；WebP 有损编码的质量、体积与耗时显著改善；ARM64 补齐主要热路径的 SIMD 实现。

### 新功能

- CMYK/YCCK JPEG 解码（ADR-033）：4 分量基线/渐进 `SOF0`/`SOF2` 按 Adobe APP14 `transform`（0 = CMYK、2 = YCCK）转换为 RGBA8，无 APP14 时按 CMYK 约定；ICC 仅透传。
- 动画信息查询：新增 `AnimationInfo` 与 `TryReadAnimationInfo`，支持 GIF（NETSCAPE2.0 循环扩展）、APNG（`acTL`）与动画 WebP（`VP8X`/`ANIM`/`ANMF`）；动画 WebP 的 `TryReadInfo` 也返回画布信息。
- APNG 与动画 WebP 编码（ADR-031）：`TryEncodePngFrames`、`TryEncodeWebpFrames` 及对应 `GetMaxEncodedSize*`，输入为已合成整画布帧，循环次数可设；单帧输入退化为静态编码。

### 优化

- WebP 有损编码质量与体积（ADR-026 阶段 2-4）：加入环路滤波、系数概率更新与质量映射。q75 对照同参数参考实现，体积比中位 1.1176、最差 1.3540，PSNR 差最差 -0.4574 dB，54 组矩阵全部可解码且产物确定性一致。
- WebP 有损编码耗时：两遍编码改为「分析一遍 + 令牌回放」，第二遍只按记录写位流；配合 token 路径预计算与色度试算缓存，q75 耗时比中位 0.669、最大 1.098。
- ARM64 与无 AVX2 环境的 SIMD 路径补齐（NFR-06）：PNG 16 位展开、WebP 无损 m2/m12 预测、逆色彩、解码输出与 WebP 有损解码重建、逆变换，JPEG 4:2:0/4:4:4 色度采样均有 128 位通用实现；B_PRED 候选枚举的 4×4 SAD 改为 SIMD。

### 问题修复

- WebP 无损 m12 预测在图像边缘的界外像素混合错误：1920×1080 流此前与参考解码最大差 255、PSNR 7.79 dB，修复后逐像素零差。
- 奇数高度 VP8 载荷缺少 RIFF 补位，严格解码器拒绝读取；该缺陷同时影响动画帧编码。
- 错误语义收敛（ADR-032）：六条错误返回规则入格式范围文档，公开入口补齐契约用例；动画 WebP 像素入口、格式外组合等场景显式返回 `UnsupportedFeature`。

已知限制：

- WebP 有损编码的体积与 PSNR 仍低于同参数参考实现（q75 中位 1.1176、最差 1.3540、PSNR 最差 -0.4574 dB，ADR-026）；trellis 未实现。
- 仅 `net11.0`；ARM64 的单元测试与 AOT 探针由 CI 覆盖，性能承诺只覆盖 x64。
- 16 位输出布局只接受 8 位源；16 位源请求 16 位布局返回 `UnsupportedFeature`（按 8 位布局降位解码可用）。
- 不支持 AVIF、JPEG 2000、BigTIFF 编码、EXR tiled 编码与 PIZ/DWA、JPEG 12 位与算术编码、跨格式动画转换、多线程并行。
- 商业发行或二进制发布前需确认 VP8L 相关专利许可（ADR-028）。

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
