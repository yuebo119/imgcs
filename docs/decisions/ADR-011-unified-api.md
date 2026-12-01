# ADR-011：统一标准 API 与兼容层移除

- 状态：已接受（2026-12-01）
- 决策人：项目负责人（2026-12-01 批准统一 API 重构方案）
- 关联：ADR-007、ADR-009、ADR-010
- 实施入口：`docs/design/extreme-redesign-plan.md` 与任务清单的后续统一 API 阶段

## 背景

当前公开 API 保留多轮兼容设计，存在旧重载转发、Stream 薄适配、默认选项工厂、基类选项和无效属性。实现侧还存在严格 options 重复解析、默认选项对象分配和运行时类型检查。项目负责人明确不考虑旧 API 兼容，要求以最优接口、最强性能和统一架构为目标重新收敛。

## 决策

### 1. 唯一解码入口

- `DecodeOptions` 合并为唯一 `readonly struct`，直接承载 `MaxEdge`、`MaxPixels`、`MaxInputBytes`。
- 删除 `DecodeLimits`、`DecodeContext` 与公开 `ImageLimits`。
- `TryReadInfo`、`TryDecodeInto`、`TryDecode` 只保留带 `in DecodeOptions options = default` 的标准签名。
- 默认 `DecodeOptions` 等价于项目硬上限，默认路径不增加头部解析或分配。
- 删除 `TryDecode(Stream, ...)`。

### 2. 强类型编码入口

- 删除 `EncodeOptions` 基类。
- 各格式选项改为独立 `readonly struct`，只保留实际生效字段。
- 删除 `QoiEncodeOptions`、`WebpEncodeOptions` 和四个无效属性。
- `ImageCodec` 按格式提供 `TryEncodeJpeg`、`TryEncodePng` 等强类型入口。
- QOI、WebP 使用无 options 入口。
- 删除 `GetDefaultOptions`、`SupportedFormatCount`、`IsDecodeSupported`、`IsEncodeSupported` 与 `CapabilityMatrix`。
- `GetMaxEncodedSize` 删除 options 参数。
- 删除 `TryEncode(..., Stream)`。

### 3. 统一内部请求与结果

- 保留静态门面、枚举 switch 和四层单向依赖。
- 新增栈上 `PixelSource`、`PixelDestination`、`DecodeRequest`、`DecodeResult`、`EncodeRequest<TConfig>`、`EncodeResult`。
- 九格式解码入口统一为 `TryDecode(in DecodeRequest, out DecodeResult)`。
- 九格式编码入口统一为 `TryEncode(in EncodeRequest<TConfig>, out EncodeResult)`。
- 不保留标量参数旧入口；编码实现私有 `EncodeCore` 只接收同一请求类型。
- 不引入接口、注册表、DI、函数指针或反射。
- 不建立九格式大 union 解析计划，各格式保留专属 Header/Plan。

### 4. 性能保持

- 现有内核、SIMD、池化、直写、两段式和确定性实现不回退。
- 默认编码配置使用静态 readonly struct，不在调用时分配。
- 严格解码由 Codec 解析一次后校验 limits，消除重复格式识别和重复解析。
- 源与目标容量校验统一使用末行不含 stride 填充的公式。
- Parser/Header 深度重构按格式分期，每期单独 A/B、哈希和分配验收。

### 5. 破坏性发布

本轮不保留源码或二进制兼容。旧签名、旧选项和兼容测试直接删除，不标记 Obsolete，不建立转发垫片。CHANGELOG 明确 Breaking Changes。

## 取代条款

本 ADR 取代以下现行要求：

- ADR-007 的“旧签名原样保留”“增量重载兼容”条款。
- ADR-009 的“公共 API 不改签名”、保留 Stream 与 `GetDefaultOptions` 的现行效力。
- ADR-010 的“公开 API 只增不减”“旧方法转发 Default”“二进制兼容优先”条款。

上述 ADR 的历史决策与当时依据保留，只在现行条款处标注被本 ADR 取代。

## 验证

1. PublicAPI 精确匹配唯一标准 API，无 Obsolete、无 Legacy/Compatibility 命名。
2. 反向编译测试证明旧 Stream 与通用编码签名失败；省略 options 是标准签名的合法调用，不代表旧重载存在。
3. 九格式产物哈希与冻结基线一致。
4. 31 键两批判定批、64/256 小尺寸、分配与 AOT 门禁不回退。
5. `bash tools/verify.sh` 全绿。
