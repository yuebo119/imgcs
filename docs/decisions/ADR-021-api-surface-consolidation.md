# ADR-021：API 面收敛（浮点入口统一、Stream 编码入口移除、方向语义修正）

- 状态：已接受（2026-12-02，项目负责人裁决）
- 决策人：项目负责人
- 关联：ADR-007（公开 API 契约）、ADR-011（统一标准 API）、ADR-014（EXR）、ADR-016（TIFF 浮点）、ADR-019（流式 I/O 与多页）

## 背景

ADR-011 已移除多轮版本兼容层（旧重载、`EncodeOptions` 基类、`DecodeLimits`、`GetDefaultOptions`、兼容测试），`Obsolete` 计数为 0。本轮审计不再检查版本兼容，而是检查「接口是否只有一种最优形态」。查出四项不对称与两个由此引入的可达缺陷，均在初始版本内直接改签名，不留转发。

## 决策

### 1. 浮点入口统一为 Float 后缀

原形态：`TryDecodeExr` / `TryDecodeExrInto` / `TryEncodeExr` 以格式命名，`TryDecodeTiffFloat` / `TryEncodeTiffFloat` / `GetMaxEncodedSizeTiffFloat` 以格式加类型命名。两套命名并存。

新形态：

```csharp
bool TryDecodeFloat(ReadOnlySpan<byte> data, out float[] rgba, out ImageInfo info,
                    out DecodeError error, in DecodeOptions options = default);
bool TryDecodeFloatInto(ReadOnlySpan<byte> data, Span<float> destination, int destinationStride,
                        out ImageInfo info, out DecodeError error, in DecodeOptions options = default);
bool TryEncodeFloat(..., in TiffFloatEncodeOptions options, ...);   // 写 TIFF
bool TryEncodeFloat(..., in ExrEncodeOptions options, ...);        // 写 EXR
int GetMaxEncodedSizeFloat(int width, int height, ImageFormat format);
```

三条分派规则：

- 解码按数据魔数分派，不要求调用方先判格式。
- 编码目标格式由选项类型决定，重载即格式判别，不引入含无效字段的统一选项结构（ADR-011 已删除无效属性）。
- 上界在编码前没有数据可探测，必须显式给 `ImageFormat`。

被取代的条款：ADR-014 的 `TryDecodeExr` / `TryDecodeExrInto` / `TryEncodeExr`，ADR-016 的 `TryDecodeTiffFloat` / `TryEncodeTiffFloat` / `GetMaxEncodedSizeTiffFloat`。历史依据保留，不再作为实施要求。

### 2. 删除 `TryEncodeStream`

ADR-019 新增的 `TryEncodeStream` 有三个问题：

- 只接受默认选项，非默认选项要绕回强类型 span 入口。
- 内部 `new byte[bound]`，与库的池化风格不一致。
- `GetMaxEncodedSize` 对 ICO/CUR/EXR 返回正数，而 `TryEncodeStream` 的分派表没有这三个分支，契约自相矛盾。

删除后调用方用三行完成：`GetMaxEncodedSize` 算上界、强类型 span 入口写缓冲、`Stream.Write` 落盘。`TryDecodeStream` 保留：它承担不可 seek 流、`MaxInputBytes` 上限与非 seek 增长的防护，没有等价的 span 替代。

被取代的条款：ADR-019 决策一的编码侧入口与 `requirements.md` FR-D-14 的 `TryEncodeStream`。FR-D-14 收窄为只描述 `TryDecodeStream`。

### 3. 方向语义收敛为「只对 JPEG 生效」

`DecodeOptions.ApplyOrientation` 注释原写「只对 JPEG 与 TIFF 生效」，但 `TiffParser` 在解析阶段直接拒绝 Orientation 2..8，TIFF 分支不可达。文档改为只对 JPEG 生效，删除 `TryApplyOrientation` 的 TIFF 分支。

`TryDecodeTiffPage` 删除 `|| options.ApplyOrientation` 条件。原条件让默认布局加方向开关走进「分配后转换」分支，而 `TryConvertInto` 没有 `Rgba32` 分支，结果是返回 `true` 但目标缓冲一个字节都没写。TIFF 的 Orientation 恒为 1，该条件没有语义作用。

`TryDecodeRegion` 的 region 坐标改为按输出坐标系解释。原实现用源尺寸校验、用转正后的整图裁剪，JPEG Orientation 5..8 时坐标错位，越界时 `AsSpan` 抛异常，违反「不用异常表达失败」。

### 4. 无效 PixelFormat 提前失败

`TryDecode` 与 `TryDecodeInto` 原先在完成整幅解码之后才校验 `PixelFormat` 的字节数，非法枚举值会白跑一次解码。改为入口即校验，返回 `UnsupportedFeature`。

### 5. 死代码与文档残留

- 删除 `DecodeRequest.WithFullRows()`（零调用）。
- 修正 `TiffCodec` 头注释（多页已在 ADR-019 接入）。
- 删除 `PixelFormat` 注释中的「与旧版本一致」。
- `design/extreme-redesign-plan.md` 第 6 节标注已被 ADR-011 取代。

## 验证

1. `PublicAPI.Unshipped.txt` 与新签名精确匹配，PublicAPI 分析器 0 警告。
2. `dotnet build` 0 警告 0 错误。
3. 新增回归测试：`ApplyOrientation_StillWritesPixels`、`ApplyOrientation_RegionUsesOutputCoordinates`、`DecodeFloatInto_MatchesAllocated`（TIFF 与 EXR 各一）、`DecodeFloatInto_TooSmall_ReturnsDestinationTooSmall`。
4. 全仓 grep `TryDecodeExr` / `TryEncodeExr` / `TryDecodeTiffFloat` / `TryEncodeTiffFloat` / `GetMaxEncodedSizeTiffFloat` / `TryEncodeStream` 零残留（ADR 历史文本除外）。
