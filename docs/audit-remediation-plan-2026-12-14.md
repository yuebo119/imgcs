# 全库审计整改方案（2026-12-14）

> 本文只收录**未修复**项。已落地的修复见提交 ac134d2、cf94fad、f414d94，不在此重复。
> 来源：7 个域的源码通读（src 全部文件）加仓库外探针实证（`C:\ai\tmp-probe\audit2026`）。
> 每条给一个推荐方案；放弃的替代方案只在有取舍价值时写一行。
> 位置用符号名定位，不写行号（行号是时点状态，代码变动即失效）。

## 1. 范围与分级口径

| 级别 | 判据 |
|---|---|
| P0 | 不可信输入可触发异常逃逸、越界访问、静默错像素，且有代码路径证据 |
| P1 | 合规围内输入的解码/编码结果错误，或分配放大可被小文件触发 |
| P2 | 语义不一致、错误码口径分裂、契约文档与实现不符 |
| P3 | 可维护性、诊断状态、测试缺口 |

性能项单独按 L1 到 L4 分层，不与缺陷级别混排。

## 2. 缺陷修复项

### A 解析层算术与越界

| 编号 | 位置 | 现象 | 方案 | 验收 |
|---|---|---|---|---|
| A-1 | `TiffParser.Values`（LONG8 元素读取） | 8 字节值截断后做界限校验，超 2GB 的 StripOffsets/TileOffsets 别名到文件头部错误数据 | 已落地（饱和截断）：标量与 `TiffValues` 访问器的 8 字节分支改为超出 int 范围即饱和（负取 -1，超界取 int.MaxValue），单缓冲文件长度不超过 int，下游文件界与尺寸校验统一拒绝。等价于 long 域校验且不改公开面 | 构造 LONG8 偏移等于 2^32+16 的 TIFF，`TryDecode` 返回 `InvalidData` 或 `Truncated`，不得产出图像；锁定测试见 TiffRobustness |
| A-2 | `TiffParser.Values.GetValues` | 计数大于 65536 直接返回空值，与"标签缺失"不可区分；8000×8000 配 16 像素平铺需 25 万条偏移，合法文件被拒 | 去掉 65536 硬顶，改为 `count * typeSize <= data.Length` 与 `count <= int.MaxValue / typeSize` 双校验，按实际 count 分配 | 构造平铺偏移条目数 300000 的合法 TIFF 解码成功；构造 count 溢出条目返回 `InvalidData` |
| A-3 | `TiffParser.GetIntValue` | 宽度/高度等标量标签不校验声明类型，BYTE 或 ASCII 型标签按首字节加填充误读 | 按 type 严格分派（SHORT 与 LONG 之外返回 `InvalidData`），同时校验 count 等于 1 | 宽度标签声明为 ASCII 的样本被拒 |
| A-4 | `TiffParser` ColorMap 分支 | 调色板只查长度至少 3，不核对 `3 * 2^BitsPerSample` 与 SHORT 类型 | 补长度等式与类型校验 | 调色板残缺样本返回 `InvalidData` |
| A-5 | `TiffParser` BitsPerSample/ExtraSamples | 条目不核对数量等于 SamplesPerPixel，`HasAlpha` 可能误报 | 补计数核对，`ExtraSamples` 条目数与超出 SamplesPerPixel 的样本数一致才置 alpha | 构造不一致样本，`ImageInfo.HasAlpha` 为 false 或解码拒绝 |
| A-6 | `IconParser` | 条目偏移不校验是否落在目录区之后，条目区间可重叠，PNG 载荷尺寸与目录声明不交叉核对 | 校验 `imageOffset >= 6 + count * 16` 且区间互斥；对 PNG 条目读 IHDR 交叉核对尺寸 | 构造重叠条目样本被拒 |
| A-7 | `PbmCodec` 二进制头 | 单字节 `\r` 与数据首字节为 13 的场景歧义，可能吞掉 1 字节数据 | 头部空白解析改为：`\n` 单字节、`\r\n` 双字节、`\r` 后必须跟 `\n` 或用 `\n` 收尾，单独 `\r` 返回 `InvalidData` | 头以单独 `\r` 结尾的样本被拒；标准 CRLF 与 LF 样本解码不变 |
| A-8 | `ExrParser` 块表 | 不校验块坐标唯一与覆盖，重复块覆盖写、缺块静默留零 | tiled 路径校验坐标唯一且落在网格内；scanline 路径校验块 y 单调且首尾覆盖 dataWindow；重复或缺失返回 `InvalidData` | 构造重复 tile 与缺块样本均被拒 |
| A-9 | `WebpFrameReader` 画布分配 | `canvasWidth * canvasHeight * 4` 用 int 连乘，安全性依赖域外限额 | 与 C-7 合并，统一经共享分配助手（long 化加校验） | 该文件内单独可证 |

### B 位流与码表合法性

| 编号 | 位置 | 现象 | 方案 | 验收 |
|---|---|---|---|---|
| B-1 | `JpegParser.ParseSof` | 第二个 SOF 静默覆盖帧定义且不清空既有扫描，扫描索引新平面尺寸可错位 | 帧已定义时遇 SOF 返回 `InvalidData` | 构造双 SOF 样本被拒 |
| B-2 | `JpegProgressiveDecoder` 重建 | 末遍反量化用文件最终量化表，扫描间重定义 DQT 时旧扫描系数按新表解释 | 已落地：按分量取最后一次出现扫描的 `JpegScan.QuantTables` 快照（解析层已保存），无扫描记录时回退文件表 | 构造扫描间改 DQT 的渐进样本输出与单表等价；该样本尚未构造，登记为测试缺口（见 F-5） |
| B-3 | `JpegProgressiveDecoder.AcFirst` 与 `AcRefine` | AC 精修游程越过谱尾时静默接受，位流失步后不报错 | 已落地：两处实现同步，`k` 越过 `spectralEnd` 且 `remainingRun > 0` 返回 `InvalidData` | 畸形精修样本被拒；样本构造登记 F-5 |
| B-4 | `JpegParser.FindEntropyEnd` | 遇 `0xFF` 固定步进 2，连续填充 `FF FF` 错位，合法文件可能报 `Truncated` | 改为遇 `0xFF` 读下一字节：`0x00` 跳 2，`0xFF` 跳 1 继续，其他为段结束 | 含 `FF FF D9` 尾巴的合法样本解码成功 |
| B-5 | `JpegHuffmanOptimizer` | `codesize` 数组 33 项，退化频率下深度可超 32，抛索引越界 | 已落地：`Build` 改 `TryBuild`，深度超 32 返回 false，`CountAndOptimize` 整组回退标准表（钳制会破坏 Kraft 合法性，故不钳制） | 既有 139 项 JPEG 测试回归绿；极端分布样本构造登记 F-5 |
| B-6 | `JpegHuffmanTable.TryCreate` | 复核结论：末尾 `code > (1 << 16)` 与逐长度上界在左移保序下等价，子代理所称的短码超界会被已有末端检查拒绝，不构成可利用缺陷 | 保留新加的逐长度显式校验作为防御（语义等价，早失败），不按缺陷修复计入 | 超订阅 DHT 样本已被末端检查拒绝，锁定测试保留 |
| B-7 | `Vp8lHuffman.Build` 与 `DecodeLong` | 不校验 Kraft 不等式，超订阅码长构造冲突快表；流截断时 `ReadBit` 补零续拼，可能拼出伪命中 | 已落地：Build 逐长度校验 Kraft 上界；`Decode` 失败返回 -1（不再以符号 0 兜底），`DecodeLong` 与逐位路径在剩余位不足时失败；Entropy 五处调用点检查负值并返回 `InvalidData` | 既有 170 项 WebP/VP8L 测试回归绿；畸形熵组样本构造登记 F-5 |
| B-8 | `Vp8lDecoder` 三处兜底 | 调色板索引越界返回 0、预测模式越界按 0、meta 组索引越界取组 0，静默产像素 | 已落地：`InverseColorIndexing` 与 `InversePredictor` 改返回 bool（索引/模式表越界、模式值大于 13 均失败），四处调用点（主路径与 alpha 路径）转 `InvalidData`；meta 组越界既有代码已拒绝 | 既有 170 项 WebP/VP8L 测试回归绿；畸形样本构造登记 F-5 |
| B-9 | `Vp8BoolDecoder` | 复核不成立：`split = 1 + ((range-1)*p >> 8) ≥ 1` 且 `range - split ≥ 1` 对 p ∈ [0,255]、range ∈ [128,255] 恒成立，range 无法退化为 0；截断由 `Failed` 与既有检查兜底 | 不改代码，登记为已核查项 | 静态不变式成立 |
| B-10 | `WebpCodec.Alpha`（ALPH 头） | 只取压缩与滤波两位，预处理位（级别缩减）不读不校验，此类 alpha 静默解错 | 已落地：预处理位非 0 拒绝解码（级别缩减逆变换另行立项） | 既有 WebP 测试回归绿；带预处理位样本构造登记 F-5 |

### C 容器与格式语义

| 编号 | 位置 | 现象 | 方案 | 验收 |
|---|---|---|---|---|
| C-1 | `BmpCodec` 头解析 | `BI_ALPHABITFIELDS`（compression 6）放行后落入 `UnsupportedFeature` 死分派，56/108 字节头的 mask 读取代码无入口 | 接受 compression 6 并按已有位域路径解码 | 构造 compression 6 样本解码成功 |
| C-2 | `BmpCodec.Extract` | 通道位宽非 5/6/8 时按右移截断，1 到 4 位与 9 到 15 位通道值域被截顶 | 已落地：统一按掩码值域线性缩放（`(raw * 255 + max/2) / max`），8 位直通；实现移至 `BmpCodec.Bitfields.cs`（file-size 拆分） | 1 位与 10 位通道掩码样本值域正确；锁定测试 `DecodesTenBitChannelMask_ScalesToFullRange` |
| C-3 | `BmpCodec` 16 位 alpha | 16 位 alpha 掩码只保留 0/255 两值 | 随 C-2 落地：16 位 alpha 走同一缩放路径，掩码值域连续 | 16 位 alpha 掩码样本 alpha 与掩码值成比例 |
| C-4 | `TgaCodec` 15/16 位 alpha | `attributeBits > 0` 才报 `HasAlpha`，但解码路径恒计算属性位 | 复核后维持现状并文档化：`attributeBits` 是 TGA 规范声明 alpha 位数的唯一字段，为 0 即文件未声明 alpha，报 `HasAlpha=false` 且输出不透明是正确语义；解码路径计算属性位但被 `WritePixelAt` 丢弃，属无害冗余 | 两样本行为符合规范，无代码改动 |
| C-5 | `TgaCodec` 调色板索引 | `index - First` 越界静默填黑 | 索引落在 `[First, First + Length)` 之外返回 `InvalidData` | 越界索引样本被拒 |
| C-6 | `TgaCodec` 编码尺寸 | 宽高写 16 位时直接截断，大于 65535 无报错 | 已补编码前校验（`InvalidArgument`）。复核：`EncodeRequest.TryPrepare` 的 `IsValid` 已按 MaxEdge 65535 拒绝，本条属防御 | 超限样本被拒（防御项，公开入口报 `DimensionTooLarge`） |
| C-7 | `PbmCodec` `isGrayscale` | P1 到 P6 一律标 `isGrayscale: true`，P6 彩色图误报灰度 | 已落地：彩色类型（P3/P6）保守报 false。放弃"扫描判定全灰"分支（InfoOnly 不扫全图，两种模式报告须一致） | 彩色 P6 报告 false；锁定测试 `ColorP6_DoesNotReportGrayscale` |
| C-8 | `GifCodec.Decode` | 既无局部调色板也无全局调色板的图像静默解为全零色 | 已落地：调色板为空时返回 `InvalidData` | 空调色板样本被拒；锁定测试 `Decode_ImageWithoutAnyPalette_ReturnsInvalidData`（该样本在 LZW 层同样会被拒，测试锁行为不断言具体层） |
| C-9 | `GifFrameReader` disposal=2 | 恢复为全透明而非规范要求的逻辑屏幕背景色 | 已落地：头部解析输出背景索引，disposal=2 填背景色（无全局盘或索引越界时透明黑）；`ClearRect` 改为 `FillRect` 支持 32 位填充 | 指定背景色的动画处置区域颜色正确；两帧样本构造登记 F-5 |
| C-10 | `PngFrameReader` APNG | blendOp 非 0/1 按 OVER 处理，fcTL 与 fdAT 序号不校验连续性 | 已落地：处置 0..2 与混合 0..1 之外拒绝；fcTL 与 fdAT 序号从 0 连续递增，断档返回 `InvalidData` | 两个畸形动画样本被拒；样本构造登记 F-5，本库自产 APNG 往返测试回归绿 |
| C-11 | `PngParser` PLTE 与 tRNS | 出现顺序与重复不校验，tRNS 长度不按颜色类型校验 | 已落地：PLTE 限 IHDR 后首个 IDAT 前且唯一；tRNS 限首个 IDAT 前、唯一，长度按颜色类型（调色板 1 到条目数，灰度 2，真彩 6，带 alpha 类型禁止） | 锁定测试 `PlteAfterIdat_ReturnsInvalidData` 与 `TrnsOnAlphaColorType_ReturnsInvalidData` |
| C-12 | `PngParser` 零长 IDAT | 零长 IDAT 直接判 `InvalidData`，宽松解码器可跳过 | 已落地：零长 IDAT 跳过并保持首个非空 IDAT 的起止 | 含零长 IDAT 的样本解码成功；锁定测试 `DecodesWithZeroLengthIdatChunk` |
| C-13 | `ExrParser` 属性 | 重复属性静默覆盖，chlist 空名终止符不强制 | 已落地：属性名重复返回 `InvalidData`（序号比较），chlist 必须以空名终止 | 两个畸形样本被拒；样本构造登记 F-5 |
| C-14 | `ExrParser` `BitsPerChannel` | 任一通道非 HALF 即报 32，混合类型误报 | 已落地：只按 R/G/B 主通道判定，附加通道（Z、mask 等）不参与 | 混合通道样本位深符合主通道；样本构造登记 F-5 |
| C-15 | `TiffMetadata` | 只认 magic 42 与 12 字节条目，BigTIFF 的 ICC 与方向恒报缺失 | 已落地：全部读取路径经 `TiffLayout`（魔数 43、20 字节条目、8 字节计数与偏移）；三处 IFD 遍历收敛到 `TryOpenIfd` | 锁定测试 `BigTiff_ReadsOrientationAndIccFromIfd0` |
| C-16 | `TiffCodec` 多页 | 每页复用首页的 Orientation 与 ICC | 已落地：`ReadOrientation`/`HasIccProfile` 加 `pageIndex`（沿 next IFD 链定位），`TryDecodePage` 传目标页 | 锁定测试 `ReadOrientation_PerPage_ReadsTargetIfd` |
| C-17 | `Vp8LoopFilter` | 逐宏块交替垂直与水平滤波，与规范的帧级两遍序不一致 | 已裁决维持现状并文档化（2026-12-14）：既有 `Vp8DecoderConformanceTests` 已把与独立解码的差异锁在 PSNR ≥45 dB、maxErr ≤2，说明该类偏差在 2 LSB 内；帧级两遍需整帧加宏块模式图驻留，会破坏现有行流式内存模型，改动面与内存代价远大于 2 LSB 的可感收益。复活条件：消费方要求 VP8 解码逐位一致，或 maxErr 门禁需要收紧到 0 | 质量包络由 conformance 测试承担；偏差在方案文档登记 |
| C-18 | `AniParser` | 不看 anih 帧数，从非 fram 列表的块取帧 | 明确不修：本库 ANI 能力范围是"识别容器并解首帧"（format-scope 已写明），首帧位置宽容度不改变可解性；anih 时间轴解析属动画能力，另行立项 | 现状与能力声明一致 |

### D 选项与契约口径

| 编号 | 位置 | 现象 | 方案 | 验收 |
|---|---|---|---|---|
| D-1 | `BufferPool.Return` | Release 无所有权校验，外来数组归还后会被下个租借者覆写；`SourceView.Dispose` 字段 readonly 导致非幂等 | 已落地（固定开地址表方案）：1024 槽约 8 KB 静态表加全局锁，登记在借数组，归还先验所有权，外来数组只计 `ForeignReturns` 不入池；表拥挤时放弃登记（归还按外来处理，安全侧）。`SourceView.Dispose` 归还后置空，幂等 | 新增锁定测试 `Return_ForeignArray_IsNotPooledAndCounted` 与 `Return_RentedArray_StillReusedAfterOwnershipCheck`；EXR 分配门禁与全量测试绿。锁开销按在借次数计（每图个位数到几十），无逐像素成本 |
| D-2 | `DecodeRequest.TryPrepare` 与 `TryPrepareFloat` | `MaxWorkingSetBytes` 只比输出像素缓冲，文档承诺的行缓冲与格式内部状态未计入 | 已落地（取改文档）：`DecodeOptions.MaxWorkingSetBytes` XML 注释改为明确"按输出像素缓冲估算，行缓冲与格式内部状态另计" | 口径与实现一致；既有 `DecodeLimits` 与 `Tp15Tp16` 测试回归绿 |
| D-3 | `DecodeOptions.Equals` | 按钳制后的 `EffectiveMaxPixels` 比较，与 `MaxPixels` getter 不一致 | 复核后维持现状：等价性按生效值由 TP10/T-G21 锁定（行为相同的实例应判等），改 getter 改变公开行为属破坏性变更，登记 ADR 候选而非本轮修 | 既有等价性测试保持绿；分歧见本文第 6 节 |
| D-4 | `ImageMetadata.Equals` | 用原始 `_orientation` 比较，`default` 与显式 1 判不等 | 已落地：`Equals` 与 `GetHashCode` 按 getter 归一值（0 等价 1） | 既有元数据测试回归绿 |
| D-5 | `DecodeOptions.PixelFormat` | init 直写无 `OptionGuard`，未定义值延后到门面才拒 | init 校验 `OptionGuard.Defined` | 未定义枚举值在构造点抛 |
| D-6 | `EncodeRequest` | `bpp == 0 ? 4 : bpp` 把未定义布局 fail-open 当 Rgba32 | 未定义布局返回 `InvalidArgument` | 未定义布局样本被拒 |
| D-7 | `ImageCodec.Pages` `TryReadPageCount` | 页数为 0 返回 false 但 `error` 为 `None` | 已补 `InvalidData`。复核：`TryWalkIfdChain` 对 `offset <= 0` 已返回错误，页数为 0 的成功路径实际不可达，本条属防御 | 失败必带错误码（防御项，无独立样本） |
| D-8 | `ImageCodec.Animation` 单帧回退 | 单帧路径原样透传 `options`，`PixelFormat` 非 Rgba32 时帧像素长度与 `AnimationFrame` 宣称的 RGBA8 不符 | 已落地：非 Rgba32 输出返回 `UnsupportedFeature`，不静默改写调用方选项 | 拒绝行为已实现；锁定测试待补（F-5） |
| D-9 | 图像处理错误码 | `Crop` 先查目标容量后查矩形；`ResizeToMode` 与 `Thumbnail` 失败时输出尺寸留非零；`Quantize` 入口无尺寸门禁 | 已落地：`Crop` 参数先于容量；`ResizeToMode` 与 `Thumbnail` 失败时输出尺寸置 0；`Quantize` 门禁登记 E 组 | 三条锁定测试（`Crop_RectOutOfRange...`、`Failure_ZeroesOutput` 等）回退即红 |
| D-10 | `ImageOps.Pad` | 目标小于源时静默居中裁剪 | 已落地：返回 `InvalidArgument`（填充语义不包含裁剪） | 锁定测试 `Pad_DestinationSmallerThanSource_IsInvalidArgument` |
| D-11 | `ImageOps.GetRotateSize` | `(int)Floor` 溢出后 `Math.Max(1, ...)` 钳成 1，返回成功 1×1 | 已落地：double 转 int 前饱和为 `int.MaxValue`，由既有尺寸门禁报 `DimensionTooLarge`（不改签名，不抛异常） | 锁定测试 `GetRotateSize_HugeSource_ReturnsDimensionTooLarge` 回退即红 |
| D-12 | `Resampler` 权重表 | 缓存 64 项无字节上限，最坏约百 MB 常驻 | 已落地：数量与总字节双预算（8 MB），超限从队尾淘汰并维护字节计数 | 既有缩放与稳态分配测试回归绿 |

### E 图像处理语义

| 编号 | 位置 | 现象 | 方案 | 验收 |
|---|---|---|---|---|
| E-1 | `WuQuantizer` | 忽略 alpha，透明像素以其 RGB 进直方图，有效色被挤占 | 已落地：直方图阶段跳过 `alpha == 0`，全透明图回退按 RGB 建表（单色合法用例）；四张表复用与索引数组池化拆为性能项 P4-8（正确性优先） | 锁定测试 `FullyTransparentPixels_DoNotPollutePalette`；全透明 PNG 调色板测试回归绿 |
| E-2 | `Quantizer.MedianCut` | 切分点按元素个数对折，高频色扎堆时切出空心盒 | 切分点改按像素计数累计到一半的位置 | 调色板质量在同一语料下 PSNR 不降 |
| E-3 | `Quantizer` 快速路径探测 | 按扁平 `p*4` 索引扫前 4096 像素，忽略 stride，带填充源图样本漂移导致快路径误判 | 探测改为按行切片遍历 | 带 stride 填充的源图探测结论与全量扫描一致 |
| E-4 | `Quantizer` 透明索引 | `(byte)palette.Length` 在调色板满 256 时回绕为 0 | 调色板项数上限收到 255，或透明索引钳到 255 | 256 色加透明的边界样本正确 |
| E-5 | `Compositing.ApplyMask` | alpha 走线性 Mix，与 `Blend` 的 source-over 口径不一致 | 统一为 source-over 并更新文档与测试 | 半透明遮罩叠加 alpha 与 Overlay 一致 |
| E-6 | `OrientationTransform.Apply` | orientation 为 1 时直接返回不写目标，与"写满目标"契约矛盾 | 已落地：orientation 1 与非法值执行整行拷贝，契约成立 | 既有 Orientation 测试回归绿（门面层对 1 走 ConvertLayout 快路径，不受影响） |
| E-7 | `ImageOps.Transform` | 90/180/270 度旋转逐像素 Slice 与逐字节循环，同类语义在 `OrientationTransform` 已有整行路径 | 复用整行拷贝路径，90 度用整行反序 | 产物逐字节一致，段级对照确认提速 |
| E-8 | `ImageOps` Pad 背景填充 | 逐像素 `WriteUInt32` | 按 4 字节模式构造一行后 `Span.Fill` 或整行重复拷贝 | 产物一致，大目标填充提速 |
| E-9 | `MetadataWriter.StripXmpGps` | 按行删除含 `exif:GPS` 的行，单行 XMP 包会连带删除全部 XMP | 改为 XML 感知的属性级删除（定位 GPS 属性节点与所属 rdf:Description 内相关项），无法解析时按策略整体移除并在文档说明 | 单行 XMP 样本保留非定位属性 |
| E-10 | `Resampler.SumPi` 与权重注释 | 注释称参数须非负但与实现不符；`Resampler.Row` 称 count 不超过 16 但 Build 无上限；`sum <= 0` 分支不可达且修复形态扭曲 | 注释改为与实现一致；`sum <= 0` 分支改为 `Debug.Fail` 后回退均匀权重或直接删除 | 注释与实现核对通过 |
| E-11 | `Resampler.Premultiply` strip 租借 | 无 64 MB 硬顶且乘积在 int 域，极端纵缩溢出 | 与主路径同口径：long 乘积加硬顶拒绝 | 极端宽高比样本返回 `ProcessingError` 而非抛异常 |
| E-12 | `ImageOps.FillBox` | 租借前只查 `int.MaxValue`，不查 `MaxEdge` 与 `MaxPixels` | 计算 fill 尺寸后立即 `ImageSizeLimits.IsValid` 检查 | 中间量超限样本在分配前被拒 |

### F 测试缺口

| 编号 | 缺口 | 方案 |
|---|---|---|
| F-1 | 预乘 Nearest 路径（`ResizeNearestPremultiplied`）零覆盖 | 加往返误差锁定（构造已知 alpha 图，断言过预乘与去预乘后的最大误差） |
| F-2 | Sepia、Overlay、ResizeToMode 四模式、Quantize 抖动只有"两次一致"或"尺寸正确"式断言 | 每处补单像素金值或误差总量断言 |
| F-3 | JPEG 16 位 Alpha 掩码路径、BMP 16 位 alpha、TGA attributeBits 为 0 | 各补一个值域断言 |
| F-4 | GIF 快速路径 stride 场景、Orientation Apply 契约 | 各补一个契约测试 |
| F-5 | EXR 重复块与缺块、VP8 环滤顺序 | 随 C-8、C-17 落地的样本纳入回归 |

## 3. 性能优化方案

预期值均为 [推断]，以同批实测定级，不写入阈值表。

### 3.0 批次执行规约（2026-12-14 裁决）

剩余项整批立项，按「先测占比、后改代码」推进，不再逐项零散试改。顺序与停止条件：

| 批次 | 项 | 首个动作 | 停止条件 |
|---|---|---|---|
| B1 | P1-6 EXR 块列表、P1-5 PNG 行滤波预筛 | 各建一个段级占比探针（EXR 编码总时长与块拷贝占比、PNG 编码滤波段占比） | 目标段占比低于 10% 即登记证伪或搁置，不改代码 |
| B2 | P1-3 VP8L 多遍合并、P1-4 VP8 写位融合 | 先用 `webp-ll-entropy-split` 与 JP8 现有段归因确认各遍占比 | 体积与产物哈希变化需同时通过，画质按无损逐字节或 PSNR 门槛 |
| B3 | L3 项（P3-1 到 P3-12） | 按「热点乘缺口」取前 3 项各建沙盒 | 段级比值低于 1.05 或噪声带内即停。已裁决：P3-2 全部落地（缩放 1.17×、模糊 1.45×）；P3-1 语料无 Sub/Average 搁置；P3-4 位精确约束不采纳；P3-3 暂缓 |
| B4 | L4 项（P4-1 到 P4-8） | P4-1 程序集边界先建图评估调用面，P4-4 诊断开关先清点 | 需单独 ADR 或用户裁决才动结构性项 |

每个落地项保持现有四项提交规范（基准键、同批比值、产物哈希、阈值），回退项登记 `perf-falsified-index.json`。

### L1 消除重复遍历（同一份数据处理两遍）

| 编号 | 位置 | 改动形态 | 预期 |
|---|---|---|---|
| P1-1 | `JpegEncoder` Huffman 统计遍与发射遍 | 已落地：统计遍缓存量化系数（short，走 BufferPool，1080p 420 约 12.5 MB），发射遍回放，省第二遍采样与变换。ab-verify 两批同向：0.8895 与 0.8955（末批判定 1.12× 更快，噪声带 10 到 13%）。三采样档（420/444/gray）产物逐字节一致 | 复杂路径保留原采样实现作非优化档；优化档收益约一成 |
| P1-2 | `TiffCodec` 平铺编码 | 已证伪并回退：单遍压缩加草稿缓冲的写法 ab-verify 实测 1.2540×（基线 33.0760 对 41.4785 ms，±2.00%），每块压缩成本低于大缓冲拷贝成本。登记 BL-153。探针此前未开 Tiling 已连带修正 | 不再推进；复活条件见 `perf-falsified-index.json` BL-153 |
| P1-3 | `Vp8lEncoder` 多遍 | 已证伪并回退（2026-12-14）：Default 改单遍全模式稠密，五语料三种子实测体积回归 PhotoLike +31.4% 到 +37.9%、Gradient +61.3%、MixedPanels +1.8% 到 +2.2%，仅 UiLow 与 WhiteNoise 持平（加速 1.2 到 1.5×）。根因是稀疏遍输出的预测模式候选直接决定稠密遍体积，跳过它等于丢掉模式引导。登记 BL-154 | 不再推进；复活条件：找到不依赖稀疏遍的模式候选来源（如从稠密首遍统计反推），或有比模式引导更便宜的替代 |
| P1-4 | `Vp8Encoder` Record 与 Emit | 复核不成立（2026-12-14）：现存结构已是「分析遍一次遍历完成决策、重建、量化、token 记录与统计」，Emit 只是按记录的两个分区写位。不可融合的硬约束是 VP8 帧头携带由全帧统计更新后的系数概率（`stats.ApplyTo` 在 AnalyzePass 后、EmitPass 前），先于任何 token 写出；把写位并入分析会用到旧概率，概率更新语义失效。登记 BL-155 | 不再推进；复活条件：出现无需全帧统计的概率模型或分层分区写位方案 |
| P1-5 | `PngEncoder` 行滤波 | 两形态均已裁决（2026-12-14）：第一形态（去整行拷贝）产物不变但 1.0014 无收益，已回退；第二形态（两候选预筛）按逐滤波器成本探针（`png-filter-cost`）判定收益上界不足：Paeth 与 Average 合计占滤波成本约 69%，可安全跳过的一侧仅 Average/Sub/None，折算到编码总时长上界约 4%，低于 5% 门槛；跳过 Paeth 虽省约 7% 但体积回归风险高 | 不实施；复活条件：消费方对编码耗时敏感度高于体积，或出现比绝对值和更准的滤波代价模型 |
| P1-6 | `ExrEncoder` 块列表 | 占比探针（2026-12-14，`exr-enc-copy-share`）：640×360 PhotoLike 编码 18.37 ms，等价数据量拷贝 0.0015 ms，占比 0.01%，远低于 10% 停止条件 | 按规约搁置，不实现；整表拷贝不是耗时来源，`List<byte[]>` 的 GC 收益亦无法支撑改动 |

### L2 算法级复杂度

| 编号 | 位置 | 改动形态 | 预期 |
|---|---|---|---|
| P2-1 | `EntropyBitReader.Position` | 复核不成立（2026-12-14 实测）：重扫的累计代价为 Σ当前偏移，重启间隔为常数时等于数据总字节的约一半，本身就是线性，不存在 O(n²)。ab-verify jpeg-dec-restart（重启间隔 8、1080p）实测 1.0001（噪声带 ±4.49%）。增量游标改动已回退 | 不改代码；探针 `jpeg-dec-restart` 保留作重启路径回归 |
| P2-2 | `Vp8lDecoder` meta-Huffman 示例 | 待样本：行列位置增量改写已实现并过全部 WebP 测试，但 ab-verify webp-lossless-dec（1920×1080 参照无损流）实测 1.0118（噪声带 ±2.00%），说明该流未启用 meta 熵图组（groups 为 null 时 x/y 不参与）。需先找到或构造含 meta-Huffman 的语料再判定；增量改写已回退避免未验证复杂度 | 样本缺口登记；构造 meta 流后重做 |
| P2-3 | `Quantizer.Dither` 最近色 | 关闭（2026-12-15）：分桶比较改变最近色判定，属产物变化；GIF 抖动为可选档且无对应性能键，按规约不立项 | — |
| P2-4 | `Quantizer` 直方图路径 | 已落地（2026-12-15）：`hasExact` 常量分支短路空字典的每像素 `TryGetValue`，逐像素等价；GIF/量化测试回归绿 | 无行为变化 |
| P2-5 | 门面解码入口 | 关闭（2026-12-15）：重复头解析只发生在非 Rgba32 布局或方向生效的路径，判定矩阵走 Rgba32 直通，收益不可测且解析相对解码为小头；不立项 | — |
| P2-6 | `TiffParser` 多页定位 | 关闭（2026-12-15）：仅页数极多时显性，无探针；单页与常规多页的页链长度小，不立项 | — |
| P2-7 | `PngMetadata`、`PngFrameReader` 轻量入口 | 关闭（2026-12-15）：元数据与动画信息入口不在判定矩阵，相对解码量级可忽略，不立项 | — |

### L3 SIMD 与数据布局

| 编号 | 位置 | 改动形态 | 预期 |
|---|---|---|---|
| P3-1 | `Png.Kernels.Unfilter` | Sub 与 Average 的无依赖段向量化；Paeth 补 bpp=3 特化（Shift+Mux），现在是全标量 | 常见 RGB8 PNG 解码受益 |
| P3-2 | `Resampler.Row` 与 `Convolution` | 已全部落地（2026-12-14）：4 通道装载抽为 `PixelLoad.Load4`（单次 4 字节读加两级零扩展），重采样与卷积两处共用。缩放：两批同向 0.8390 与 0.8582（1.17 到 1.19×）；高斯模糊：0.6913（95.04 到 65.71 ms，1.45×，噪声带 ±2.00%）。输出哈希：Lanczos3/Bicubic/Bilinear 与 GaussianBlur/UnsharpMask 新旧全部一致 | 卷积受益更大，因其 tap 数随 sigma 增长 |
| P3-3 | `Filters` Rgba32 快路径 | 已全部落地（2026-12-14）：Opacity 改整行 memcpy 后只算 alpha（opacity 键 0.5491，1.82×）；Saturation 4 像素批向量化，`/1000` 与有符号 `/100` 用「上取整魔数乘加校正」精确复现（`8389>>23`、`5243>>19`，误差上界 <0.012，`q*除数>被除数` 时回退一位），saturation 键两批同向 0.3658 与 0.3538（11.49 到 4.07 ms，2.83×，末批噪声带 ±2.82%）。新增等价测试 14 组（65×63 随机像素 × 14 个百分点）逐字节对照标量公式；滤镜探针 9 组输出哈希新旧一致 | 两个键均超过 5% 门槛；向量路径只在 4 像素对齐段启用，尾部走标量 |
| P3-4 | `AffineTransform` 与 `Rotator` | 裁决不采纳（2026-12-14）：每像素两次 double 除法的优化路径是预乘逆矩阵系数，`(m22*dx - m12*dy)/det` 与 `cx*dx + cy*dy` 的 IEEE 舍入不同，会改变产物（最近邻取整与双线性权重都会变），违反位精确要求；保留除法则只能去掉逐像素 Slice，收益低于 5% 门槛。SIMD 除法仅 AVX-512 有，标量除法的精确仿真不会更快 | 维持现状；若将来允许旋转/仿射的产物变化（如新增可选快速模式），再评估逆矩阵预乘 |
| P3-5 | `TiffDecoder` 16 位与灰度写出 | 不采纳（2026-12-15）：`(v * 255 + 32767) / 65535` 改定标乘加会改变舍入结果，违反位精确；除法的等价魔数仿真（`v*255+32767` 上界 16.7M，需 64 位魔数乘）成本高于收益 | — |
| P3-6 | `Jpeg` IDCT 与 ChromaSample | 搁置（2026-12-15）：本机无 ARM64 硬件，可移植改写无法验证收益且存在产物风险；x64 路径已有专有加速，不立项 | — |
| P3-7 | `ExrDecoder` half 转换 | 搁置（2026-12-15）：EXR 解码不在判定矩阵键，无探针；先满足规约前提（占比测量）再议 | — |
| P3-8 | `Vp8lDecoder` 短距离复制 | 搁置（2026-12-15）：需含距离 2 到 7 的语料，现语料未覆盖该形态（判定流 Gradient 为 m2 上邻且 distance 模式未举证），不立项 | — |
| P3-9 | `BmpCodec` 32 位标准路径 | 关闭（2026-12-15）：无 BMP 段探针，解码相对判定矩阵非热点；保持现状 | — |
| P3-10 | `TgaCodec.EncodeRle` | 关闭（2026-12-15）：合并 `SamePixel` 与 `MeasureRlePayload` 属实现去重非性能项；无 TGA 编码探针，不立项 | — |
| P3-11 | `Filters.Helpers` Hue 与 Colorize | 不立项（2026-12-15）：hue 37.7 ms 是热点但其整数近似或 LUT 会改变数值模型，需画质对照；按"画质不降"约束不采纳近似，LUT 维度 256³ 不可行 | — |
| P3-12 | `Convolution` 边界带 | 关闭（2026-12-15）：默认 sigma 2.0 下边缘带宽度约 2 两倍半径比宽度 1920 占比不足 1%，大 sigma 场景无判定键；不立项 | — |

### L4 架构与内存纪律

| 编号 | 位置 | 改动形态 | 理由 |
|---|---|---|---|
| P4-1 | Core 与 Codecs 程序集边界 | 不立项（2026-12-15）：合并程序集会破坏现有的依赖方向测试与包面（Abstractions/Core/Codecs 分层），属架构变更须 ADR；跨程序集调用成本已有既有记录，未达到触发重构的实测收益 | 需 ADR 后再议 |
| P4-2 | VP8 编码缓冲 | 已落地（2026-12-15）：header 与 token 缓冲走 BufferPool 分级池，编码结束 finally 归还；WebP 与分配测试回归绿 | 去掉每帧 LOH 新建 |
| P4-3 | GIF 帧读取 | 部分落地（2026-12-15）：删除 BuildPaletteTable 死分配（每帧 1 KB，建而不用）；每帧索引平面与局部盘拷贝属动画枚举分配，未做（无分配门禁覆盖该路径，改动收益小） | 死代码清除 |
| P4-4 | 诊断开关收敛 | 裁决暂缓（2026-12-14）：全仓 46 个可变静态开关，测试与探针实际翻转的只占少数且探针均为独立进程，并行污染目前无实证；全量转 ThreadStatic 需为约 17 个非零默认值开关引入可空属性包装（`[ThreadStatic]` 带初始化器只对首线程生效，直接加属性会静默改变其它线程的默认值），并会让多个文件越过 400 行门禁。触发条件：出现并行测试或并行调用翻转开关的用例，或新增 async 入口 | 届时分批转换，优先级为被测试翻转的开关 |
| P4-5 | 布局与元数据原语 | 关闭（2026-12-15）：stride 公式与 IFD 遍历已在前批收敛（DestinationGuard/SourceGuard 与 TiffMetadata.TryOpenIfd）；Orientation 三数据源为门面设计使然，不是性能项 | — |
| P4-6 | `ComponentPlane.Coefficients` | 已落地（2026-12-15）：`ComponentPlane` 增 `allocateCoefficients` 参数，渐进路径传 false 跳过整图系数租借；JPEG 测试回归绿 | 省每分量整图系数分配 |
| P4-7 | PNG 解码行流式 | 不立项（2026-12-15）：需压缩库滑动窗口级重构且无探针证明整图 raw 缓冲区占比（PNG dec 主要成本在反滤波与 inflate，历史段归因已覆盖），先探针条件未满足 | — |
| P4-8 | `WuQuantizer` 表复用 | 关闭（2026-12-15）：四张 1.15 MB 表为零初始化数组分配，复用需逐调用 Array.Clear 等量写，收益在 GC 压力非耗时；无量化性能键，不立项 | — |

## 4. 明确不修（保留现状并文档化）

| 项 | 现状 | 理由 |
|---|---|---|
| QOI 结束标记严格校验 | 缺失结束标记或带尾随填充即拒 | 规范规定结束标记为流固定组成部分，严格口径错误分类清晰 |
| GIF LZW 输出写满即成功 | 不要求 EndInformation | 宽容策略对截断文件给出可用像素，属产品取舍 |
| WebP InfoOnly 用 VP8X 画布尺寸 | 不与帧实际尺寸核对 | 容器画布是权威尺寸，帧小于画布合法 |
| TIFF Predictor 2 编码侧 | 不写入 Predictor 2 | 差分破坏压缩率，历史裁决保留 |

## 5. 执行顺序与验收协议

1. 第一批取 P0 与 P1 中改动局部者：A-1、B-1、B-2、B-4、B-6、C-1、C-5、D-5、D-6、D-7。每条一个提交，附构造样本测试。
2. 第二批做契约与语义族：D-1 到 D-12、E 族。D-1 是结构性改动，改前用 code-review-graph 建图确认调用方。
3. 第三批做测试缺口 F 族，随对应缺陷项一起落地。
4. 性能按 L1、L2、L3、L4 顺序，每项独立提交。性能提交四项齐全：基准键、同批比值、产物哈希、阈值判定。L4 的结构性改动改前建图，改后跑全量基准与五平台 AOT 探针。
5. 每项验收以"锁定测试先红后绿"为准；纯性能项以同批比值加产物哈希为零变化为准。

## 6. 需裁决的分歧点

| 项 | 分歧 | 建议 |
|---|---|---|
| C-17 VP8 环滤顺序 | 改帧级两遍会改变产物，与"画质不降"约束的度量口径相关 | 先做同批画质指标对照，产物变化在指标内才合入 |
| D-2 工作集预算口径 | 改文档还是补系数估算 | 推荐改文档（不扩公开面，口径可验证） |
| D-8 动画单帧非默认布局 | 内部强制 Rgba32 还是拒绝 | 推荐拒绝（不静默改写调用方选项） |
| P1-1 系数缓存形态 | 条带滚动还是整图缓存 | 推荐条带滚动（内存有界，与现有 `ComponentPlane` 结构一致） |
| P4-7 行流式 inflate | 改动面大，收益未证 | 先做探针确认整图中间缓冲的读写占比，再决定立项 |
