# ADR-037：浮点 TIFF 方向、TIFF 16 位直出与流式 Identify 入口

- 状态：已接受（2026-12-17）
- 决策人：项目负责人（在四项剩余边界中选择「先做前 3 项」）
- 关联：ADR-018（方向转正）、ADR-019（流式 I/O）、ADR-022（16 位直写）、ADR-024（查询降级）、ADR-027（公开面冻结）、ADR-032（InfoOnly 语义）、ADR-035（16 位 PNG 直出）、ADR-036（TIFF Orientation 开放与首帧入口）

## 背景

ADR-036 后仍有四项边界。用户裁决本轮先处理前三项：

1. 浮点 TIFF 走 `TryDecodeFloat` / `TryDecodeFloatInto` 时不做方向转正，只报告方向。
2. 16 位 TIFF 源请求 16 位输出布局仍按旧规则返回 `UnsupportedFeature`，只能降位到 RGBA8 再升位。
3. `TryReadInfo` 与所有 span 入口要求完整文件字节，没有流式 Identify 入口，大图扫描仍需整读。
4. JPEG 算术编码与 12 位解码：另行立项，本轮不做。

## 决策

### 1. 浮点 TIFF 支持 `ApplyOrientation`

- `TryDecodeFloat` / `TryDecodeFloatInto` 对声明 `DecodeCapability.Orientation` 且实际携带 2..8 方向的格式（TIFF）应用方向重排：以 16 字节/像素复用 `OrientationTransform`，5..8 交换宽高；输出 `ImageInfo` 同步为输出坐标系。
- `TryDecodeFloatInto` 在方向生效时先解到临时缓冲，按输出坐标系校验目标容量（`DestinationTooSmall`），再直接重排写入调用方缓冲；方向为 1 时仍走零中转直写。
- `TiffCodec` 浮点路径补上 `DecodeMode.InfoOnly` 提前返回（此前该分支直接进入解码器），使浮点头信息查询不需要像素数据。
- `TryDecodeFloat` / `TryDecodeFloatInto` 的文档与 `DecodeOptions.ApplyOrientation` 同步；EXR 未声明方向能力，行为不变。

### 2. TIFF 16 位源直出 Rgba64 / Rgb48 / Gray16

- 新增 `TiffCodec.TryDecodePage16` 与 `TiffDecoder.TryDecode16`：16 位无符号源直接写 16 位小端布局，不经 RGBA8 降位中转。
- 覆盖既有 TIFF 解码子集：条带与平铺、无压缩/LZW/Deflate/PackBits、Predictor 1/2、Photometric 0/1/2/3（调色板 ColorMap 16 位直取）、ExtraSamples（关联 alpha 按 8 位路径同口径反预乘、非关联直通）、缺省 alpha = 65535；灰度布局取 R 通道，与 `RgbaToGray16` 一致。
- 门面路由：`TryDecode` / `TryDecodeInto` 的 16 位布局分支增加 TIFF；`TryDecodePage` 与 `TryDecodeFirstFrame` / `TryDecodeFirstFrameInto` 按源页位深路由到 16 位直出。`ApplyOrientation` 按目标布局每像素字节数（8/6/2）用 `OrientationTransform` 重排，5..8 交换宽高。
- 8 位源请求 16 位布局保持 `v * 257` 升位；除 PNG（ADR-035）与 TIFF 外的 16 位源仍返回 `UnsupportedFeature`（ADR-022 决策 3 的其余范围不变）。`DecodeCapability.Depth16` 保留位定义与能力表不变，与 PNG 同样走门面特殊路径。

### 3. 流式 Identify：新增 `TryReadInfoStream`

```csharp
bool TryReadInfoStream(Stream source, out ImageInfo info, out DecodeError error,
                       in DecodeOptions options = default);
```

- 渐进读取前缀并调用 `TryReadInfo`，信息足够即停止；不要求整图进入缓冲。可 seek 流按剩余长度校验 `MaxInputBytes`（与 `TryDecodeStream` 一致），不可 seek 流按实际读取量约束；取消返回 `Cancelled`；调用后流位置停在实际读取处。
- WebP 专用扫描：按 RIFF 块读取，VP8X/VP8L/VP8 只读头部判定尺寸需要的字节，ALPH/ANIM/ANMF/ICCP 只记录存在与计数，EXIF 读取有界前缀（上限 1 MiB）保留方向；像素载荷在可 seek 流上用 `Seek` 跳过、不可 seek 流上丢弃。扫描结束重建最小等价 RIFF 容器并复用 `TryReadInfo`，保证 `FrameCount`、alpha、方向、ICC 存在性、无损标志与完整输入一致。
- 为前缀读取修正既有 InfoOnly 路径（同步 FR-D-03 语义）：
  - PNG：在 `stopAtIdat` 模式下遇到首个 IDAT 块头即停止，不再要求 IDAT 载荷与 CRC 已在缓冲内。
  - JPEG：`JpegParser.TryParse(..., headerOnly)` 在首个 SOS 段头解析完成后返回并执行头部校验，不扫描熵数据、不要求 EOI。
  - TIFF：InfoOnly 对外部标签值数组超出前缀返回 `Truncated`，并跳过条带/平铺像素偏移的上界校验；完整解码仍做全部上界校验。
  - GIF：块扫描未到达图像描述符/结束标记或子块不完整时返回 `Truncated`，不再静默返回不完整头信息。
- 公开面增量按 ADR-027 §4 走次版本：`PublicAPI.Unshipped.txt`、API 与架构不变量基线、AOT 探针同步。

### 4. 不在本轮范围

- JPEG 算术编码（SOF9/10/11）与 12 位 JPEG 解码。`format-scope.md` 排除项与 `DecodeError` 专用错误码保持不变；需先取得合法测试语料（或测试编码器）并另立 ADR。
- `TryReadMetadataStream` 或流式帧枚举。

## 后果

- 浮点 TIFF 的方向转正与 8 位域一致；InfoOnly 查询不再触发像素解码。
- 16 位 TIFF 可保真输出至 16 位布局，包括多页第 0 页与首帧入口；不改变 8 位路径产物与分配特征。
- 大图元数据/尺寸扫描可从流渐进读取，PNG/JPEG/TIFF 等常见格式只读头部前缀；WebP 可 seek 时跳过像素载荷。
- InfoOnly 对截断输入更宽容：头部完整而尾部缺失时 `TryReadInfo` 可成功，GIF/TIFF 的缺数据错误改为 `Truncated`。

## 验证

1. `TiffOrientationTests.FloatDecode_ApplyOrientation_RotatesAndSwapsDimensions`：浮点 TIFF 默认原方向、`ApplyOrientation` 旋转与尺寸交换、`TryDecodeFloatInto` 一致与容量不足、方向 1 直写。
2. `Tiff16BitTests`：RGB16 → Rgba64/Rgb48/Gray16、灰度黑白反转与灰 alpha、关联 alpha 反预乘、Predictor 2、方向 6 旋转与尺寸交换、页入口/首帧入口、8 位 TIFF 升位不变、容量错误。
3. `StreamInfoTests`：大图 PNG/JPEG/TIFF/WebP 提前停止且信息与 `TryReadInfo` 一致、动画 WebP 计数一致、九种小格式一致、不可 seek 流、空/非法/截断/`MaxInputBytes`/取消错误。
4. `dotnet test` 全绿；`dotnet tools/scripts/verify.cs` 全步通过（AOT 探针覆盖 `TryReadInfoStream`）。
