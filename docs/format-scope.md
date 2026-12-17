# 格式范围与能力矩阵

> 本文件定义首版每个格式支持到什么程度。矩阵外的组合必须显式返回"不支持"，不得静默产出错误像素。
> 变更本矩阵须同步 `docs/requirements.md` 的验收标准。

### 1.1 计数口径（2026-12-06）

文档里出现的格式/编码/判定计数按下列口径解释；数字随代码变化，**以所列事实源为准**，正文不复制具体数字。

| 口径 | 定义 | 单一事实源 |
|---|---|---|
| 格式数 | `ImageFormat` 中除 `Unknown` 外的取值 | `src/ImgCs.Abstractions/ImageFormat.cs` |
| 可编码格式 | `ImageCodec.GetMaxEncodedSize` 返回非 0 的格式（ANI 只识别、不编码） | `src/ImgCs/ImageCodec.cs` |
| 编码程序集 | `src/ImgCs.Codecs.*` 项目数 | 目录枚举 / `tools/scripts/capability-matrix.cs` |
| 解码能力覆盖 | 能力表中每个格式的 `DecodeCapability` 位 | `src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs`，派生表 `docs/capability-matrix.md` |
| 判定基准键 | `perf-thresholds.md` 各表的行（`格式-变体@分辨率`） | `perf-thresholds.md` |

## 1. 优先级分批

| 批 | 格式 | 理由 |
|---|---|---|
| P0 | JPEG、PNG | 覆盖面最广，且两者代表两条完全不同的数据通路（DCT 与预测滤波），先把两条通路跑通 |
| P1 | BMP、TGA、PBM、QOI | 结构简单，用于验证分层与内核复用 |
| P2 | GIF、TIFF | GIF 需要调色板与 LZW；TIFF 是容器嵌套结构，压缩组合多 |
| P3 | WebP 无损 | VP8L 比特流与回溯匹配，工作量接近 JPEG |
| P4 | ICO、CUR、ANI（首帧） | 图标容器，依赖 PNG 与 DIB 解码；首版末追加 |
| P5 | EXR（浮点 HDR） | scanline/tiled RGBA half/float；压缩子集 NONE/RLE/ZIPS/ZIP |

实施顺序按批推进，每批完成后跑该批的性能验收线，不积累到项目末。

## 2. 能力矩阵

### 2.1 解码

| 格式 | 色彩类型 | 位深 | 变体 | 首版 |
|---|---|---|---|---|
| JPEG | 灰度、YCbCr（4:4:4 / 4:2:2 / 4:2:0） | 8 | 基线、扩展、渐进式；标准 Huffman（重启间隔按规范解码） | 全支持 |
| JPEG | CMYK、YCCK（Adobe APP14 transform 0/2） | 8 | 4 分量基线/渐进；无 APP14 按 CMYK 约定（ADR-033） | 全支持 |
| JPEG | 12 位 | 12 | — | 不支持，显式报错 |
| JPEG | 算术编码熵流 | 8 | — | 不支持，显式报错 |
| PNG | 灰度、RGB、调色板、灰度+Alpha、RGBA | 1/2/4/8/16（按 `PixelFormat` 输出 8 位或 16 位） | 无交错、Adam7 交错；全部 5 种滤波 | 全支持 |
| GIF | 调色板（≤256 色）、透明索引 | 1~8 | 单帧解码；帧枚举支持全部帧与 4 种 disposal（ADR-019） | 全支持（解码）；编码单帧与动画（ADR-030） |
| BMP | 1/4/8/16/24/32 位 | 1~32 | 未压缩、RLE4、RLE8、位域 | 全支持 |
| TIFF | 灰度、RGB、调色板、Alpha；浮点 RGB/灰度专用入口 | 8/16（按 `PixelFormat` 输出 8 位或 16 位）；16 位源直出 Rgba64/Rgb48/Gray16（ADR-037）；32 位浮点走 `TryDecodeFloat` | 无压缩、LZW、Deflate、PackBits；条带与平铺；Predictor 1/2（浮点不支持差分预测）；Orientation 1..8（ADR-036/037）；多页与 BigTIFF（ADR-019/020） | 全支持；浮点仅 SampleFormat=3；内嵌 JPEG 显式拒绝 |
| WebP | 有损 YUV420、无损 RGBA | 8 | VP8、VP8L、Alpha 块；帧枚举与帧编码支持 ANMF（ADR-019/031） | VP8L 无损 + VP8 有损（ADR-026）；动画编码已支持 |
| QOI | RGBA / RGB | 8 | 全部操作码 | 全支持 |
| TGA | 灰度、调色板、真彩 | 8/16/24/32 | 类型 1/2/3/9/10/11；RLE；类型 32/33 显式拒绝（ADR-TGA-32-33） | 全支持（类型 32/33 除外） |
| PBM | 位图、灰度、RGB（P1~P6） | 1/8/16（按 `PixelFormat` 输出 8 位或 16 位） | ASCII 与二进制 | 全支持 |
| ICO | 内嵌 PNG 或 DIB（1/4/8/16/24/32 位） | 8 | 多尺寸取像素面积最大；AND 掩码转 alpha | 全支持（单条目输出） |
| CUR | 同 ICO，条目含热点 | 8 | 多尺寸取最大 | 全支持（热点不解码为像素语义） |
| ANI | RIFF/ACON，内嵌 ICO 首帧 | 8 | 只解首帧 | 支持首帧；动画时间轴不做 |
| EXR | 浮点 RGBA（HALF/FLOAT/UINT） | 16/32 | scanline 与单 level tiled、单部件；NONE/RLE/ZIPS/ZIP | 全支持（deep/multipart/多级 tiled/PIZ/B44/DWA 显式拒绝） |

位深列标注「按 `PixelFormat` 输出 8 位或 16 位」表示内部按原位深解码；输出位深由 `DecodeOptions.PixelFormat` 决定。8 位布局按 `docs/requirements.md` FR-D-08 降位；16 位布局（Rgba64/Rgb48/Gray16）只接受 8 位源并按 `v * 257` 升位，源位深大于 8 时返回 `UnsupportedFeature`，不做有损中转（ADR-022）。有损格式的重建精度判据见 `docs/requirements.md` 2.4。

畸形流判据（WebP 无损）：一组前缀码的五张表（绿/红/蓝/透明度/距离）任一非法即整组失败，缺失表不得按符号 0 继续解——空前缀码不是合法编码形态，规范允许的「该通道无符号」以单符号 0 表表达（VP8L 规范 6.2.1）。meta 码表组数上限 4096 组；读组前按「每组五张 simple 表至少 20 位」校验剩余位流，超限在分配组表之前返回 `InvalidData`。现有 1080p 无损语料实测组数 ≤ 2。

### 2.2 编码

| 格式 | 输出色彩 | 质量参数 | 变体 | 首版 |
|---|---|---|---|---|
| JPEG | 灰度、YCbCr 4:4:4 / 4:2:0 | 1~100，默认 85 | 基线、标准 Huffman（重启间隔不写，见第 6 节） | 全支持 |
| JPEG | 渐进式 | — | — | 不做（解码支持） |
| PNG | 灰度、RGB、RGBA、调色板 | 无损；`PaletteColors` 2–256 时 opt-in 有损调色板 | 滤波自适应；压缩档按第 6 节钉死；帧序列 APNG（ADR-031） | 全支持（单帧与动画） |
| GIF | 调色板 256 色 | 无损 | 单帧与动画；量化算法为中位切分（MedianCut，ADR-GIF-QUANT）；动画编码每帧局部调色板（ADR-030） | 全支持（单帧与动画） |
| BMP | 24 / 32 位 | 无损 | 未压缩 | 全支持 |
| TIFF | RGB 8 位；浮点 RGB 走 `TryEncodeFloat` | 无损 | 无压缩、Deflate、LZW；条带与平铺（TileWidth 16–256 的 16 倍数）；浮点条带 None/Deflate | 全支持（ADR-016） |
| WebP | 无损 RGBA | 无损 | VP8L；帧序列动画（ADR-031） | 全支持（P3） |
| WebP | 有损 | 0~100 | VP8；帧序列动画（ADR-031） | 已公开；2026-12-07 阶段 2-4 后 q75 主判据全过（中位 1.118 / 最差 1.354 / PSNR −0.457 dB）；B_PRED、RD、分段、环路滤波、系数概率更新已实现，trellis 未做（ADR-026） |
| QOI | RGBA / RGB | 无损 | — | 全支持 |
| TGA | 24 / 32 位 | 无损 | 类型 2、类型 10（RLE） | 全支持 |
| PBM | P5 / P6（二进制）或 P2 / P3（ASCII，`PbmEncodeOptions.Ascii`） | 无损 | 二进制与 ASCII | 全支持 |
| ICO | RGBA8 | 无损 | 单尺寸/多尺寸，PNG 条目（多尺寸由调用方提供各尺寸帧） | 全支持 |
| CUR | RGBA8 | 无损 | 单尺寸/多尺寸，PNG 条目 + 热点 | 全支持 |
| EXR | RGBA float | 无损（四种压缩均无损） | scanline、单部件；HALF/FLOAT；NONE/RLE/ZIPS/ZIP | 全支持（专用 `TryEncodeFloat` 入口；默认 HALF + ZIPS） |

## 3. 排除项与理由

| 排除项 | 理由 | 类别 |
|---|---|---|
| JPEG 算术编码熵流 | 实现复杂度高，且首版无对照需求 | 工作量 |
| JPEG 12 位 | 语料稀少，收益低；CMYK/YCCK 已按 ADR-033 支持 | 工作量 |
| JPEG 渐进式编码 | 需要多扫描系数缓冲，首版只做解码 | 工作量 |
| 跨格式动画转换（GIF↔APNG↔WebP） | 三种格式各自的帧解码与编码已支持（ADR-019/030/031）；跨格式转换需统一时间轴、调色板与 alpha 语义，另立需求 | 范围 |
| BigTIFF **编码** | 解码已支持（ADR-020）；编码侧无对应需求 | 范围 |
| ANI 编码 | 动画时间轴与帧合成属 `requirements.md` §6 明确不做 | 范围 |
| JPEG XS / JPEG XL / JPEG 2000 Part 2+ / JPEG AI | 专利风险 | 法律（见 compliance.md） |
| 内容自适应量化表 | 特定专利在有效期内 | 法律（见 compliance.md） |
| 并行 Huffman 解码与并行 IDCT 组合 | 特定司法辖区有在用专利；「并行」指多线程，见 C-08 | 法律（见 compliance.md） |
| TGA 类型 32/33 | Huffman+Delta+四叉树变体，无任何独立实现可作黑盒对照，无法按 2.4 验收（ADR-TGA-32-33） | 可验证性 |

## 4. 语料来源

| 来源 | 用途 | 许可 |
|---|---|---|
| 自行生成（确定性 PRNG，固定种子） | 吞吐与稳定性主测（判定口径） | 自有，无限制 |
| PngSuite（按需下载，`dotnet tools/scripts/fetch-corpus.cs`，不随库分发） | PNG 正确性与边界覆盖 | van Schaik 免费许可（任意目的使用与再分发） |
| GB82 / GB82-SC（按需下载；2026-12-06 发布前审计已移出仓库与历史，避免第三方个人信息与许可冲突） | 正确性对拍（ExternalCorpusTests）+ 性能观察（不进判定） | CC0-1.0（数据集标注；肖像权、隐私权与截图内 CC BY-SA 内容不在 CC0 覆盖范围） |
| JPEG 官方测试图集 | JPEG 正确性（未引入） | 需核对随附许可 |
| TIFF 官方测试图集 | TIFF 正确性（未引入） | 需核对随附许可 |
| WebP 官方测试图集 | WebP 正确性（未引入） | 需核对随附许可 |

所有外部语料在 `docs/corpus-registry.md` 登记来源、版本、校验和与许可。未登记的语料不得进仓库。

## 5. 能力矩阵的机械承载

每个格式必须有：

1. 一个 `XxxCapabilityTests`，逐格断言矩阵内组合可解可编、矩阵外组合返回 `false`。
2. 一个矩阵外的显式不支持用例，防止未来误加支持却不更新本表。
3. 能力位的单一事实源是 `src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs`。派生表见 `docs/capability-matrix.md`，由 `dotnet tools/scripts/capability-matrix.cs --write` 生成，`--check` 在 `verify` 第 11 步校验一致性（ADR-022）。本文件第 2 节的文字描述仍由人工维护，新增能力时两处同步。

## 6. 编码压缩配置（对比公平性）

编码吞吐对比必须同质量与同压缩档位，否则比的是参数不是实现。以下配置写进基准键定义，测量中不得调整。

| 格式 | 配置 |
|---|---|
| JPEG | 质量 1~100，默认 85；标准 Huffman 表；采样率按用例；重启间隔关闭（专项用例除外） |
| PNG | zlib 级别固定为与对照默认等价的档位；滤波自适应。不可压缩内容（判据见 ADR-006 追加决策）改输出 stored block，产物体积不变。`PngCompressionLevel.Best` 为 opt-in 能力项，不进基准键 |
| TIFF | Deflate 级别固定；无压缩档另设基准键。编码端不可压缩内容同 PNG 规则（ADR-006 追加决策）。LZW 档为 opt-in 能力项，不进基准键 |
| WebP 无损 | effort 档位固定为与对照默认等价的档位 |
| GIF | 量化算法按 ADR-GIF-QUANT，固定 256 色 |
| EXR | 编码默认 HALF + ZIPS；NONE/RLE/ZIPS/ZIP 可选；不进基准键 |

## 7. 解码错误语义对照表（FR-10）

判据：结构损坏与能力边界必须可区分（ADR-024 / ADR-032 §4）。下表是 `DecodeError` 的唯一分配表，新增格式或特性时按表填。

| 情形 | 错误 | 对应用例 |
|---|---|---|
| 魔数不匹配 / 无法识别 | `InvalidSignature` | JPEG 魔数不符用例；格式识别用例 |
| 输入在结构声明完成前结束（含空输入） | `Truncated` | 各格式截断用例；`ImageCodec` 空输入 |
| 头部可读，图像数据缺失或不足 | `Incomplete` | 流式入口截断用例（`StreamIoTests`） |
| 结构完整但内容非法（越界索引、非法熵码、CRC 不符） | `InvalidData` | JPEG 非法段用例；坏 ANMF 用例 |
| 合法 ANMF 动画容器的 `TryReadInfo` / `TryReadAnimationInfo` | 成功（画布、帧数、循环） | 动画 WebP 信息入口与像素入口用例 |
| 合法动画 WebP 走单帧入口 `TryDecode` / `TryDecodeInto` | `UnsupportedFeature` | 同上 |
| 合法动画 WebP 走首帧入口 `TryDecodeFirstFrame` / `TryDecodeFirstFrameInto` | 成功（首个 ANMF 合成到画布，不解码也不校验后续帧） | FirstFrameTests |
| CMYK/YCCK 4 分量 JPEG（transform 0/2） | 成功 | CMYK/YCCK 解码用例 |
| JPEG 算术编码（SOF9） | `UnsupportedFeature` | 算术编码 SOF 用例 |
| JPEG 12 位（precision ≠ 8） | `UnsupportedFeature` | 12 位精度用例 |
| 4 分量 JPEG 的 APP14 transform 不是 0/2 | `UnsupportedFeature` | 解析层拒绝（`JpegParser.Validate`） |
| 多页 TIFF 走单页入口 `TryDecode` / `TryDecodeInto` | `UnsupportedFeature` | 多页 TIFF 用例 |
| 多页 TIFF 走 `TryReadInfo` / `TryDecodeFirstFrame*` | 成功（第 0 页头信息 / 第 0 页像素） | FirstFrameTests |
| 页/帧索引越界 | `InvalidData` | 多页 TIFF 用例 越界页 |
| 声明的尺寸超过上限 | `DimensionTooLarge` | 各格式尺寸上限用例 |

## 8. PNG 编码色彩类型选择（Auto，FR-08）

`PngEncoder.ChooseColorType` 的单遍扫描先收集「不透明 / 灰度 / 色表（≤256 色）」三个信号，再按下列规则裁决：

1. `PaletteColors` 2–256 且输入全不透明：先走 Wu 量化有损调色板（ADR-016），忽略 `ColorType`；`Dither` 只在该路径生效，产物不写 tRNS。
2. 显式 `ColorType = Palette`：不同 RGBA 颜色数 >256 时返回 `CannotEncode`。
3. `ColorType = Auto`：
   - 唯一 RGBA 颜色数 ≤256，且调色板位深（1/2/4/8）**严格小于**直色候选的每像素位数（不透明灰度 8、不透明彩色 24、含 alpha 32）→ 输出调色板 CT3；
   - 否则不透明且全灰 → 灰度 CT0；不透明且含彩 → RGB CT2；含 alpha → RGBA CT6。
   - Auto **从不输出**灰度 + Alpha（CT4）；CT4 只能显式请求。
4. tRNS 只在 CT3 写：调色板任一项 alpha ≠255 时，写与调色板等长的 tRNS 数组，值是该索引的 alpha 字节；全不透明不写。透明索引由颜色首次出现顺序决定（`R<<24|G<<16|B<<8|A` 的插入顺序）。
5. 编码器只输出 8 位（bit depth 8）；16 位输出不在编码能力内。

契约用例：全不透明无 tRNS、透明输入 tRNS 索引两个契约用例。

## 9. 高位深降位（FR-09）

通用 RGBA8 输出把 16 位源按四舍五入归一化：`(v * 255 + 32767) / 65535`（等价于 `(v + 128) / 257` 的整数舍入），逐通道包括 alpha；1/2/4 位源按 255/85/17 的整数倍展开。16 位布局（Rgba64/Rgb48/Gray16）只接受 8 位源并按 `v * 257` 升位；源位深大于 8 时返回 `UnsupportedFeature`（ADR-022）。梯度用例：16 位梯度降位用例。
