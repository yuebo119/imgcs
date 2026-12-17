# 需求文档

> 状态：v1.6 定稿（2026-12-02，新增 EXR 浮点编解码；其余范围不变）。任何范围变更须改本文件并同步 `docs/format-scope.md`。
> 本文件是功能与非功能需求的唯一事实源；性能阈值细节在 `docs/performance-plan.md`，能力边界在 `docs/format-scope.md`。

## 1. 项目目标

提供一个纯托管 C# 图像编解码库，在 Windows x64 上对 13 种格式的解码与编码吞吐不慢于同机基准项目基线（`bench/baselines/`，ADR-008；2026-11-19 起对照体系退役为单一外部基线），保持零分配解码路径，以 NativeAOT 为默认发布形态。

目标按优先级排列，冲突时上位覆盖下位：

| 优先 | 目标 | 判据 |
|---|---|---|
| 1 | 正确性 | 无损格式逐字节一致；有损格式与精确参考的偏差在 2.4 的容差内 |
| 2 | 鲁棒性 | 截断、损坏、超大尺寸输入不得崩溃、不得越界读写、不得无界分配 |
| 3 | 性能 | 每个基准键达到 `docs/performance-plan.md` 的验收线 |
| 4 | 内存 | 解码默认零分配（写出到调用方缓冲）；编码分配有上限 |
| 5 | 可移植 | x64 为主路径；ARM64 保持可编译与正确性，性能不作首版承诺 |

## 2. 功能需求

### 2.1 解码

| 编号 | 需求 | 验收方式 |
|---|---|---|
| FR-D-01 | 从 `ReadOnlySpan<byte>` 解码为 RGBA8 像素流 | 无损格式逐字节对拍；有损格式按 2.4 的重建精度判据 |
| FR-D-02 | 解码到调用方提供的目标缓冲（`TryDecodeInto`） | 目标缓冲足够时零分配（以 `GC.GetTotalAllocatedBytes(precise: true)` 差分判定） |
| FR-D-03 | 读取图像头信息而不完整解码（宽、高、像素格式、位深） | 每格式至少一个头部用例 |
| FR-D-04 | 13 种格式的渐进式/分块/交错变体按 `format-scope.md` 的支持矩阵处理 | 矩阵内每格一个用例；矩阵外必须显式报不支持，不得静默产出错误像素 |
| FR-D-05 | 截断输入返回失败而非抛异常或崩溃 | 每个格式至少 3 个截断位置（头尾、数据段中间） |
| FR-D-06 | 损坏输入（非法熵流、越界索引、循环引用）在有限步内失败 | 每格式至少 2 个畸形样本；要求不超时、不越界 |
| FR-D-07 | 模糊测试：每格式至少一个种子语料目录，变异输入连续运行不得崩溃、不得超时、不得无界分配 | 每格式连续运行 30 分钟无崩溃与超时，覆盖路径数入台账 |
| FR-D-08 | 高位深输入（16 位 PNG/TIFF/PBM）输出到 RGBA8 时按四舍五入归一化：`(v * 255 + 32767) / 65535`，等价于 `(v + 128) / 257` | 16 位阶梯用例（0、1、128、32767、65535 与随机采样）逐值核对 |
| FR-D-09 | 输出像素布局可配置：`DecodeOptions.PixelFormat` 支持 Rgba32（默认）、Bgra32、Rgb24、Bgr24、Gray8 五种 8 位布局，以及 Rgba64、Rgb48、Gray16 三种 16 位布局；非 Rgba32 允许一次中间 RGBA 转换（ADR-016 / ADR-018）。16 位布局：PNG（ADR-035）与 TIFF（ADR-037）16 位源按各自的布局直出，其余格式源位深大于 8 时返回 `UnsupportedFeature`，不做有损中转（ADR-022） | 各布局与 RGBA 参考转换逐字节一致；集式入口长度按目标 bpp；stride/容量按目标 bpp 校验；16 位布局下 8 位源按 `v * 257` 升位，端点 0/255 精确映射到 0/65535；16 位 PNG/TIFF 源往返逐通道相等；非 PNG/TIFF 的 16 位源请求 16 位布局返回 `UnsupportedFeature` |
| FR-D-10 | 浮点 TIFF（SampleFormat=IEEEFP、32 位）与 EXR 共用专用入口 `TryDecodeFloat` / `TryDecodeFloatInto`；通用 RGBA8 路径返回 UnsupportedFeature | 浮点往返 float 逐值一致；`TryReadInfo` 报 BitsPerChannel=32；通用解码显式不支持 |
| FR-D-11 | 区域解码：`TryDecodeRegion` 输出指定像素矩形，布局随 `DecodeOptions.PixelFormat`。策略按格式分级（ADR-018）：PNG 整宽 + 8 位 RGBA 走按需行窗口（反滤波仍到窗口末行，窗口外跳过展开与写出）；其余情形为整图解码后裁剪 | 子区域与整图对应区逐字节一致（含 Adam7 交错与五语料）；越界返回 InvalidData；容量不足返回 DestinationTooSmall；行窗口模式下目标只按窗口高度分配 |
| FR-D-12 | 元数据读取：`TryReadMetadata` 返回 ICC / EXIF / XMP 原始块与 EXIF Orientation 标量，覆盖 PNG、JPEG、TIFF、WebP；其它格式返回空快照且不报错（ADR-018） | 四格式各至少一个块提取用例；Orientation 1..8 全值可读；损坏块不影响解码；`ImageInfo` 字段集不变 |
| FR-D-13 | EXIF Orientation 转正：`DecodeOptions.ApplyOrientation` 置 true 时按 8 种 EXIF 值重排像素，5..8 宽高互换；默认 false（ADR-018）。对 JPEG（APP1）、PNG（eXIf）、TIFF（IFD0 tag 274，ADR-036）与 WebP（EXIF）生效，浮点 TIFF 入口同样生效（ADR-037）；TIFF 默认按原存储方向解码并在 `ImageInfo.Orientation` 报告方向 | 各 Orientation 与手工构造的期望映射逐像素一致；对合变换两次复合回原图；6/8 两次复合等于 180°；四格式 8 方向读头尺寸与解码像素同时正确；浮点 TIFF 方向旋转与尺寸交换正确 |
| FR-D-14 | 流式解码入口：`TryDecodeStream` 从 `Stream` 读取，内部先读满再走既有 span 路径（ADR-019/021）。不保证零分配，零分配承诺只对 span 入口成立；编码侧不提供 Stream 入口，调用方用 `GetMaxEncodedSize` + 强类型 span 入口 + `Stream.Write` | 与 span 路径逐字节一致；不可 seek 流可用；`MaxInputBytes` 超限返回 DimensionTooLarge；空流与截断返回 Truncated |
| FR-D-15 | 动画帧枚举：`TryEnumerateFrames` 支持 GIF（4 种 disposal）、动画 WebP（ANMF blend/dispose）、APNG（dispose/blend）；每帧输出已合成到画布的 RGBA8；静态图返回单帧（ADR-019） | 三格式各自的 disposal 逐值验证；帧数与尺寸正确；非动画格式单帧；调用方可传自定义集合做流式消费 |
| FR-D-16 | JPEG DCT 缩放：`DecodeOptions.ScaleDenom` 取 2/4/8 时输出 `ceil(w/N)×ceil(h/N)`；2 与 4 走 N×N 缩减 IDCT（Q14 定点），8 只取每块 DC；支持任意色度采样率（ADR-019/020） | 三档尺寸正确（含 ceil 边界）；缩减 IDCT 的 DC-only 输出恒为 DC/8；与全解后 resize 的相关系数 >0.85；4:2:0 与 4:4:4 均可缩放；非法取值抛 ArgumentOutOfRangeException |
| FR-D-17 | TIFF 多页与 BigTIFF：`TryReadPageCount` 读页数，`TryDecodePage` 按页解码（去格式名，由 `Pages` 能力位判定，ADR-022）；经典 TIFF 与 BigTIFF（魔数 43）均可解码（ADR-019/020） | 多页计数正确；逐页像素正确；BigTIFF 大端与小端均可解且与经典 TIFF 逐字节一致；页索引越界返回 InvalidData；既有单页入口仍拒绝多页 |
| FR-D-18 | CMYK/YCCK JPEG 解码：4 分量 SOF0/SOF2 按 Adobe APP14 `transform`（0 = CMYK，2 = YCCK）转换到 RGBA8；无 APP14 按 CMYK 约定；ICC 只透传不转换（ADR-033） | 基线/渐进/YCCK 样本与独立参考 PSNR ≥40 dB、平均通道差 ≤2；算术编码与 12 位仍 `UnsupportedFeature` |
| FR-D-19 | 动画信息查询：`TryReadAnimationInfo` 返回格式、画布、帧数与循环次数；GIF 读 NETSCAPE2.0、APNG 读 acTL、WebP 读 ANIM/ANMF；静态图 1 帧、循环 0（ADR-032） | 三格式的循环/帧数/静态降级用例；未知格式 `InvalidSignature`；坏 ANMF `InvalidData` |
| FR-D-20 | 首帧统一入口：`TryDecodeFirstFrame` / `TryDecodeFirstFrameInto` 对静态图等价 `TryDecode` / `TryDecodeInto`；多页 TIFF 取第 0 页；GIF / APNG 与动画 WebP 取首帧（动画 WebP 只解首个 ANMF，不解码也不校验后续帧）；`TryReadInfo` 对多页 TIFF 返回第 0 页头信息（`FrameCount` 保持 1，页数走 `TryReadPageCount`）；`TryDecode` 对多页 TIFF 与动画 WebP 的 `UnsupportedFeature` 契约不变（ADR-036） | 多页 TIFF 与动画 WebP 首帧像素与逐页 / 帧枚举首帧一致；后续帧损坏不影响首帧；像素布局、方向、取消、安全上限与目标容量语义与既有入口一致 |
| FR-D-21 | 流式 Identify：`TryReadInfoStream` 从 `Stream` 渐进读取头部前缀并返回与 `TryReadInfo` 一致的 `ImageInfo`，不要求整文件入缓冲；WebP 按 RIFF 块跳过像素载荷并扫描元数据块；可 seek 流受剩余长度 `MaxInputBytes` 约束，不可 seek 流按实际读取量约束；取消返回 `Cancelled`；InfoOnly 在头部完成时接受截断尾部（ADR-037） | 大图 PNG/JPEG/TIFF/WebP 读取量远小于文件长度且信息一致；动画 WebP 帧数一致；小格式与不可 seek 流一致；空 / 非法 / 截断 / 超限 / 取消错误语义正确 |

### 2.2 编码

| 编号 | 需求 | 验收方式 |
|---|---|---|
| FR-E-01 | 从 RGBA8 编码为 11 种格式（ANI 只解不编；EXR 走专用 float 入口；有损/无损按矩阵） | 产物可被独立解码器读回；质量与体积同时满足 2.5 |
| FR-E-02 | 质量参数对 JPEG 与 WebP 有损生效；WebP 有损编码按 ADR-026 实施并公开（2026-12-07 阶段 2-4 后 q75 主判据全部通过：体积中位 1.118 / 最差 1.354 / PSNR 最差 −0.457 dB / 耗时中位 0.721×、最差 1.153× / 可解码 / 确定性）；ADR-015 的 I16-only spike 保留为回归资产 | 质量阶梯用例；WebP 有损按 ADR-026 第 1 节判据全量测量并记录（体积中位 ≤1.30 / 最差 ≤1.40、PSNR 差 ≤0.5 dB、耗时 ≤3×、可解码、确定性），判据保留用于后续优化跟踪 |
| FR-E-03 | 无损格式的产物可由本库与至少一个独立实现双向解码 | 往返用例 |
| FR-E-04 | 编码输出可写入调用方缓冲，容量不足时返回所需大小 | 两段式调用用例 |
| FR-E-05 | TIFF 支持平铺编码（8 位 RGB，TileWidth 16–256 的 16 倍数）与浮点编码（`TryEncodeFloat`，RGB float 条带，None/Deflate） | 平铺产物本库解码与条带逐字节一致；浮点往返 float 逐值一致；非法 TileWidth 在选项 init 抛 ArgumentOutOfRangeException |
| FR-E-06 | PNG 支持有损调色板（`PngEncodeOptions.PaletteColors` 2–256，可选 `Dither`）：Wu 量化后写索引色，仅对全不透明输入生效，含透明像素时回退到无损形态 | 产物体积小于同参数无损产物且可被独立解码器读回；解码颜色数不超上限；透明输入保留 alpha；确定性 |
| FR-E-07 | APNG 帧序列编码：`TryEncodePngFrames` 收已合成整画布帧，写 acTL + fcTL/IDAT/fdAT；整画布、无混合；单帧退化为静态 PNG（ADR-031） | 双帧回读帧数与像素逐字节一致；PIL 打开帧数/延迟/循环正确；容量上界 1–100 帧不低估 |
| FR-E-08 | 动画 WebP 帧序列编码：`TryEncodeWebpFrames` 写 RIFF/VP8X/ANIM/ANMF，逐帧复用静态有损/无损编码器（ADR-031） | 双帧回读；PIL 打开帧数/循环正确；有损帧 PSNR 与同参数静态编码差 ≤1 dB；容量上界不低估 |

### 2.3 公共 API

| 编号 | 需求 | 验收方式 |
|---|---|---|
| FR-A-01 | 格式识别：从前缀字节判定格式，不依赖扩展名 | 每格式一个魔数用例 |
| FR-A-02 | 编码按格式提供强类型入口，选项为独立 readonly struct，只暴露实际生效参数 | 编译期类型检查 + 各选项默认值用例 |
| FR-A-03 | 异常语义：可恢复失败返回 `bool`，编程错误抛异常 | 错误路径用例逐条覆盖 |
| FR-A-04 | 公开 API 面用 `PublicAPI.Unshipped.txt` 锁定 | 构建时分析器强制 |
| FR-A-05 | 解码可通过 `DecodeOptions` 收紧输入字节、边长与像素上限；只保留标准签名 | 默认/严格 options、输入超限、单次解析与边界测试 |

### 2.4 重建精度判据

正确性判据按格式类别分两级。有损格式不存在跨实现逐字节一致的物理基础：IDCT 与上采样在规范内允许多种实现，输出存在 ±1 到 ±3 LSB 的差异（T.81 只约束 IDCT 精度容差，一致性条件见 ISO/IEC 23002-1）。

| 类别 | 适用格式 | 判据 |
|---|---|---|
| 无损 | PNG、QOI、BMP、TGA、PBM、GIF（索引）、TIFF 无损 | 与参考解码器逐字节一致；唯一允许的差异是元数据块顺序 |
| 有损 | JPEG、WebP 有损 | 与精确参考（双精度浮点完整解码链）比：PSNR ≥ 38 dB 且最大绝对误差 ≤ 3 LSB |

精确参考只存在于测试侧，产物不入库。PSNR 与误差上限的初值取自 ISO/IEC 23002-1 的 IDCT 一致性要求并留出上采样与色彩转换的余量；M1 首批实测后由人校准并在本表更新，校准前该值是验收下限，不得放宽。

与最快对照的像素差异比例另记一项，只作诊断不作判据：差异像素占比 > 5% 时须给出解释。

### 2.5 编码产物的质量与体积双约束

只比吞吐会让「降低压缩率换速度」成为合法策略。编码基准键必须同时满足三项，缺一不得判 `stop`。

| 约束 | 判据 |
|---|---|
| 可解码 | 产物能被至少一个独立实现读回 |
| 质量对等 | 与对照同质量参数编码，PSNR 差 ≤ 0.5 dB |
| 体积对等 | 同质量参数下产物不超过最快对照的 1.05 倍；无损格式按同一压缩级别比 |

WebP 有损编码的体积判据单列（ADR-026）：六语料 q75 产物字节比的中位数 ≤1.30、最差语料 ≤1.40，分母为同 q 对照编码器产物；质量与可解码两条沿用上表（PSNR 差 ≤0.5 dB）。1.05× 的分母语义是「最快对照」的通用吞吐约束，对该格式不可达，不作为公开线。单列只在 ADR-026 的里程碑内有效；编码器已于 2026-12-06 按该 ADR 的发布裁决公开，判据继续用于优化跟踪。

压缩配置钉死在基准键定义里，见 `docs/format-scope.md` 第 6 节。

### 2.6 图像处理（M7）

| 编号 | 需求 | 验收方式 |
|---|---|---|
| FR-P-01 | 任意宽高缩放为 RGBA8，采样器 Nearest/Bilinear/Lanczos3/Bicubic/Lanczos2 | 与双精度参考 PSNR ≥45 dB 且最大误差 ≤2 LSB；常量图不变、1:1 恒等、整倍 Nearest 逐字节断言 |
| FR-P-02 | 裁剪、Pad、缩略图、90/180/270 旋转与水平/垂直翻转 | 手工样本逐像素断言；输出尺寸由 out 参数返回 |
| FR-P-03 | Fit/Fill/Crop/Stretch 四种目标框模式（原 Pad 与 Fit 同义，已合并，ADR-025） | 各模式输出尺寸与内容断言 |
| FR-P-04 | 同输入同选项逐字节确定（同平台） | 重复调用断言；跨平台权重推导列入 NFR-06 部分验证 |
| FR-P-05 | NativeAOT 兼容、无新增外部运行时依赖 | AOT 探针含 Imaging 用例、0 裁剪警告 |
| FR-P-06 | 逐像素滤镜最小集：Grayscale/Invert/Sepia/Brightness/Contrast/Saturation/Gamma，alpha 不变 | 精确值断言与确定性；百分比越界、gamma 越界返回 InvalidArgument；未知采样器返回 UnsupportedFeature |
| FR-P-10 | 全部 17 项滤镜支持 5 种像素布局（Rgba32/Bgra32/Rgb24/Bgr24/Gray8），布局复用 `ImgCs.PixelFormat`；容量按布局 bpp 校验（ADR-017）。全部 `ImageOps` 入口收 `ImageView`；几何操作接受 Rgba32/Bgra32，其它布局返回 UnsupportedFeature，不静默按 4 字节解释（ADR-023） | 各布局与 RGBA8 参考转换逐字节一致；3 通道布局下 Opacity 返回 UnsupportedFeature；Gray8 下色彩类滤镜返回 UnsupportedFeature；未知枚举返回 InvalidArgument；Rgba64/Rgb48/Gray8 等非 4 字节布局在几何入口返回 UnsupportedFeature |
| FR-P-11 | 色彩变换滤镜：Hue（色相旋转 -180..180）、ColorBalance（三通道增益）、Colorize（灰度着色）、Opacity（alpha 乘子）、Sigmoid（S 曲线 LUT） | Hue 0° 恒等；ColorBalance 全 0 恒等；Opacity 100% 恒等、0% 全透明；Sigmoid 中点单调；确定性 |
| FR-P-12 | 卷积滤镜：GaussianBlur（可分离两趟，Sigma 0.1..50）、UnsharpMask（原图 + amount×(原图−模糊)） | 常量图不变；Sigma 越小越接近原图；USM Amount=0 恒等；边界不越界；确定性 |
| FR-P-13 | 合成滤镜：Pixelate（块内平均）、Overlay（Normal/Multiply/Screen/Overlay 四种混合）、Mask（alpha 或亮度遮罩）；Overlay/Mask 接受同尺寸第二图 | 块大小 1 时恒等；Normal 混合与不透明覆盖一致；Mask 全透明时输出源、全不透明时输出被遮罩层；尺寸不一致返回 InvalidArgument |
| FR-P-07 | 任意角度旋转：顺时针为正、输出为旋转后外接框、框外透明；采样支持 Nearest 与 Bilinear | 0° 逐字节恒等；90° 与 Transform 一致；外接框尺寸；常量图内部不变且四角透明；确定性；非法角度与不支持采样器返回错误 |
| FR-P-08 | 仿射变换：六参数矩阵前向映射、输出为变换后外接框、框外透明；采样支持 Nearest 与 Bilinear | 默认恒等逐字节一致；缩放偶数位映射正确；90° 矩阵与 Transform 一致；错切扩展外接框；奇异矩阵与不支持采样器返回错误；确定性 |
| FR-P-09 | 颜色量化：Wu 正交二分生成 ≤ MaxColors 的调色板，可选 Floyd-Steinberg 抖动，输出调色板与逐像素索引 | 颜色数不超上限、索引在范围内；单色与相距很远的纯灰两色精确还原；抖动改变索引且确定性；MaxColors 越界与非法 stride 返回 InvalidArgument |

### 2.7 EXR（OpenEXR）

| 编号 | 需求 | 验收方式 |
|---|---|---|
| FR-X-01 | 解码 scanline 与单 level tiled、单部件、RGBA HALF/FLOAT，压缩 NONE/RLE/ZIPS/ZIP | 四种压缩 × HALF/FLOAT 往返；tiled 四种压缩与 scanline 逐像素一致；oracle 双向对拍 |
| FR-X-02 | 编码 scanline、RGBA，`ExrEncodeOptions` 可选 HALF/FLOAT 与四种压缩 | 产物可被独立实现读回；确定性 |
| FR-X-03 | 专用浮点入口；通用 RGBA8 对 EXR 返回 `UnsupportedFeature` | 契约测试；不静默 tone mapping |
| FR-X-04 | 拒绝 deep/multipart/多级 tiled（MIPMAP/RIPMAP）/PIZ/PXR24/B44/DWA/子采样 | 畸形与显式拒绝用例 |
| FR-X-05 | 截断与坏 offset 返回失败，不抛异常 | 截断 ≥3、畸形 ≥2 |

## 3. 非功能需求

| 编号 | 需求 | 判据 |
|---|---|---|
| NFR-01 | 性能达到验收线 | `perf-thresholds.md` 全行判定为 `stop` 或有书面理由 |
| NFR-02 | 解码零分配路径 | `TryDecodeInto` 在目标缓冲足够时分配 < 1 KB/次 |
| NFR-03 | 编码分配上限 | 每格式在 `perf-budgets.md` 声明上限，实测不超过 |
| NFR-04 | NativeAOT-first | 默认发布形态为 AOT（`PublishAot=true`）；`IsAotCompatible=true` 且 0 警告；每个格式首个实现即跑 AOT 发布产物；性能验收以 AOT 产物为准，JIT 运行只作迭代对照 |
| NFR-05 | 线程安全 | 静态状态必须线程安全且不承载调用间可观察语义；热循环内不读可变静态字段；同一实例不可跨线程并发调用；不同实例可并发 |
| NFR-06 | 确定性 | 相同输入相同选项产出逐字节相同的输出，x64 与 ARM64 一致（数值形态见 ADR-005） |
| NFR-07 | 构建规范 | Release 构建 0 警告 0 错误；分析器按 `editorconfig` 性能段执行 |
| NFR-08 | 无外部运行时依赖 | 除 BCL 外不引用第三方运行时包；基准工程可引用对照实现 |

## 4. 约束

### 4.1 净室约束

| 编号 | 约束 |
|---|---|
| C-01 | 只允许阅读公开格式规范正文（ISO/IEC、ITU-T、W3C、Adobe、Netpbm、各格式官方文档） |
| C-02 | 不得打开任何参考实现的源码、头文件、反编译输出、符号表、PDB、包内源码 |
| C-03 | 参考实现只作黑盒：调用其公开 API，测量耗时与产物，不观察内部 |
| C-04 | 不得把规范外的实现细节（常量表、查找表、函数组织）从任何来源复制进 `src/` |
| C-05 | 代码注释只引规范章节号或论文，不写"参考某实现""与某库一致" |

### 4.2 法律约束

| 编号 | 约束 |
|---|---|
| C-06 | 不实现 JPEG XS、JPEG XL、JPEG 2000 Part 2 及以后、JPEG AI |
| C-07 | 不实现按图像内容生成量化表的方法（排除清单见 `docs/compliance.md` 第 5 节） |
| C-08 | 不实现多线程并行的 Huffman 解码与多线程并行 IDCT 的组合（特定司法辖区有在用专利）。「并行」指多线程，该场景已被 C-13 排除；SIMD 内的多符号并行解码不在本约束内，新增此类手法前须按 `docs/compliance.md` 第 5 节复核 |
| C-09 | 不引入 GPL / AGPL / SSPL 许可的任何代码或测试数据 |
| C-10 | 语料只用可再分发的公开测试集或自行生成的数据，来源与许可登记在 `docs/compliance.md` |

### 4.3 工程约束

| 编号 | 约束 |
|---|---|
| C-11 | 单个 Codecs 项目不得引用另一个 Codecs 项目；共享逻辑下沉到 Core |
| C-12 | 产品代码（`src/` 下全部项目）不得使用反射、`dynamic`、运行时代码生成、`Activator` 与未约束泛型实例化 |
| C-13 | 不实现多线程并行编解码（首版口径：单线程）。本编号是该口径的唯一定义点，其余文档引用本编号 |
| C-14 | 所有公开类型可空标注完整，`Nullable=enable` |
| C-15 | 目标框架仅 `net11.0`（与 AOT-first 工具链一致）；不提供 netstandard/net8/net9 资产。多目标需重跑 AOT 与性能验收口径，作为独立需求立项 |

## 5. 验收标准

项目完成的判定，五条同时成立：

1. `docs/format-scope.md` 矩阵内每一格都有通过用例，矩阵外每一格都有"显式不支持"用例。
2. 无损格式逐字节对拍通过；有损格式达到 2.4 的重建精度判据；截断与畸形样本全部按失败路径返回；每格式模糊测试连续 30 分钟无崩溃。
3. `perf-thresholds.md` 内无 `continue` 行，或每行有书面理由与复核时点；编码行同时满足 2.5 的质量与体积双约束（WebP 有损按 ADR-026 的单列口径）。
4. `node ~/.zcode/scripts/eps-perf-check.mjs --project .` 全绿，且基准类数与格式数一致（≥ 9）。
5. Release 构建 0 警告；AOT 发布产物跑通全部用例，性能判定以 AOT 产物为准。

### 5.1 正确性开局件

与性能开局五件（`docs/performance-plan.md` 第 4 节）并列，缺任一件不进入 M1。

| # | 件 | 交付物 | 完成判据 |
|---|---|---|---|
| 1 | 对拍 oracle | `tests/` 下的对拍框架 | 无损逐字节、有损按 2.4 两条路径各有可运行用例 |
| 2 | 语料生成器 | `tools/corpus-gen` | 三个合成语料的 SHA-256 可复现 |
| 3 | 畸形样本生成 | `tools/corpus-mutate` | 每格式截断与损坏样本由脚本生成，不手写；M0 覆盖 6 个可脚本构造的格式，JPEG、GIF、WebP 随对应批次补齐（D-03） |

## 6. 明确不做

| 项 | 理由 |
|---|---|
| APNG 与动画 WebP **编码**、跨格式动画转换 | GIF 动画编码已按 ADR-030 落地，APNG 与动画 WebP 帧编码已按 ADR-031 落地（`TryEncodePngFrames` / `TryEncodeWebpFrames`）；跨格式动画转换仍需统一时间轴模型，另立需求 |
| ICC 色彩空间转换 | 只透传 ICC profile 原始字节（FR-D-12）；允许读取 header 128 字节做色彩空间与描述判断（ADR-035），不做色彩转换、CMM 与完整校验 |
| EXIF/XMP 字段级解析 | 只透传原始块，并读 Orientation 一个字段（FR-D-12/13）；不建通用标签框架 |
| 多线程并行 | 单线程口径，避免与性能对比的可比性冲突 |
| GPU 加速 | 纯托管约束下无收益路径 |
| BigTIFF 编码 | 解码已支持（FR-D-17）；编码侧无对应需求，且会扩大每个写出路径的类型面（ADR-020） |
| JPEG 算术编码熵流 | T.81 的 SOF9；实现复杂度高且与 C-08 的并行解码限制相邻（ADR-020） |
