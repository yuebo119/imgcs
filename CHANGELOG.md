# 更新日志

## 未发布

### 新功能

- 无。

### 优化

- 无。

### 问题修复

- 无。

## v0.4.1（2026-12-17）

第五个公开版本（ADR-036、ADR-037）。新增统一的取首图入口、TIFF Orientation 2..8 支持、TIFF 16 位直出与流式 Identify；既有单页/单帧入口契约保持不变。完整说明见 [docs/releases/v0.4.1.md](docs/releases/v0.4.1.md)。

### 新功能

- 首帧统一入口 `TryDecodeFirstFrame` / `TryDecodeFirstFrameInto`：静态图等价 `TryDecode` / `TryDecodeInto`，多页 TIFF 取第 0 页，GIF / APNG 取首帧，动画 WebP 只解析并合成首个 `ANMF`（后续帧损坏不影响首帧）。
- TIFF Orientation 2..8 开放：默认按原存储方向解码并在 `ImageInfo.Orientation` 报告；`ApplyOrientation = true` 时 `TryDecode` / `TryDecodeInto` / `TryReadInfo` / `TryDecodeRegion` / `TryReadPageInfo` / `TryDecodePage` 按页转正，5..8 宽高互换；浮点入口 `TryDecodeFloat` / `TryDecodeFloatInto` 同样应用方向重排。
- `TryReadInfo` 对多页 TIFF 返回第 0 页头信息（`FrameCount` 保持 1，页数走 `TryReadPageCount`）；`TryDecode` 对多页 TIFF 与动画 WebP 的 `UnsupportedFeature` 契约不变。
- TIFF 16 位源直出 `Rgba64` / `Rgb48` / `Gray16`：不经过 8 位降位中转，覆盖条带与平铺、无压缩/LZW/Deflate/PackBits、Predictor 1/2、灰度/RGB/调色板/Alpha，含页入口与首帧入口。
- 流式 Identify `TryReadInfoStream`：从 `Stream` 渐进读取头部前缀返回与 `TryReadInfo` 一致的 `ImageInfo`；PNG / JPEG / TIFF / GIF 读头部前缀即返回，WebP 按 RIFF 块跳过像素载荷并保留元数据块。可 seek 流按剩余长度校验 `MaxInputBytes`，不可 seek 流按实际读取量约束，取消返回 `Cancelled`。

### 优化

- 无。

### 问题修复

- 修复浮点 TIFF 的 `TryReadInfo` 会进入像素解码的问题：补充 `InfoOnly` 提前返回，头信息查询无需像素数据。
- InfoOnly 路径对截断输入改为按头部完成判定：PNG 在首个 `IDAT` 块头后即停止，JPEG 在首个 `SOS` 段头解析后返回并执行头部校验，TIFF 跳过像素偏移上界校验，GIF 未到达图像描述符时返回 `Truncated`。头部完整而尾部缺失的输入现在可读头；GIF / TIFF 的缺数据错误改为 `Truncated`。
- 修正 `TryDecode` 的 XML 注释对动画 WebP 的错误描述（实际返回 `UnsupportedFeature`），补全 `ResizeOptions.PremultiplyAlpha` 与 `DecodeOptions.ApplyOrientation` 的说明。

## v0.4.0（2026-12-15）

第四个公开版本。不新增公开 API；主题是全库审计后的缺陷修复、行为契约收敛，以及图像处理与 JPEG 编码性能优化。多处输出像素与旧版不同（见迁移表），完整说明见 [docs/releases/v0.4.0.md](docs/releases/v0.4.0.md)。

### 新功能

- BMP 支持 `BI_ALPHABITFIELDS`（compression 6）位域压缩解码。

### 优化

- 饱和度滤镜 1920×1080 耗时由 11.49 ms 降到 4.07 ms（2.83 倍）。
- 不透明度滤镜 1920×1080 耗时由 3.90 ms 降到 2.14 ms（1.82 倍）。
- 高斯模糊（1920×1080，sigma 2.0）耗时由 95.04 ms 降到 65.71 ms（1.45 倍）。
- 缩放（Lanczos3，1920×1080 到 960×540）耗时减少约 15%。
- 开启优化 Huffman 表的 JPEG 编码耗时减少约 12%。
- 编码与解码的临时分配减少：VP8 编码缓冲池化，JPEG 渐进与 GIF 帧读取去掉多余分配。

### 问题修复

- 不兼容：填充的目标小于源图时改为返回参数错误，请改用裁剪。
- 不兼容：混合的半透明合成改为 source-over，Normal 模式颜色改为预乘合成。
- 不兼容：量化直方图忽略全透明像素，带透明图的调色板可能变化。
- 不兼容：GIF 背景处置恢复为背景色，动画帧输出像素可能变化。
- 不兼容：解码选项的未定义像素布局改为构造时拒绝，不再延迟到解码。
- 不兼容：动画单帧入口遇到非 RGBA 输出布局改为返回不支持特征。
- 不兼容：缩放模式与缩略图失败时输出尺寸置 0。
- 不兼容：旋转尺寸超限时返回尺寸超限错误码，不再返回 1×1。
- 不兼容：裁剪改为先校验矩形参数再检查目标容量。
- 修复 TIFF 页链偏移溢出、负计数与 LONG8 偏移截断可绕过校验的问题。
- 修复 EXR 块数溢出、重复块与缺块未被校验的问题。
- 修复 PNG 元数据解压无上限与零长 IDAT 被错误拒绝的问题。
- 修复 PNG 调色板与透明块的顺序、长度及重复未被校验的问题。
- 修复 APNG 帧序号断档与非法混合操作未被拒绝的问题。
- 修复 WebP 子块负长度、VP8L 上界回绕与非法 Huffman 码表的问题。
- 修复 WebP 无损非法调色板索引与预测模式静默产出像素的问题。
- 修复 WebP 有损 ALPH 预处理位未校验的问题。
- 修复 JPEG 重复帧头、连续填充字节处理错误与渐进扫描间量化表快照的问题。
- 修复 JPEG 优化 Huffman 表在极端符号分布下越界的问题。
- 修复 GIF 缺调色板时静默解出全黑图像的问题。
- 修复 TGA 调色板索引越界时静默填黑的问题。
- 修复 BMP 32 位图全透明像素往返后丢失的问题。
- 修复 BMP 10 位与 16 位通道解码值域被截断的问题。
- 修复 EXR 混合位深通道时按任一通道误报位深的问题。
- 修复 P6 彩色图被错误报告为灰度的问题。
- 修复 BigTIFF 文件的 ICC 与方向恒报缺失、多页 TIFF 每页复用首页元数据的问题。
- 修复编码输出布局未定义时被当作 RGBA32 处理的问题。
- 修复元数据中默认方向与显式方向 1 被判不等的问题。
- 修复重采样权重缓存无字节上限的问题。

## v0.3.0（2026-12-08）

第三个公开版本（ADR-035）。公开 API 一次性扩容：元数据读写、完整头信息、方向、8 种输出布局、16 位 PNG、动画帧差、取消与上限放宽。默认路径的产物与像素逐字节不变；0.x 阶段仍允许 breaking 变更，稳定性承诺从 1.0.0 起算。完整说明与迁移对照见 [docs/releases/v0.3.0.md](docs/releases/v0.3.0.md)。

### 新功能

- 元数据写入（IR-02、IR-09）：五种编码选项新增 `Metadata` 与 `MetadataPolicy`；JPEG 走 APP1/APP2（ICC 自动分包），PNG 写 `iCCP`/`eXIf`/`iTXt`，WebP 升级 VP8X 写 `ICCP`/`EXIF`/`XMP`；剥离策略三档。
- 完整头信息（IR-03）：`ImageInfo` 新增方向、ICC 存在性、灰度、无损、帧数五个字段，`TryReadInfo` 一次返回，读头不解压 ICC（零分配）。
- 方向扩展到 PNG 与 WebP（IR-01）：`eXIf` 与 `EXIF` 的方向值参与 `ApplyOrientation` 重排，编码时方向归一化为 1。
- ICC 解析助手（IR-10）：`ReadIccProfileInfo` 返回色彩空间、描述与有效性，只读 header，不做色彩转换。
- 灰度与 24 位 RGB 直写（IR-06）：解码输出新增 `Gray8` 与 `Rgb24`；编码源新增 `Gray8`、`Rgb24`、`Bgr24` 与 PNG 的 `Rgb48`、`Gray16`。
- 16 位 PNG 直出与编码（IR-11、IR-12）：16 位源直出 `Rgba64`/`Rgb48`/`Gray16`，逐通道等值往返；`PngEncodeOptions.BitDepth` 显式选择 0/8/16。
- PNG 有损调色板支持透明（IR-14）：量化路径支持透明索引与 `tRNS`。
- 动画帧差编码（IR-08）：GIF、APNG、动画 WebP 按变化矩形编码，disposal 与 blend 按差异选择；4 帧色块语料体积为整帧独立编码的 26%。
- JPEG 优化 Huffman 表（IR-13）：`OptimizeHuffmanTables` 按实际符号频率生成表，默认关闭，耗时约为单遍的 1.5 至 1.9 倍。
- GIF 调色板与抖动（IR-17）：`PaletteColors` 支持 2 至 256，`Dither` 开启 Floyd-Steinberg 误差扩散（质量优先，耗时约 10 倍）。
- WebP 无损 effort（IR-18）：`WebpLosslessEncodeOptions.Effort` 三档与 `TryEncodeWebpLossless`；`Fast` 约 0.73 至 0.77 倍耗时，`High` 约 2.75 至 3.15 倍且体积与 `Default` 相同。
- 超大图上限放宽（IR-15）：`AllowAboveDefaultPixels` 与 `MaxWorkingSetBytes` 显式放宽 1 亿像素上限，默认仍拒绝。
- 取消（IR-21）：解码与编码接受取消令牌，块级检查，取消返回 `DecodeError.Cancelled` 且不产出半成品；未触发时零回退。
- 精确大小测量（IR-22）：`TryMeasureEncodedSize` 用 1 字节探测给出精确字节数。
- 错误细分（IR-19）：`DecodeError` 新增算术编码、12 位、不支持分量数与取消四个值。
- 预乘缩放（IR-04）：`ResizeOptions.PremultiplyAlpha` 开启后透明边缘不再渗入背景色，耗时约 1.28 倍。

### 优化

- 直写路径性能验收（ADR-035 性能验收节）：JPEG Gray8 直写为「RGBA 解码 + 转换」的 0.61 至 0.65 倍，Rgb24 为 0.79 至 0.84 倍，PNG Gray8 为 0.75 至 0.79 倍，16 位直出在 1024² 为 0.77 倍。
- PNG 灰度直出 CT0 8 位改为整行直拷，从 1.88 倍降到 0.75 至 0.79 倍。

### 问题修复

- 无面向已发布行为的缺陷修复。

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
