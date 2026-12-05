# 更新日志

## 未发布

> 破坏性变更：解码旧重载、Stream 入口、能力查询与默认选项工厂已移除；编码改为格式专用入口，选项由类改为 `readonly struct`，未使用的 `EncodeError.UnsupportedFormat` 已移除。

> 破坏性变更（ADR-021）：浮点入口统一为 `TryDecodeFloat` / `TryDecodeFloatInto` / `TryEncodeFloat` / `GetMaxEncodedSizeFloat`；`TryEncodeStream` 已删除，编码侧改用 `GetMaxEncodedSize` 加强类型 span 入口再写流；`DecodeOptions.ApplyOrientation` 只对 JPEG 生效；`TryDecodeRegion` 的 region 坐标按输出坐标系解释。

> 破坏性变更（ADR-026）：WebP 有损编码的 spike 入口 `TryEncodeWebpLossy` 与 `WebpLossyEncodeOptions` 回收为 internal，不作为公开能力承诺；产品级编码器达标后重新公开。

### 新功能

- 编码支持按格式调用强类型入口。
- 解码可统一限制输入字节与图像尺寸。
- EXR 与浮点 TIFF 共用 Float 后缀入口，按数据魔数解码、按选项类型编码。
- `TryDecodeStream` 从流解码，支持不可 seek 流与输入字节上限。

### 优化

- 严格限界解码只解析一次头部。
- 编码默认选项不再创建对象。
- 解码临时解析对象与调色板拷贝减少。

### 问题修复

- 修复 WebP 与 TIFF 超大尺寸溢出。
- 修复 QOI 与 GIF 编码忽略行填充。
- 修复 PNG 与 TGA 畸形输入未受控失败。

已知限制：多线程并行、native 压缩、SIMD-512、HDR、ICC 与动画仍未启用。
