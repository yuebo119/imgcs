# 格式 × 阶段并行资格矩阵

> 状态：D0-03 理论取证稿（2026-12-01）。本文不解除 C-13，不授权在生产代码中引入多线程。
> 用途：为 DG-01 未通过时的候选排序与未来探针设计提供源码证据。
> 记号：`D` 顺序依赖；`B` 屏障；`S` 共享或可变状态；`U` 可独立单元；`R` 当前串行段。
> `[事实]` 来自源码；`[推断]` 是理论可并行性判断，尚未经过并行实现或 A/B 验证。

## 1. 总结论

| 等级 | 格式与阶段 | 结论 |
|---|---|---|
| 天然独立单元 | TIFF strip/tile 的解压、predictor 与写出 | 单元间无预测屏障；当前障碍是循环外复用同一个 `stripBuffer/tileBuffer` |
| 可直接条带化 | BMP 未压缩行、TGA 非 RLE 行、PBM 二进制行、JPEG IDCT/上采样/色彩转换、VP8 最终 RGBA 发射 | 需要 worker 私有缓冲；JPEG/VP8 仍受前置串行段限制 |
| 波前或带 halo | PNG 反滤波/滤波、VP8L 空间预测反变换、WebP 预测残差块 | 依赖上一行或左/上/右上邻居，不能按普通像素条带切分 |
| 不能按普通条带切分 | QOI 全链、GIF LZW、BMP RLE、TGA RLE 解码、JPEG 熵编码、WebP LZ77/位流、PNG 单个 zlib 流 | 需要语法边界、状态重放或确定性合并协议 |

## 2. 解码矩阵

| 格式 | 解析 | 熵解码／反变换 | 写出／散射 |
|---|---|---|---|
| JPEG | `[事实] D/R/S`：marker 与 scan 共用 position，SOS 改写组件表选择。`[推断]` 语法状态必须顺序。 | `[事实] D/S/R`：单 reader、DC predictor、系数平面；渐进 scan 顺序执行，refine 读历史系数。`B`：MCU 行熵解码后才变换；渐进式全部 scan 后才重建。`[推断] U`：DRI restart 区间、MCU 行变换。 | `[事实] D/B/S`：双槽条带、`SavedLastRow`、下一行下光晕。`[推断] U`：带一行 halo 的 MCU 行；RGBA 行写出可并行。 |
| PNG | `[事实] D/R`：chunk 游标、IHDR 状态、IDAT 顺序；CRC 逐块计算。`[推断] U`：chunk CRC；头部和块语法有屏障。 | `[事实] D/R`：单个 `ZLibDecoder` 顺序消费全部 IDAT；全图 inflate 后才反滤波。反滤波依赖上一行；Adam7 pass 顺序推进。`[推断] U`：inflate 后各 pass；非交错图按一波前行，需一行原始 halo。 | `[事实] D`：`ExpandRow` 按 pass 坐标散射，不同输出行不重叠。`[推断] U`：pass 行或输出行。 |
| GIF | `[事实] D/S/R`：块游标、GCE 透明索引、全局/局部调色板顺序；解首帧后返回。`[推断]` 只能顺序找首帧边界。 | `[事实] D/S/R`：LZW 的 previous、nextCode、codeSize、bitBuffer、written 都是流内状态。`[推断]` 普通条带不可行；clear 分段需额外边界扫描。 | `[事实] B/S`：整帧索引解完才展开；透明像素保留旧画布。`[推断] U`：LZW 后按索引行散射。 |
| BMP | `[事实] R`：固定文件头、信息头、调色板解析。`[推断]` 不是并行候选。 | `[事实]` 未压缩路径按源行独立映射；RLE4/8 共享 position、x、y。`[推断] U`：未压缩行；RLE 须先顺序建立命令边界。 | `[事实]` 未压缩行写不同目标行；RLE 已顺序决定像素位置。`[推断] U`：未压缩输出行。 |
| TIFF | `[事实] D/R`：IFD 条目→tags→strip/tile 表；元数据解析先于像素。`[推断] U`：IFD 条目读取。 | `[事实] U/S`：每 strip/tile 独立 Decompress+ApplyPredictor；predictor 仅在单元内从左到右。当前所有单元复用同一个 tile/strip 缓冲。`[推断]` worker 私有单元缓冲即可隔离。 | `[事实] U`：`WriteBlock` 写对应区域，单元间输出不重叠。`[推断]` 单元完成即可写出，无需全图屏障。 |
| WebP | `[事实] D/R`：RIFF 块游标，记录 VP8/VP8L/ALPH 偏移。`[推断] U`：块目录与尺寸字段。 | `[事实] D/S/R`：VP8 token 按宏块行分派，上下文跨行，重建读 left/top/top-right；VP8L 单 bit reader、共享 cache、LZ77 回溯；ALPH 反滤波逐像素。`[推断]` VP8 token 语法可分区，重建只能波前；VP8L 熵段不可普通条带化。 | `[事实] B/S`：VP8 重建→滤波→EmitRgba→ALPH；Emit 复用四个色度行 scratch。VP8L 反变换后整体 BGRA 转换。`[推断] U`：私有 scratch 的输出行。 |
| QOI | `[事实] R`：14 字节固定头。`[推断]` 无有意义的解析并行段。 | `[事实] D/S/R`：previous RGBA、64 项 index、输入/输出 offset、rowRemaining 全链共享；RUN 亦改变状态。`[推断]` 必须顺序重放状态。 | `[事实] D/S/R`：写出与 opcode 状态融合；编码 alpha 扫描后 index/previous/run/position 串行。`[推断] U` 仅限 alpha 扫描归约。 |
| TGA | `[事实] R`：固定头、ID、color map 顺序定位。`[推断]` 无有意义的解析并行段。 | `[事实]` 非 RLE 真彩按行独立；RLE 共用 position、pixel、row、col。`[推断] U`：非 RLE 行；RLE 不可普通条带化。 | `[事实]` `WritePixelAt` 按 row/col 与方向标志写目标。`[推断] U`：非 RLE 原始行输出。 |
| PBM | `[事实] D/R`：ASCII 共用 position；二进制在头后确定 dataOffset。`[推断]` ASCII 需先词法切分。 | `[事实]` ASCII 逐样本读取；二进制按固定 rowBytes/sample 数定位，行转换无跨行状态。`[推断] U`：二进制行。 | `[事实]` 写不同目标行，无跨行预测。`[推断] U`：行；ASCII 解析与转换须保持词法顺序。 |

## 3. 编码矩阵

| 格式 | 前置扫描／解析 | 变换／熵处理 | 最终写出 |
|---|---|---|---|
| JPEG | `[事实] R`：DQT/SOF/DHT/SOS 与量化表构建先于熵段。 | `[事实] U/S`：采样/FDCT 块计算只读源图；block/scratch 复用，熵编码使用每组件 DC predictor。`[推断]` 变换可块并行，须私有缓冲。 | `[事实] D/S/R`：`JpegBitWriter` 的 accumulator、bitCount、position 单例串行。`[推断]` 最终位流不能直接按偏移并行。 |
| PNG | `[事实] D/S/R`：`ChooseColorType` 全图扫描并构建全局 palette/color map。`[推断] U`：局部直方图，确定性归并后才可滤波。 | `[事实] D`：每行五候选滤波读 previous 未滤波行；随后单个 `ZLibStream` 压整个 raw。`[推断] U`：带一行 halo 的滤波波前；DEFLATE 是整流串行屏障。 | `[事实] B`：压缩完才回填 IDAT 长度/CRC，再写 IEND。`[推断]` 包头可预写，压缩产物提交仍串行。 |
| GIF | `[事实] D/S/R`：alpha 扫描→全局 Quantizer.Build→paletteSize。`[推断] U`：局部直方图。 | `[事实] D/S/R`：LZW current、keys/values、nextCode、codeSize、bitBuffer 串行。`[推断]` 无普通条带单元。 | `[事实] B/R`：LZW 完成后才写 sub-block；header/palette/output position 串行。 |
| BMP | `[事实] D`：HasAlpha 全图归约决定 24/32 位。`[推断] U`：行扫描后归约。 | `[事实] U`：RgbaToBgr/Bgra 每行独立。 | `[事实] B/U`：先写文件头；行偏移固定，头完成后所有输出行可独立写。 |
| TIFF | `[事实] R`：无压缩/Deflate 选择决定布局；无全图像素扫描。 | `[事实] U/R`：RGBA→RGB 行独立；Deflate 对完整 raw 单次压缩。 | `[事实] B/U`：压缩完成后才知 total；IFD/头部串行，像素区偏移已知。 |
| WebP | `[事实] D/S/R`：PreparePixels 建 alpha 标志、颜色计数和全局 palette；稀疏遍先于稠密遍。 | `[事实] U/R`：预测残差块只读原图；LZ77 hashHead/hashPrev/position 顺序扫描，Huffman 频次归并。 | `[事实] B/R`：码表完成后单 BitWriter 顺序写；最后整体写 RIFF。 |
| QOI | `[事实] D`：IsOpaque 全图归约决定 channels。 | `[事实] D/S/R`：index、previous、run 逐像素递推。 | `[事实] D/R`：单 position 连续写 opcode；仅 opcode 已决定后的纯字节写出可分区。 |
| TGA | `[事实] D`：HasAlpha 归约决定 bpp。 | `[事实] U`：非 RLE 行独立；RLE 每行从 x=0 重新开始，可独立编码到临时缓冲。 | `[事实] R/U`：非 RLE 行偏移固定；RLE 包长可变，需先得到行长再确定性提交。 |
| PBM | `[事实] D/B`：ASCII 全图 gray/opaque 扫描决定 P2/P3；二进制可能先探首行。 | `[事实] U`：二进制行转换独立；ASCII 行需私有行缓冲。 | `[事实] B/U`：二进制像素偏移固定；ASCII 行长可变，需临时缓冲或预计算偏移。 |

## 4. Core 共享设施

| 设施 | 证据与判断 |
|---|---|
| BufferPool | `[事实]` Rent/Return 使用 Interlocked，大块池为 ConcurrentBag；数组所有权由调用方管理。`[推断]` 池可并发使用，多个 worker 不得共享同一租借数组。 |
| PixelOps | `[事实]` 行/像素转换只读写传入 span；静态向量掩码为 readonly。`[推断]` 行级调用可隔离；归约需确定性合并。 |
| CRC32 | `[事实]` Update 以传入 crc 顺序处理字节；FoldEnabled 是可变静态开关。`[推断]` 独立块 CRC 可并行，增量链本身顺序。 |
| ZlibCompressor | `[事实]` 对完整 raw 创建单个 ZLibStream；IsIncompressible 先做多次试压。`[推断]` 当前是整段串行屏障。 |
| EntropyBitReader | `[事实]` buffer/bitCount/offset 为实例可变状态。`[推断]` 每 worker 独立 reader 可并行，共享一个 reader 不可。 |
| 诊断状态 | `[事实]` Diagnostics.Timing 与各格式诊断字段为静态状态。`[推断]` 生产默认关闭可忽略；诊断模式并行需线程私有槽或归并。 |

## 5. 关键源码锚点

| 格式 | 入口与关键符号 |
|---|---|
| JPEG | `JpegParser.TryParse`、`JpegBaselineDecoder.TryDecode`、`JpegProgressiveDecoder.DecodeScan`、`JpegRowWriter.WriteRows`、`JpegEncoder.EncodeBlock`、`JpegBitWriter.WriteBits` |
| PNG | `PngParser.TryParse`、`PngDecoder.TryDecode`、`PngDecoder.ExpandRow`、`PngEncoder.ChooseColorType`、`PngEncoder.Encode` |
| GIF | `GifCodec.Decode`、`LzwDecoder.TryDecodeCore`、`GifCodec.TryEncode`、`Quantizer.Build`、`LzwEncoder.Encode` |
| BMP | `BmpCodec.DecodeUncompressed`、`BmpCodec.DecodeRle8`、`BmpCodec.TryEncode` |
| TIFF | `TiffParser.TryParse`、`TiffDecoder.TryDecode`、`TiffDecoder.Decompress`、`TiffDecoder.ApplyPredictor`、`TiffDecoder.WriteBlock` |
| WebP | `WebpContainer.TryParse`、`Vp8Decoder.DecodeFrame`、`Vp8Decoder.ReconstructMacroblock`、`Vp8lDecoder.DecodeImage`、`Vp8lEncoder.EncodeCore` |
| QOI | `QoiCodec.TryDecodeInto`、`QoiCodec.TryEncode` |
| TGA | `TgaCodec.Decode`、`TgaCodec.DecodeTrueColorRle`、`TgaCodec.TryEncode` |
| PBM | `PbmCodec.TryParseHeader`、`PbmCodec.DecodeRgbBinary`、`PbmCodec.TryEncode` |

## 6. 对决策门的影响

1. DG-01 若通过，首个试点优先评估 TIFF strip/tile，其次评估 BMP/TGA/PBM 的未压缩或二进制行。
2. JPEG 与 WebP 的并行上限受熵段串行占比限制，必须先取得 Amdahl 数据，不能仅凭可向量化的变换段判断整体收益。
3. PNG 的 inflate 与反滤波屏障、QOI/GIF 的递推状态、WebP LZ77 的回溯匹配，都不适合作为首个并行试点。
4. 在 DG-01 通过前，本文只用于候选排序，不形成生产并行接口或默认行为。
