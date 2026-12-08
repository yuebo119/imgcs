# 图像能力需求实施方案（2026-12-08）

> 对应需求：`docs/image-capability-requirements-2026-12-08.md`
> 事实基线：HEAD `c3b7659`（v0.2.0 发布后 5 个提交）
> 性质：实施方案与裁决建议。需求文档仍是需求侧单一事实源；本文件回答「做不做、按什么顺序做、做到什么形态」。
> 关联裁决：ADR-022、ADR-026、ADR-027、ADR-030、ADR-031、ADR-034

## 0. 摘要

| 处置 | 数量 | 编号 |
|---|---:|---|
| 纳入本轮 | 18 | IR-01、IR-02、IR-03、IR-04、IR-06、IR-08、IR-09、IR-10、IR-11、IR-12、IR-14、IR-15、IR-17、IR-18、IR-19、IR-20、IR-21、IR-22 |
| 部分纳入 | 1 | IR-13（只做按内容优化的 Huffman 表，渐进式编码删除） |
| 改判据（已裁决） | 1 | IR-05（维持 ADR-034，验收改为与同参数行业编码器同档） |
| 本轮不纳入（已裁决） | 1 | IR-07（批次 0 复测 q85，越线则另立里程碑） |
| 后置 | 1 | IR-16（容错解码，独立立项） |
| 不做 | 2 | IR-23、IR-24 |
| 文档类 | 4 | DX-01 至 DX-04，随批次落地 |

三条判断：

1. P0 三条（IR-01、IR-02、IR-03）都落在同一条元数据链路上。合并为一个域一次做完，比按需求文档顺序分三批少一套接口设计。
2. P1 五条里，IR-05 已被 ADR-034 证伪，IR-07 的事实基线已被 v0.2.0 之后的块内 RD 改变，本轮不纳入。真实缺口是 IR-04、IR-06、IR-08。
3. 公开 struct 字段增删按 ADR-027 走主版本。全部确定的字段变更打包进一次 v0.3.0，避免连续多个 breaking 版本。

三条不可妥协：

1. 默认路径的产物与像素逐字节不变。
2. 新增能力不拖慢任何既有判定键。
3. 不做的项与复活条件写进 ADR，避免后续反复提案。

## 1. 事实基线

### 1.1 代码核对

| 需求 | 需求文档说法 | 代码事实 | 判定与冲突载体 |
|---|---|---|---|
| IR-01 | 方向只对 JPEG 生效 | 属实。`FacadePost.ReadOrientation` 只分派 JPEG；能力表只有 Jpeg 声明 `DecodeCapability.Orientation`。PNG 与 WebP 的元数据层已能读出方向值，解码路径不使用 | 真实缺口，改动集中 |
| IR-02 | 编码不接受元数据 | 属实。全部 `EncodeOptions` 无元数据字段；JPEG、PNG、WebP 编码器无 ICC/EXIF/XMP 写入 | 真实缺口 |
| IR-03 | 头信息缺方向、ICC、灰度、无损、帧数 | 属实。`ImageInfo` 只有 Format、宽高、BitsPerChannel、HasAlpha、IsInterlaced | 真实缺口 |
| IR-04 | 缩放无 alpha 预乘 | 属实。`Resampler` 两趟定点，按 4 字节通道独立搬运，无预乘 | 真实缺口 |
| IR-05 | 4:2:0 绝对质量低 | 数值与 ADR-034 有出入（22.4/40.5 对 16.6/34.7），结论一致：4:2:0 高频色度判据物理不可达 | 与 ADR-034 冲突 |
| IR-06 | 解码统一输出 32 位 RGBA，变换只接受 RGBA/BGRA，JPEG 编码不支持灰度 | 前两句部分成立：解码输出可按 `PixelFormat` 转 5 种 8 位布局；16 位布局对 16 位源被拒绝。几何变换确实只接受 Rgba32/Bgra32。JPEG 编码已支持灰度（`JpegSampling.Grayscale` 写单分量 SOF0），缺的是编码入口接受灰度源与解码直写 | 与 ADR-027 §2 裁决 2 冲突，任务拆两半 |
| IR-07 | q85 照片 356 KB 对 213 KB | 需求基线未标注采集时点。v0.2.0 的发布提交 `c509732` 早于块内 RD 提交 `597433b`，当前 HEAD 的 q75 体积中位 1.0244、最差 1.2254，q85 未复测 | 与 ADR-026 发布裁决冲突，基线过时 |
| IR-08 | 动画编码按整画布逐帧写出 | 属实。GIF 注释「不做帧差」、APNG「整画布、无混合」、WebP「无帧差」 | 与 ADR-030/031 取舍冲突 |
| IR-11 | 16 位源输出 1-bit 调色板 | 属实。16 位源请求 16 位布局直接返回 `UnsupportedFeature`（ADR-022 决策 3），解码走 8 位降位 | ADR-022 复活条件命中 |
| IR-13 | 标准 Huffman 表、无渐进编码 | 属实。编码器只写 SOF0 与标准表 | 真实缺口，成本高 |
| IR-17 | GIF 调色板固定 256 色 | 属实。`GifEncodeOptions` 只有 Transparency | 真实缺口 |
| IR-22 | 容量接口是上界 | 基本属实。TGA 与 WebP 无损已能回填实际长度，但没有独立测量入口 | 文档化或新增入口 |

另有三处既有裁决需要修订：IR-10 与 `requirements.md` §6「不做 ICC 解析」冲突；IR-24 已有不做结论（净室 AV1 解码 15 到 25K 行）；IR-16 无既有裁决，本轮后置。

### 1.2 版本时点

`git log` 顺序：`c3b7659` → `1c2fbe6` → `daf8a18` → `597433b` → `33d801a` → `c509732`（v0.2.0）。WebP 有损的块内 RD、密集块跳过与模式预筛都在 v0.2.0 之后。IR-07 的单点数字不能当作当前差距，必须用当前 HEAD 复测 q85。

## 2. 评价框架

需求文档的四维评分（后果、触发频率、库侧唯一性、实现成本）保留。另加三条判据：

| 判据 | 作用 |
|---|---|
| 契约归属 | 是否所有消费方共享的语义。是则库侧做，否则留给消费方 |
| 版本成本 | 是否触发 ADR-027 主版本字段变更。触发则必须一次性设计 |
| 性能风险 | 是否影响既有判定键。影响则必须给默认零变化路径与同批比值 |

## 3. 需求逐条论证

按能力域重组。需求文档按 P0/P1/P2 分组，同一域的工作被拆到不同批次；本方案按域合并。

### 3.1 元数据域（IR-01、IR-02、IR-03、IR-09、IR-10、DX-03、DX-04）

五条共用块定位、块语义、策略与写回，合并为一个域。

#### IR-01 EXIF 方向扩展到 PNG 与 WebP

处置：纳入。

实现路径：

1. 能力表给 Png 与 Webp 加 `DecodeCapability.Orientation`。
2. `FacadePost.ReadOrientation` 增加 Png 与 Webp 分派。新增 `PngMetadata.ReadOrientation` 与 `WebpMetadata.ReadOrientation`，只扫 eXIf 或 EXIF 块，不解压 iCCP。现有 `PngMetadata.TryRead` 会解压 profile，不能用于读头路径。
3. 读头尺寸与解码重排都走现有 `ResolveOutputInfo`、`ShouldApplyOrientation` 与 `ApplyOrientationInto`。能力位加好后自动生效，不需要改重排逻辑。
4. 编码回写方向归 IR-02。

验收：

| 用例 | 断言 |
|---|---|
| 8 方向 × {PNG eXIf, WebP EXIF} | 读头宽高与解码后像素同时正确 |
| 方向 5..8 | 读头尺寸与解码结果一致，宽高互换 |
| `ScaleDenom` ∈ {1,2,4,8} × 方向 5..8（JPEG） | 先按 ScaleDenom 缩小，再按方向换轴；读头同时应用两者 |
| 方向 1 与 `ApplyOrientation=false` | 产物与现状逐字节一致 |
| PNG 带大 ICC 与 eXIf | 读头与解码不触发 ICC 解压 |

风险：PNG 的 eXIf 可能位于 IDAT 之后，读头必须扫到 eXIf 或 IEND，不能假设块在 IDAT 前。WebP 的 RIFF 块顺序同样不固定。

#### IR-02 编码接受元数据并按容器规范写入

处置：纳入。

容器写入规则：

| 格式 | 块 | 规则 |
|---|---|---|
| JPEG | APP2 ICC | `ICC_PROFILE\0` + 序号 + 总数 + 数据；每段数据上限 65519 字节（段长字段含自身 2 字节）；超过 64 KB 分包 |
| JPEG | APP1 EXIF | `Exif\0\0` + TIFF 结构；Orientation 按策略改写为 1 或原样 |
| JPEG | APP1 XMP | `http://ns.adobe.com/xap/1.0/\0` + XML |
| PNG | iCCP | profile 名 + 0 + 压缩方法 0 + zlib 压缩流；在 PLTE 与 IDAT 之前 |
| PNG | eXIf | TIFF 结构原始字节，不带 `Exif\0\0` 前缀；在 IDAT 之前 |
| PNG | iTXt | keyword `XML:com.adobe.xmp` + 0 + 压缩标志 + 压缩方法 + 语言标签 + 0 + 翻译关键字 + 0 + XML |
| WebP | VP8X | ICC、EXIF、XMP 三个标志位；块顺序 ICCP、EXIF、XMP，均在图像数据块之前 |
| WebP | EXIF | 带 `Exif\0\0` 前缀 |

设计要点：

1. 复用 `ImageMetadata`，不新建元数据类型。每个编码选项加 `Metadata` 与 `MetadataPolicy`，默认 `Metadata.Empty` 时产物逐字节不变。
2. 范围限定 JPEG、PNG、WebP 与 APNG。GIF、TIFF、EXR 的写回在出现消费方需求时按同样模式扩展。
3. CMYK 或灰度 ICC 跳过：读 ICC header 的 16 到 20 字节色彩空间签名（`RGB `、`CMYK`、`GRAY`），与输出不一致时跳过并返回可观察警告。依赖 IR-10 的 header 读取。
4. PNG iCCP 用 `CompressionLevel.Fastest`，避免大 profile 拖慢编码。
5. WebP 编码器当前直写 `RIFF` 与 `VP8 ` 或 `VP8L`。有元数据时升级为 `VP8X` 扩展容器，这是容器层改动。

验收：

| 用例 | 断言 |
|---|---|
| 三格式回读 | ICC/EXIF/XMP 与输入逐字节相等 |
| 100 KB ICC | JPEG 分两段，序号 1/2 与 2/2 正确，回读拼接相等 |
| CMYK profile | 产物无 profile，警告包含对应项 |
| Orientation=6 | 产物 Orientation=1（按策略） |
| XMP 与 EXIF 分别保留或丢弃 | 两个独立开关各有用例 |
| 默认空元数据 | 三格式产物与现状逐字节一致 |

#### IR-03 一次读取给出完整信息

处置：纳入，扩展 `ImageInfo`，不新增入口。

| 字段 | 语义 | 来源 |
|---|---|---|
| `Orientation` | 源 EXIF Orientation，1..8 | JPEG APP1、PNG eXIf、WebP EXIF、TIFF tag 274 |
| `HasIccProfile` | 是否存在 ICC 块，不解压 | JPEG APP2、PNG iCCP、WebP ICCP、TIFF tag 34675 |
| `IsGrayscale` | 格式声明的单通道 | PNG color type 0/4、JPEG 分量数 1、TIFF Photometric 0/1、BMP 灰度调色板 |
| `IsLossless` | 格式与编码声明 | PNG/GIF/BMP/QOI/TGA/PBM/TIFF 无 JPEG 压缩为 true；JPEG false；WebP 按 VP8L/VP8；EXR 按压缩方式 |
| `FrameCount` | 动画帧数，静态为 1 | GIF 逻辑屏幕扩展、APNG acTL、WebP ANIM/ANMF |

三条边界：

1. `IsGrayscale` 只看格式声明，不扫像素内容。RGB 存储的灰度内容返回 false。
2. 动画 WebP 混合 VP8 与 VP8L 帧时，`IsLossless` 按首帧判定。逐帧精确判断用 `TryEnumerateFrames`。
3. `FrameCount` 只统计动画帧。TIFF 多页用 `TryReadPageCount`，ICO 多尺寸用 `TryReadIconInfo`。

验收：与 `TryReadMetadata` 的 Orientation 和 HasIccProfile 逐字段一致；与 `TryReadAnimationInfo` 的 FrameCount 一致；无 ICC 的 PNG 读头不发生解压；有损与无损 WebP 判定正确；静态图 FrameCount=1。

#### IR-09 元数据剥离策略

处置：纳入，与 IR-02 同批。

| 档位 | 行为 |
|---|---|
| `KeepAll` | 全部写回（默认） |
| `StripLocation` | 剥离 GPS IFD 与 XMP 位置字段，其余保留 |
| `StripAll` | 全部丢弃 |

`StripLocation` 用「EXIF 原位把 GPS IFD 指针置 0 + 删除 XMP 中的 `exif:GPS*` 行」，不做完整 XML 解析。验收：三档各有用例；剥离后其余 EXIF 标签仍在；GPS 字段不可读。

#### IR-10 ICC 解析助手

处置：纳入。

只读 ICC header 的 128 字节：色彩空间（16..20）、PCS（20..24）、设备类别（12..16）、描述标签（`desc` 或 `mluc`）。给出 `IccProfileInfo`（色彩空间枚举、描述字符串、是否有效）。不做色彩转换、CMM 与完整校验。`requirements.md` §6 的「不做 ICC 解析」修订为「不做色彩转换；只读 header 与描述」。

验收：RGB/CMYK/灰度判定正确；描述可读；损坏 profile 返回无效而非抛异常。

#### DX-03 与 DX-04

DX-03 的编码默认值表进 `docs/usage.md`。DX-04 的选项效果列由 `tools/scripts/capability-matrix.cs` 从能力表与选项定义生成，不手写。

### 3.2 像素布局域（IR-04、IR-06、IR-11、IR-12）

共性基础设施是「解码输出域直写」与「布局参数化的几何内核」。

#### IR-04 缩放支持 alpha 预乘

处置：纳入。

`ResizeOptions` 加 `PremultiplyAlpha`，默认 false。`Resampler` 在水平趟前对源行预乘 `r' = r * a / 255`，输出行反预乘 `r = r' * 255 / a`，`a=0` 时颜色归零。预乘与反预乘都 clamp 到 0..255；Lanczos 负权重会产生越界值，反预乘前必须 clamp。

验收：透明黑底 logo 缩到 25%，边缘与真值工具差 ≤2；白底图无亮边；全透明区域颜色归零；默认关闭时产物逐字节一致。

#### IR-06 灰度与 24 位 RGB 端到端布局

处置：纳入，拆三段。

| 阶段 | 内容 | 收益 |
|---|---|---|
| 6a | 编码入口接受 Gray8、Rgb24、Bgr24。Gray8 直通 JPEG 灰度编码，Rgb24/Bgr24 转一次或直通 | 省掉调用方先转 RGBA |
| 6b | JPEG 解码直写 Gray8 与 Rgb24；PNG 解码直写 Gray8 | 内存峰值按输出布局下降 |
| 6c | 几何内核支持 Gray8、Rgb24、Bgr24 | 补齐「变换只接受 RGBA」的断点 |

关键设计：

1. 直写按布局分派到专用循环，不在像素循环内判断布局。
2. 直写结果与「RGBA 中转再转换」逐字节一致，用锁定测试保证。
3. 几何层新增 1 字节与 3 字节路径，4 字节快路径保留并加基准。

验收：灰度源 1 B/px，产物亮度分量 1，体积 ≤ 源 1.05 倍；JPEG 的 24 位源内存比 RGBA 低 25%；直写与中转逐字节一致；RGBA 路径同批比值不回退。

#### IR-11 16 位输出与 PNG 16 位编码

处置：纳入。ADR-022 决策 3 的复活条件是「出现需要 16 位直出的消费方」，本需求即该证据。

范围：只做 PNG，TIFF 与 PBM 后置。需求给出的是 PNG 样本，其余格式没有消费方证据。

实现路径：

1. 移除「16 位源 + 16 位布局 = UnsupportedFeature」的入口拦截，改为按格式能力分派：PNG 放行，其余保持拒绝。
2. `PngDecoder` 增加 16 位直出：color type 0 到 Gray16、2 到 Rgb48、4 到 Rgba64 加 alpha 丢弃策略、6 到 Rgba64。PNG 是大端，直写时逐样本转小端。
3. Adam7 与 16 位组合单独验证。现有 `Expand16` 是 16 位到 RGBA8 的归一化，新路径不复用。
4. `PngEncoder` 支持 16 位输入与输出。编码源布局扩展为 Rgba64、Rgb48、Gray16。
5. `PngEncodeOptions.BitDepth`：0 自动、8 强制、16 强制。强制 16 时源必须是 16 位布局，否则 `InvalidArgument`；强制 8 时 16 位源按 `(v + 128) / 257` 降位。

验收：16 位 PNG 往返逐通道相等（Rgba64、Rgb48、Gray16）；16 位源请求 8 位布局按 `(v * 255 + 32767) / 65535` 归一化；8 位源请求 16 位布局按 `v * 257` 升位；Adam7 与逐行一致；BitDepth=16 配 8 位源返回 `InvalidArgument`；自动模式行为不变。

#### IR-12 PNG 显式位深

处置：合并进 IR-11。位深与 16 位编码是同一个编码器参数，`BitDepth` 同时承载 8 位与 16 位强制。

### 3.3 编码效率域（IR-07、IR-08、IR-13、IR-14、IR-17、IR-18）

#### IR-07 WebP 有损体积追平基线

处置：本轮不纳入。已裁决用当前 HEAD 复测 q85 四类样本，结果进 ADR-026 跟踪；越线则另立里程碑。

v0.2.0 之后块内系数 RD 已把 q75 体积中位降到 1.0244、最差 1.2254，PSNR 最差 −0.4450 dB。q85 单点需复测，分三种结果：

| 复测结果 | 处置 |
|---|---|
| q85 四类样本体积 ≤1.1 且 PSNR 不降 | IR-07 自然达成，补验收用例，不立项 |
| q85 中位 ≤1.1 但最差 >1.1 | 登记已知差距，按 ADR-026 的「不承诺体积」边界处理 |
| q85 明显 >1.1 | 另立里程碑，先做 I16 RD 精选与 trellis 探针，设停止条件 |

ADR-026 已公开「标准 VP8 + 可解码 + 确定性」，不承诺体积与 PSNR。继续投入不与元数据、布局、动画三条链路混做。

#### IR-08 动画帧差分编码

处置：纳入，翻案 ADR-030/031 的「不做帧差」。

体积增幅（GIF +28%、APNG +19%）是真实开销。帧差后仍可用「回读逐帧合成像素」验证正确性。

| 步骤 | 内容 |
|---|---|
| 1 | 每帧与上一帧比较，计算变化矩形；全帧变化时回退整帧 |
| 2 | 变化矩形内重新量化局部调色板（GIF）或直接编码（APNG、WebP） |
| 3 | 写帧头：GIF 图像描述符矩形与 disposal；APNG fcTL 偏移/尺寸与 dispose/blend；WebP ANMF 帧头 |
| 4 | 无变化帧写 1×1 最小帧或跳过（按格式语义） |

GIF 的 disposal 必须修正：当前每帧 `disposal=2`（恢复背景），与帧差互斥。改为 `disposal=1` 或按差异选择，并用回读验证合成结果。

验收：三格式 × {无变化、局部变化、全变} 的帧数、延时、循环、逐帧合成像素与源一致；GIF 与 APNG 重编码后体积 ≤ 源 1.1 倍；独立解码器回读正确；两次编码逐字节一致。

#### IR-13 JPEG 按内容优化的 Huffman 表与渐进式编码

处置：部分纳入。优化 Huffman 表做，渐进式编码删除。

优化 Huffman 表：第一遍统计每个系数类别的符号频次，按 JPEG Annex K 的码长生成算法构造最优表；第二遍写 DHT 与熵编码。两遍都在内存内，默认关闭以保持产物稳定。目标体积下降 2% 到 5%。

渐进式编码删除：成本 XL（两遍完整编码、多扫描组织、按扫描切换 Huffman 表、谱选择与逐次逼近），收益 2% 到 5%，编码耗时接近翻倍。复活条件为消费方明确要求渐进式 JPEG 输出且接受耗时翻倍。

#### IR-14 PNG 有损调色板支持透明

处置：纳入，与 IR-17 合并为统一量化能力。

现状：`PaletteColors` 只支持全不透明输入，含透明像素时回退无损。

采用「透明索引 + RGB 量化」：全透明像素一个索引，半透明像素按 alpha 分 2 到 4 档，其余按 RGB 量化。`WuQuantizer` 加透明索引，`PngEncoder` 写 tRNS。不做完整 4 维 RGBA 量化，256 色下半透明渐变效果差且成本高。

验收：带透明 PNG 量化后 alpha 保留，体积显著小于 RGBA，独立解码器可读。

#### IR-17 GIF 调色板大小与抖动

处置：纳入，与 IR-14 共用能力。

`GifEncodeOptions` 加 `PaletteColors`（2..256，默认 256）与 `Dither`。调色板大小按 2 的幂向上取整（32、64、128、256）。验收：32/64/256 色可解码，体积单调下降，像素与量化结果一致。

#### IR-18 WebP 无损编码 effort 参数

处置：纳入。

新增 `WebpLosslessEncodeOptions`，`Effort` 三档：Fast（固定预测模式，单遍）、Default（现有行为）、High（逐块尝试多种预测模式，按代价选优，可选增加 LZ77 匹配深度）。验收：同图提高 effort 后体积下降，像素不变，耗时不超过 3 倍。

### 3.4 容量与韧性域（IR-15、IR-16、IR-21、IR-22）

#### IR-15 超大图上限可放宽

处置：纳入。

1. 新增 `DecodeOptions.AllowAboveDefaultPixels`，默认 false。为 true 时 `MaxPixels` 可设到 `ImageSizeLimits.AbsoluteMaxPixels`，建议 5 亿。上限受 .NET 单数组 2 GB 约束（5 亿像素 × 4 字节 = 2 GB），超过需分段缓冲，本轮不做。
2. 新增 `DecodeOptions.MaxWorkingSetBytes`，解码器分配前估算并拒绝超预算请求。
3. 默认路径行为不变：1 亿上限、超限返回 `DimensionTooLarge`。
4. 新增错误细节区分「超过默认上限」与「超过放宽上限」。

验收：134 MP 样本显式开启后可解码；默认拒绝；超预算拒绝。

#### IR-16 容错解码

处置：后置，独立立项。

理由：默认关闭的边缘场景；错误恢复需要每种格式的错误隐藏策略，模糊测试要覆盖半截流与坏段；部分解码的像素语义不稳定，消费方难以据此做门禁。复活条件：出现「必须从截断文件恢复可见内容」的消费方，且接受像素不确定性。

#### IR-21 解码与编码取消支持

处置：纳入。

`DecodeOptions` 加 `CancellationToken`，默认 `default` 等价于 `None`。检查点在块级或行级：PNG 的 IDAT 块边界、JPEG 的 MCU 行、WebP 的宏块行、GIF 的帧边界。编码侧同理。取消返回 `DecodeError.Cancelled`（新增枚举值，次版本），不抛异常。

验收：大图中途取消返回取消码，不产出半成品；默认 None 路径无性能回退与额外分配。

#### IR-22 精确编码大小测量

处置：纳入。

新增 `TryMeasureEncodedSize`，走内部计数 sink，跑一遍编码但不写产物。已能精确回填的格式（TGA、WebP 无损）复用现有逻辑。JPEG/PNG 这类熵编码格式的测量与完整编码同成本。常规路径仍用 `GetMaxEncodedSize` 上界加 `bytesWritten` 回填，内存受限时才用测量先分配。

验收：测量值与 `TryEncode` 的 `bytesWritten` 逐格式一致；测量不产生产物分配。

### 3.5 文档域（IR-19、IR-20、DX-01、DX-02）

| 编号 | 处置 | 落点 |
|---|---|---|
| IR-19 JPEG 错误细分 | 纳入。`DecodeError` 新增算术编码、12 位、不支持分量数（次版本，不改 struct） | 枚举 + 各解码器 |
| IR-20 动画语义文档 | 纳入。延时单位、循环 0、GIF 百分之一秒换算、disposal 与 blend 组合 | `format-scope.md`、`usage.md` |
| DX-01 帧枚举误用 | 纳入。注明静态图枚举会完整解码 | `usage.md` 帧枚举节 |
| DX-02 DCT 缩放用法 | 纳入。给缩略图示例，注明熵解码仍需扫全流 | `usage.md` 缩放节 |

### 3.6 不做项

| 编号 | 处置 | 理由 |
|---|---|---|
| IR-05 | 已裁决改判据 | ADR-034 实测棋盘与分界在 4:2:0 下物理不可达，与同参数主流编码器同档。要过 50/43 dB 只能保留 YCbCr 平面，属架构变更 |
| IR-23 | 长期不做 | CMYK 固定公式实测 45.85 dB 可接受；ICC 转换属色彩管理，`requirements.md` §6 明确不做 |
| IR-24 | 不做 | 净室 AV1 解码 15 到 25K 行，投入产出最差；需求文档也放长期 |

IR-05 的验收条款改写：

| 原条款 | 建议条款 |
|---|---|
| 纯色分界 ≥50 dB | 与同参数行业编码器同档（批次内差值 ≤0.5 dB） |
| 棋盘 ≥43 dB | 同上 |
| 4K 照片与 4:4:4 的 PSNR 差 ≤2 dB | 保留（实测 0.7 dB） |
| 同质量体积比 4:4:4 小 ≥15% | 保留（实测 45%） |
| 基线/渐进式解码回归不变 | 保留 |

### 3.7 关键决策的替代方案

| # | 决策 | 采用 | 落选与理由 |
|---|---|---|---|
| D1 | 元数据载体 | 复用 `ImageMetadata` | 新建 `EncodedMetadata` 多一套类型，读写语义分叉；直接收三个 span 参数膨胀，容器规则易错 |
| D2 | 信息读取入口 | 扩展 `ImageInfo` | 新增 `ImageDetails` 要长期维护两个入口的字段一致性；新增 `TryReadFullInfo` 与 `TryReadInfo` 语义重叠 |
| D3 | 方向处理位置 | `FacadePost` 统一 | 各解码器内部处理会写三份重排逻辑；调用方处理与「库侧唯一性」结论相反 |
| D4 | 编码源布局 | 扩展现有 `sourceFormat` | 新增按布局的重载会让 12 个入口方法数翻倍；调用方先转 RGBA8 与 IR-06 的内存目标冲突 |
| D5 | 解码布局实现 | 按布局分派专用循环 | 像素循环内判断布局给每个像素加一次分支；全部经门面转换峰值内存不降 |
| D6 | 16 位范围 | 只做 PNG | PNG+TIFF+PBM 是三倍工作量且缺验收语料；13 格式全做属过度设计 |
| D7 | 动画帧差 | 三格式统一引擎 | 逐格式实现会写三份差异计算且 disposal 语义各写一套；维持整帧与体积目标冲突 |
| D8 | JPEG 体积 | 只做优化 Huffman 表 | 只做渐进式编码耗时接近翻倍；两者都做成本叠加而收益不叠加 |
| D9 | 量化能力 | 统一量化能力 | PNG 与 GIF 各自实现会让透明与抖动语义分叉；维持现状与 IR-14/17 冲突 |
| D10 | 上限放宽 | 显式开关加内存预算 | 直接提高常量改变默认行为，违反需求第 0 节的安全性边界 |
| D11 | 取消 | `CancellationToken` 字段 | 回调式 `Func<bool>` 的委托调用成本高于令牌检查；不做与 IR-21 冲突 |
| D12 | 精确大小 | 新增测量入口 | 只文档化上界则消费方仍无法精确分配；依赖两段式回填在分配前拿不到 |
| D13 | 版本选择 | 1.0.0 一次承载 | 0.3.0 与 ADR-027 字面冲突；拆成多次主版本要让消费方多次迁移 |
| D14 | 语料 | 外部真值工具脚本生成 | 30 张入库与项目语料许可纪律冲突；按需下载覆盖不了方向与 ICC 的构造场景 |

## 4. 终局 API 设计（v0.3.0）

### 4.1 变更清单

| 类型 | 变更 | 默认值 | 对应需求 | 版本 |
|---|---|---|---|---|
| `ImageInfo` | 加 `Orientation`(byte)、`HasIccProfile`(bool)、`IsGrayscale`(bool)、`IsLossless`(bool)、`FrameCount`(int) | 1、false、false、false、1 | IR-03 | 主 |
| `ImageInfo` 构造器 | 旧签名保留，委托新构造器；新增全字段构造器。旧构造器的 `IsLossless` 取 false，合法头信息由解析器用全字段构造器上报 | 无 | IR-03 | 主 |
| `JpegEncodeOptions` | 加 `Metadata`、`MetadataPolicy`、`OptimizeHuffmanTables` | Empty、KeepAll、false | IR-02、IR-09、IR-13 | 主 |
| `PngEncodeOptions` | 加 `Metadata`、`MetadataPolicy`、`BitDepth`(byte) | Empty、KeepAll、0 | IR-02、IR-09、IR-11/12 | 主 |
| `WebpLossyEncodeOptions` | 加 `Metadata`、`MetadataPolicy` | Empty、KeepAll | IR-02、IR-09 | 主 |
| `WebpAnimationEncodeOptions` | 加 `Metadata`、`MetadataPolicy` | Empty、KeepAll | IR-02、IR-09 | 主 |
| `GifEncodeOptions` | 加 `PaletteColors`、`Dither` | 256、false | IR-17 | 主 |
| `GifAnimationEncodeOptions` | 加 `PaletteColors`、`Dither` | 256、false | IR-17 | 主 |
| `ApngEncodeOptions` | 加 `Metadata`、`MetadataPolicy` | Empty、KeepAll | IR-02、IR-09 | 主 |
| `ResizeOptions` | 加 `PremultiplyAlpha` | false | IR-04 | 主 |
| `DecodeOptions` | 加 `CancellationToken`、`AllowAboveDefaultPixels`(bool)、`MaxWorkingSetBytes`(long) | default、false、0 | IR-21、IR-15 | 主 |
| 编码入口 `sourceFormat` | 允许 Rgb24、Bgr24、Gray8；Rgba64、Rgb48、Gray16 仅 PNG | 不变 | IR-06、IR-11 | 主 |
| 新类型 `IccProfileInfo` | 色彩空间、描述、有效性 | 无 | IR-10 | 次 |
| 新类型 `WebpLosslessEncodeOptions` | Effort 三档 | Default | IR-18 | 次 |
| 新方法 `TryMeasureEncodedSize` | 精确测量 | 无 | IR-22 | 次 |
| `DecodeError` | 新增取消、算术编码、12 位、不支持分量数 | 无 | IR-19、IR-21 | 次 |

### 4.2 兼容性

1. 旧构造器与旧字段语义保留，现有调用源码不变。源码兼容不等于二进制兼容，消费方需要重编译。
2. 默认 `Metadata.Empty`、`PremultiplyAlpha=false`、`CancellationToken.None`、`AllowAboveDefaultPixels=false`，所有默认路径的产物与像素逐字节不变。
3. `ImageInfo` 与 `DecodeOptions` 的 `Equals` 和 `GetHashCode` 必须覆盖新增字段，否则相等性测试会给出假绿。
4. `public-struct-baseline.json` 与 `PublicAPI.Unshipped.txt` 一次性更新，提交信息带 `api-baseline:` 前缀。
5. 迁移说明进 `docs/releases/v0.3.0.md`，逐字段列出默认值与行为。

### 4.3 版本号

已定为 1.0.0：

1. ADR-027 §4 规定公开 struct 字段增删走主版本。
2. v0.2.0 已发布，消费方存在。0.x 阶段可用次版本承载 breaking，但本方案变更面大，1.0.0 适合作为稳定性承诺起点。
3. API 面一次定完，后续只加枚举值、方法与新类型。

风险：1.0.0 后仍需改 struct 就要 2.0.0。因此 6.3 的「不做清单」必须同时冻结，避免「先不做、后来又加字段」。

## 5. 实施路线

### 批次 0：裁决落地与设计（阻塞全部实现）

| 编号 | 任务 | 交付 | 规模 | 依赖 |
|---|---|---|---|---|
| 0.1 | 落 ADR-035 与第 8 节的六处文档同步 | ADR-035 + 修订记录 | S | 无 |
| 0.2 | v0.3.0 API 面与基线（4.1 逐项） | 基线变更清单 | M | 0.1 |
| 0.3 | 语料脚本：方向、ICC、16 位、透明调色板、动画、截断 | 脚本 + `corpus-registry` 登记 | M | 无 |
| 0.4 | IR-07 的 q85 四类样本复测 | 复测数据进 ADR-026 | S | 0.3 |

### 批次 1：元数据域（IR-01、IR-02、IR-03、IR-09、IR-10、DX-03、DX-04）

| 编号 | 任务 | 改动面 | 验收 | 规模 | 依赖 |
|---|---|---|---|---|---|
| 1.1 | PNG/WebP 方向 | Capabilities、FacadePost、Png/Webp Metadata | 8 方向 × 2 格式；读头与像素同时断言 | M | 0.2 |
| 1.2 | 编码元数据写入 | 三编码器 + 选项 | 回读逐字节；100 KB 分包 | L | 0.2 |
| 1.3 | 方向写回与 CMYK 跳过 | 选项 + 编码器 | Orientation=6 产物为 1；CMYK 跳过 | M | 1.2、1.6 |
| 1.4 | `ImageInfo` 五字段 | 13 格式 parser + 门面 | 与元数据/动画入口逐字段一致；无解压 | L | 0.2 |
| 1.5 | `MetadataPolicy` 三档 | 策略层 + 编码器 | 三档用例；GPS 剥离 | M | 1.2 |
| 1.6 | `IccProfileInfo` | 新类型 + 解析 | 三种色彩空间判定 | S | 无 |
| 1.7 | 矩阵选项效果列；默认值表 | 工具 + 文档 | `--check` 通过 | S | 1.4 |

批次门禁：默认空元数据时三格式产物逐字节不变；`verify` 全绿；AOT 五平台。

### 批次 2：像素布局域（IR-04、IR-06）

| 编号 | 任务 | 改动面 | 验收 | 规模 | 依赖 |
|---|---|---|---|---|---|
| 2.1 | 缩放预乘 | Resampler、选项 | 边缘差 ≤2；默认字节一致 | M | 0.2 |
| 2.2 | 编码入口接受 Gray8/Rgb24/Bgr24 | NormalizeSource、编码器 | 灰度直通产物正确 | M | 0.2 |
| 2.3 | JPEG 直写 Gray8/Rgb24；PNG 直写 Gray8 | JpegDecoder、PngDecoder | 1 B/px 与 3 B/px；与中转一致 | L | 2.2 |
| 2.4 | 几何内核支持 5 种 8 位布局 | Resampler、Rotator、Filters 布局 | 与中转一致；RGBA 路径不回退 | L | 0.2 |

批次门禁：RGBA 判定键同批比值不回退；新布局与中转逐字节一致。

### 批次 3：编码效率域（IR-08、IR-13 表、IR-14、IR-17、IR-18）

| 编号 | 任务 | 改动面 | 验收 | 规模 | 依赖 |
|---|---|---|---|---|---|
| 3.1 | 统一帧差引擎 | 三动画编码器 | 三格式 × 三差异类型；体积 ≤1.1 源 | L | 0.3 |
| 3.2 | GIF disposal 修正 | GifCodec.EncodeAnimation | 回读逐帧合成一致 | M | 3.1 |
| 3.3 | JPEG 优化 Huffman 表 | JpegEncoder | 体积降 2% 到 5%；独立解码器可读 | L | 0.2 |
| 3.4 | PNG 透明调色板 | WuQuantizer、PngEncoder | alpha 保留；体积显著下降 | M | 3.5 |
| 3.5 | GIF 调色板大小与抖动 | GifEncodeOptions、量化 | 32/64/256 色单调 | M | 无 |
| 3.6 | WebP 无损 effort | Vp8lEncoder、新选项 | 体积下降；像素不变 | L | 0.2 |

批次门禁：动画与编码产物确定性；体积与 PSNR 同批对拍；编码耗时同批比值。

### 批次 4：位深与容量（IR-11、IR-15）

| 编号 | 任务 | 改动面 | 验收 | 规模 | 依赖 |
|---|---|---|---|---|---|
| 4.1 | PNG 16 位解码直出 | PngDecoder | 16 位往返逐通道相等 | L | 0.2 |
| 4.2 | PNG 16 位编码与 `BitDepth` | PngEncoder、选项 | 往返相等；自动模式不变 | L | 4.1 |
| 4.3 | 16 位入口分派 | 门面 | PNG 放行，其余拒绝 | S | 4.1 |
| 4.4 | 上限放宽与内存预算 | DecodeOptions、入口校验 | 134 MP 可解；默认不变 | M | 0.2 |

批次门禁：8 位路径零回退；16 位路径有独立基准或段级测试；AOT 全绿。

### 批次 5：韧性与便利（IR-19、IR-21、IR-22）

| 编号 | 任务 | 改动面 | 验收 | 规模 | 依赖 |
|---|---|---|---|---|---|
| 5.1 | `DecodeError` 细分 | 枚举 + 解码器 | 每个条目有对应用例 | S | 无 |
| 5.2 | 取消令牌 | DecodeOptions、各解码器、编码器 | 取消返回错误码；默认无回退 | M | 0.2 |
| 5.3 | `TryMeasureEncodedSize` | 门面 + 各格式 | 与 `bytesWritten` 一致 | M | 无 |

### 批次 6：文档（IR-20、DX-01、DX-02）

| 编号 | 任务 | 验收 | 规模 | 依赖 |
|---|---|---|---|---|
| 6.1 | 动画语义文档 | 边界值有断言 | S | 3.2 |
| 6.2 | 帧枚举与 DCT 缩放用法 | 示例可运行 | S | 1.1、4.1 |
| 6.3 | 默认值表与迁移说明 | 与实现一致 | S | 全部 |

### 逐任务落点

默认验证命令 `dotnet tools/scripts/verify.cs`。提交前用 `git status` 与 `git diff` 核对暂存范围。

#### 批次 0

| 任务 | 文件与产出 | 核对 |
|---|---|---|
| 0.1 | ADR-035 草稿；ADR-022、ADR-026、ADR-030、ADR-031、`requirements.md` §6、`perf-thresholds.md` 的修订节 | 第 8 节六项逐条对应 |
| 0.2 | `src/ImgCs.Abstractions/EncodeOptions.cs`、`ImageInfo.cs`、`DecodeOptions.cs`、`src/ImgCs.Imaging/TransformOptions.cs`；`tools/public-struct-baseline.json`；三包 `PublicAPI.Unshipped.txt` | `PublicStructLayoutTests.cs`；`api-surface.cs` |
| 0.3 | `tools/ImgCs.CorpusGen/` 扩展；`docs/corpus-registry.md` | 生成哈希可复现 |
| 0.4 | `bench/ImgCs.Benchmarks` 的 WebP 有损矩阵，q85 四类样本 | 对照编码器同 q 产物；数据进 ADR-026 |

#### 批次 1

| 任务 | 改动文件与函数 | 测试落点 | 额外验证 |
|---|---|---|---|
| 1.1 | `CodecCapabilityTable.cs` 的 Png/Webp 行；`FacadePost.ReadOrientation` 加分支；`PngMetadata` 与 `WebpMetadata` 各加 `ReadOrientation` | `OrientationTransformTests.cs`、`PngDecodeTests.cs`、`WebpLosslessTests.cs` | `capability-matrix.cs --check` |
| 1.2 | `EncodeOptions.cs`；`JpegEncoder` 在 SOI 后写 APP0/APP2/APP1；`PngEncoder` 在 IHDR 后写 iCCP/eXIf/iTXt；`WebpCodec` 静态入口写 VP8X/ICCP/EXIF/XMP | `MetadataTests.cs`、`JpegEncodeTests.cs`、`PngEncodeTests.cs`、`WebpEncodeTests.cs` | 回读逐字节 |
| 1.3 | `ExifReader` 加 `WriteOrientation`；三编码器写 EXIF 前调用；CMYK 依赖 1.6 | `MetadataTests.cs` | 无 |
| 1.4 | `ImageInfo.cs` 加五字段与全字段构造器；`PngParser`、`JpegParser`、`WebpContainer`、`GifCodec.Parse`、`TiffParser`、`BmpCodec`、`QoiCodec`、`TgaCodec`、`PbmCodec`、`IconParser`、`AniParser`、`ExrParser` 上报；`ImageCodec` 的 InfoOnly 组装 | `ImageInfoSemanticsTests.cs`、`MetadataTests.cs`、`AnimationTests.cs` | 与两入口逐字段一致 |
| 1.5 | 新 `MetadataPolicy`；三编码器与 APNG 入口写入前过滤 | `MetadataTests.cs` | 三档与 GPS 剥离 |
| 1.6 | 新 `IccProfileInfo` 与 `IccProfileReader` | `MetadataTests.cs` | 三种色彩空间 |
| 1.7 | `tools/scripts/capability-matrix.cs` 加选项效果列；`docs/usage.md` 默认值表 | `CapabilityTableTests.cs` | `capability-matrix.cs --check` |

#### 批次 2

| 任务 | 改动文件与函数 | 测试落点 | 额外验证 |
|---|---|---|---|
| 2.1 | `TransformOptions.cs` 加 `PremultiplyAlpha`；`Resampler.TryResize` 预乘与反预乘并 clamp | `ImagingTests.cs`、`ImagingMultiLayoutTests.cs` | 边缘差 ≤2；默认逐字节 |
| 2.2 | `ImageCodec.SourceLayout.cs` 的 `NormalizeSource` 支持 Gray8/Rgb24/Bgr24；`JpegEncoder` 加灰度与 RGB 源路径；12 个编码入口校验 | `JpegEncodeTests.cs`、`PngEncodeTests.cs` | 灰度产物单分量 |
| 2.3 | `JpegDecoder` 与 `JpegRowWriter` 按布局直写；`PngDecoder` 灰度直写；`ImageCodec.TryDecodeInto` 跳过直写格式的 `ConvertLayout` | `DecodePixelFormatTests.cs`、`PngDecodeTests.cs`、`JpegDecodeTests.cs` | 与中转逐字节 |
| 2.4 | `Resampler` 按 bpp 参数化；`Rotator`、`Filters.Layout`、`AffineTransform`、`ImageView` 放宽布局 | `ImagingMultiLayoutTests.cs`、`ImagingLayoutContractTests.cs` | RGBA 同批比值不回退 |

#### 批次 3

| 任务 | 改动文件与函数 | 测试落点 | 额外验证 |
|---|---|---|---|
| 3.1 | 新 `src/ImgCs.Core/Animation/FrameDiff.cs`；三动画编码器接入变化矩形 | `AnimationTests.cs`、`GifAnimationEncodeTests.cs`、`ApngEncodeTests.cs`、`WebpAnimationEncodeTests.cs` | 体积 ≤1.1 源 |
| 3.2 | `GifCodec.EncodeAnimation` 的图形控制扩展改 disposal=1 或按差异选择 | `GifAnimationEncodeTests.cs` | 回读合成一致 |
| 3.3 | 新 `JpegHuffmanOptimizer`；`JpegEncoder` 与 `JpegBitWriter` 接两遍统计 | `JpegEncodeTests.cs`、`JpegReferenceTests.cs` | 体积降 2% 到 5% |
| 3.4 | `WuQuantizer` 加透明索引；`PngEncoder` 写 tRNS | `PngLossyPaletteTests.cs` | alpha 保留 |
| 3.5 | `EncodeOptions.cs` 的 GIF 两项；`Quantizer` 与 `Quantizer.MedianCut` 接颜色数 | `GifTests.cs` | 32/64/256 单调 |
| 3.6 | 新 `WebpLosslessEncodeOptions`；`Vp8lEncoder` 与 `Vp8lPredict` 接 effort 档 | `WebpLosslessTests.cs`、`WebpEncodeTests.cs` | 体积下降、像素不变 |

#### 批次 4

| 任务 | 改动文件与函数 | 测试落点 | 额外验证 |
|---|---|---|---|
| 4.1 | `PngDecoder` 加 16 位直出；`Kernels/Expand16` 之外新增大端到小端直写 | `Expand16EquivalenceTests.cs`、`PngDecodeTests.cs`、`HighDepthOutputTests.cs` | 逐通道相等 |
| 4.2 | `PngEncoder` 支持 16 位行组装与滤波；`PngEncodeOptions.BitDepth` | `PngEncodeTests.cs`、`PngColorContractTests.cs` | 自动模式不变 |
| 4.3 | `ImageCodec` 的 `RejectsHighDepthSource` 改按格式能力分派 | `HighDepthOutputTests.cs` | PNG 放行，其余拒绝 |
| 4.4 | `DecodeOptions` 加放宽开关；`ImageSizeLimits` 加绝对上限；入口校验与预算 | `DecodeOptionsTests.cs`、`Robustness/` | 134 MP 可解 |

#### 批次 5

| 任务 | 改动文件与函数 | 测试落点 | 额外验证 |
|---|---|---|---|
| 5.1 | `DecodeError` 加值；`JpegDecoder` 与 `JpegParser` 映射算术编码与 12 位 | `JpegCapabilityTests.cs` | 每值有对应用例 |
| 5.2 | `DecodeOptions` 加 `CancellationToken`；四解码器块级或行级检查 | `DecodeOptionsFacadeTests.cs`、`Robustness/` | 取消返回错误码 |
| 5.3 | `ImageCodec.Encode` 加 `TryMeasureEncodedSize`；各格式复用计数 sink | `SourceStrideTests.cs`、各格式编码测试 | 与 `bytesWritten` 一致 |

#### 批次 6

| 任务 | 文件 | 验证 |
|---|---|---|
| 6.1 | `docs/format-scope.md` 与 `docs/usage.md` 动画节 | 边界值用例 |
| 6.2 | `docs/usage.md` 帧枚举与缩放节 | 示例可运行 |
| 6.3 | `docs/releases/v0.3.0.md`、`docs/usage.md` 默认值表 | 与实现一致 |

## 6. 极致方案

「极致」按可验证判据使用：

| 维度 | 判据 |
|---|---|
| 能力覆盖 | 13 格式 × 读、写、方向、元数据、布局、动画六类，每格有明确状态（已支持、显式不支持、本轮新增）、矩阵行与契约用例 |
| 契约一致性 | 一个语义只有一个入口，一个事实只有一个来源 |
| 性能 | 新增能力不拖慢任何既有判定键；直写路径不慢于转换路径 |
| 质量 | 无损逐字节；有损对拍在门槛内 |
| 可验证 | 每条能力有锁定测试、CI 门禁、AOT 验证 |

### 6.1 五条链路终局

元数据：一次 `TryReadInfo` 返回宽高、位深、方向、ICC 存在性、灰度、无损、帧数。一次 `TryReadMetadata` 返回 ICC、EXIF、XMP 原始块。编码侧用同一个 `ImageMetadata` 与 `MetadataPolicy` 写回。方向在解码与编码两端对称生效。ICC 只读 header 做色彩空间判断。

布局：解码输出 8 种布局（Rgba32、Bgra32、Rgb24、Bgr24、Gray8、Rgba64、Rgb48、Gray16）。编码接受 5 种 8 位源布局，PNG 额外接受 3 种 16 位源布局。几何内核支持 5 种 8 位布局与预乘。直写优先，门面转换只作兼容路径。

动画：三格式共用帧差引擎（变化矩形、局部调色板、disposal 与 blend、循环与延时）。输入保持已合成整画布帧，输出保证回读逐帧合成与源一致。

编码效率：WebP 有损 q75 已达成 ADR-026 判据。JPEG 优化 Huffman 表，体积再降 2% 到 5%，渐进式编码不做。GIF 与 PNG 共用量化与调色板参数。WebP 无损 effort 三档。

韧性：默认 1 亿像素上限、截断即失败、无取消。显式放宽用 `AllowAboveDefaultPixels` 加内存预算与 `CancellationToken`。错误码细分到算术编码、12 位、不支持分量数、取消。

门禁：能力矩阵与选项效果列从代码表生成，每格有契约用例。`verify` 覆盖构建、测试、架构不变量、API 面、struct 基线、AOT 五平台。性能判定只用同批比值。

### 6.2 量化目标

判定口径：

| 维度 | 口径 | 门槛 |
|---|---|---|
| 解码耗时 | 同批 `ours/ref` 比值，两批同向且区间不跨 1.00 | ≤1.00 |
| 编码耗时 | 同上 | ≤1.00 |
| 体积 | 同质量参数对基线产物 | ≤1.05；WebP 有损 ≤1.30 中位、≤1.40 最差 |
| 质量 | 有损 PSNR 差，同解码器解两侧产物 | ≤0.5 dB；WebP 有损 ≥−0.5 dB |
| 内存 | `GC.GetTotalAllocatedBytes(precise: true)` 差分，只包纯库调用 | 解码 0 B/次；编码有上限 |

本方案不改变判定键目标值。已有 `structure-limit` 与 `continue` 行按 `perf-thresholds.md` 的书面理由保留，新增能力不得让这些行继续恶化。判定状态的单一事实源是 `perf-thresholds.md` 的判定动作列。

能力覆盖：

| 能力类 | 当前 | 本轮新增 | 终局 |
|---|---|---|---|
| 读头 Info | 13/13 | 五字段补齐 | 13/13 |
| RGBA8 解码 | 12/13（EXR 走浮点） | 无 | 12/13 |
| 浮点解码与编码 | 2/13（TIFF、EXR） | 无 | 2/13 |
| 元数据读 | 4/13（JPEG、PNG、TIFF、WebP） | 无 | 4/13 |
| 元数据写 | 0/13 | 3/13（JPEG、PNG、WebP） | 3/13 |
| 方向 | 1/13（JPEG） | 2/13（PNG、WebP） | 3/13 |
| 帧 | 3/13 解码与 3/13 编码 | 帧差三格式 | 3/13 |
| 页 | 1/13（TIFF） | 无 | 1/13 |
| 平铺 | 1/13（TIFF） | 无 | 1/13 |
| 16 位输出 | 0/13 | 1/13（PNG） | 1/13 |
| 灰度与 RGB 直写 | 0/13 | JPEG 的 Gray8 与 Rgb24、PNG 的 Gray8 | 3 格 |
| 编码源布局 | 2 种 | 加 3 种 8 位；PNG 加 3 种 16 位 | 8 种 |
| 几何布局 | 2 种 | 加 3 种 8 位 | 5 种 |

新增能力的性能预算（预算按「默认路径零变化、新路径不慢于替代路径」推导，[推断] 条目无历史测量）：

| 能力 | 预算 | 验收方式 |
|---|---|---|
| IR-01 方向 | 默认零变化；开启时整图一次重排 | 默认产物逐字节；开启后与 JPEG 同形态比 |
| IR-02 元数据 | 默认零变化；有元数据时编码耗时 ≤+2% [推断] | 空元数据逐字节；大 ICC 计时 |
| IR-03 读头 | InfoOnly 不触发 ICC 解压；读头耗时 ≤+5% [推断] | 分配计数；InfoOnly 计时 |
| IR-04 预乘 | 默认零变化；开启时缩放耗时 ≤+30% [推断] | 默认产物；开启后同批比值 |
| IR-06 直写 | RGBA 路径零变化；直写不慢于「RGBA 解码 + 转换」 | 同进程交替 A/B |
| IR-08 帧差 | 动画编码耗时 ≤+20%；体积降 ≥15% [推断] | 编码计时；体积对拍 |
| IR-11 16 位 | 8 位路径零变化；16 位直写不慢于「8 位解码 + 升位」 | 8 位判定键；16 位段级测试 |
| IR-21 取消 | 默认零变化；块级检查 | 默认定时；取消用例 |

2026-12-08 实测收口见 `docs/decisions/ADR-035-capability-expansion.md` 性能验收节：IR-02 的固定百分比改为按字节线性（写入带宽 1.4 至 1.7 GB/s），IR-11 按图幅区分（1024² 直写快 23%，512² 在噪声带内），IR-06 的 PNG 灰度直出经整行直拷修复后达标；另补测 IR-13、IR-17、IR-18 三项并登记。

### 6.3 不做的边界

| 项 | 冻结理由 | 复活条件 |
|---|---|---|
| IR-05 4:2:0 质量算法 | ADR-034 物理上限 | 保留 YCbCr 平面的新 API 立项 |
| IR-07 体积冲刺 | ADR-026 公开边界 | 复测后仍明显越线且消费方接受独立里程碑 |
| IR-13 渐进式编码 | 成本 XL、收益 2% 到 5%、与耗时门禁冲突 | 消费方明确要求且接受耗时翻倍 |
| IR-16 容错解码 | 边缘场景、错误恢复风险高 | 出现必须恢复截断文件的消费方 |
| IR-23 CMYK ICC | 固定公式 45.85 dB 可接受 | 专业印刷场景出现可量化色差投诉 |
| IR-24 AVIF | 净室 AV1 成本过高 | 消费方把 AVIF 解码列为硬需求 |
| CMYK 编码与 AVIF 编码 | 需求文档第 7 节已否决 | 出现把 RGB 转印刷色空间的写回场景 |
| 编码器自动决定质量或格式 | 需求文档第 7 节；与可复现固定口径冲突 | 无 |
| ICC 色彩转换 | `requirements.md` §6 | 消费方需要库内完成色彩管理 |

### 6.4 超出需求文档的必要扩展

| 扩展 | 理由 | 落点 |
|---|---|---|
| 语料改脚本生成 | 语料许可纪律要求二进制不入库 | 批次 0 |
| 几何层布局扩展 | IR-06 要求变换支持灰度与 24 位 RGB，需求文档未单列；不改则全链路在变换处断开 | 批次 2 |
| WebP VP8X 容器升级 | IR-02 写元数据的必要前置 | 批次 1 |
| 能力矩阵选项列自动生成 | 手写会漂移 | 批次 1 |
| 动画回读对拍矩阵 | 帧差正确性的唯一可靠判据 | 批次 3 |
| 16 位直写性能门禁 | 防止新路径拖慢 8 位判定键 | 批次 4 |
| 取消零成本验证 | 防止令牌检查进入像素热路径 | 批次 5 |
| 直写与中转逐字节一致锁定 | IR-06 与 IR-11 的正确性基线 | 批次 2、4 |

## 7. 风险登记

| 风险 | 缓解 | 回退 |
|---|---|---|
| 编码元数据改变默认产物 | 默认 `Metadata.Empty` 逐字节对照 | 单提交回滚元数据写入 |
| ImageInfo 字段语义漂移 | 字段语义表进文档，逐字段契约用例 | 修正 parser |
| 16 位直写拖慢 8 位路径 | 按位深分派专用循环，8 位路径零改动 | 关闭 16 位直写，保留拒绝 |
| 帧差与 GIF disposal 冲突 | 改 disposal=1 或按差异选择，回读合成对拍 | 回退整帧编码 |
| 预乘 Lanczos 溢出 | 反预乘前 clamp | 默认关闭 |
| 取消令牌加分支 | 只在块级或行级检查 | 移除检查点 |
| 上限放宽导致内存爆炸 | 显式开关加内存预算 | 默认关闭 |
| API 面一次定不完 | 6.3 冻结不做项 | 2.0.0 |
| 语料许可 | 脚本生成，不入库 | 替换语料 |

## 8. 裁决记录

五项已按最优方案定案，批次 0 直接落 ADR-035 与对应原文修订。

| # | 议题 | 裁决 | 依据 | 落地 |
|---|---|---|---|---|
| 1 | IR-05 | 维持 ADR-034；验收改为「棋盘与分界与同参数行业编码器同档（批次内差 ≤0.5 dB）」；4K 照片差 ≤2 dB 与体积 ≤85% 保留 | 4:2:0 高频色度物理上限；改算法会损害普通照片的色度平滑度 | 3.6 判据改写表；`perf-thresholds.md` 对应行 |
| 2 | IR-07 | 本轮不纳入；批次 0 用当前 HEAD 复测 q85 四类样本，结果进 ADR-026 跟踪；q85 明显越线则另立里程碑 | q75 已达标；q85 单点来自旧基线；ADR-026 已公开不承诺体积 | 批次 0.4；ADR-026 追加跟踪节 |
| 3 | IR-13 | 删除渐进式编码，只做按内容优化的 Huffman 表 | 成本 XL、收益 2% 到 5%、编码耗时接近翻倍，与耗时门禁冲突 | 3.3；批次 3.3 |
| 4 | 版本号 | 1.0.0 | ADR-027 主版本规则；变更面大；API 一次定完 | 4.1 基线更新；`docs/releases/v0.3.0.md` |
| 5 | 既有裁决翻案 | 批准 IR-06 翻 ADR-027 §2 裁决 2；IR-08 翻 ADR-030/031；IR-11 复活 ADR-022 决策 3；IR-10 修订 `requirements.md` §6 | 消费方证据出现；契约归属库侧；帧差可用回读校验；16 位需求命中复活条件 | ADR-035 统一记录，四处原文各加修订节 |

裁决后的文档同步，批次 0 一次完成：

1. 新建 `docs/decisions/ADR-035-*.md`，记录 API 扩容与四处翻案。
2. ADR-030 与 ADR-031 各加修订节：帧差落地，原「不做帧差」结论标注被取代。
3. ADR-022 决策 3 加复活记录：PNG 16 位直写立项。
4. `requirements.md` §6 的「不做 ICC 解析」改为「不做色彩转换，只读 header 与描述」；FR-D-09 与 FR-D-13 同步 16 位与方向范围。
5. `perf-thresholds.md` 的 IR-05 相关行改为同参数同档判据。
6. `docs/format-scope.md` 与 `docs/capability-matrix.md` 随能力表生成更新。

## 9. 与需求文档的差异

| 需求文档 | 本方案 | 原因 |
|---|---|---|
| 按 P0/P1/P2 分五批 | 按能力域分六批 | 同域合并减少接口设计与测试重复 |
| IR-05 要求 4:2:0 质量提升 | 改判据 | ADR-034 物理上限 |
| IR-07 本轮追平基线 | 本轮不纳入，复测后另立 | v0.2.0 后块内 RD 已改变基线 |
| IR-13 同时做优化表与渐进式 | 只做优化表 | 成本与收益不成比例 |
| IR-16 本轮做容错解码 | 后置 | 边缘场景与错误恢复风险 |
| IR-11 与 IR-12 分列 | 合并 | 同一个编码器位深参数 |
| IR-14 与 IR-17 分列 | 合并 | 共用量化与调色板能力 |
| 附录 A 的 30 张入库 | 脚本生成，不入库 | 语料许可纪律 |
