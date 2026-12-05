# ADR-024：错误模型数值统一与「能力缺失」语义

- 状态：已接受（2026-12-05）
- 决策人：项目负责人（「按问题清单完整修复」授权，Q2/Q3 按建议裁决）
- 关联：ADR-007、ADR-011、ADR-019、ADR-023

## 背景

2026-12-05 API 审计查出两处跨层不一致。

**错误枚举重复。** 三套错误枚举载有同一批通用概念，但数值各不相同：

| 概念 | DecodeError | EncodeError（旧） | ProcessingError（旧） |
|---|---:|---:|---:|
| UnsupportedFeature | 4 | 1 | 4 |
| DimensionTooLarge | 5 | 3 | 3 |
| 目标缓冲不足 | DestinationTooSmall = 6 | BufferTooSmall = 4 | DestinationTooSmall = 2 |
| InvalidArgument | 无 | 2 | 1 |

跨层日志、错误映射与统一重试策略需要三套 switch，也无法按数值归并同一概念。分开三套类型的理由成立（解码有 `InvalidSignature`、`Truncated`、`Incomplete`，编码有 `CannotEncode`），但通用概念不该各有一套数值。

**「能力缺失」三种表达。** 三个查询入口对不支持该能力的格式给出相反结果：

| 入口 | 旧行为 |
|---|---|
| `TryReadPageCount` | `false` + `UnsupportedFeature` |
| `TryEnumerateFrames` | `true` + 降级单帧 |
| `TryReadMetadata` | `true` + 空快照 |

三者各自可辩护，组合后无法归纳成规则，文档只能逐条写。

## 决策

### 1. 通用概念统一数值

三套枚举的通用概念取同一数值，层专属值追加其后：

| 值 | 含义 | DecodeError | EncodeError | ProcessingError |
|---:|---|---|---|---|
| 0 | 成功 | None | None | None |
| 1 | 魔数不匹配 | InvalidSignature | — | — |
| 2 | 结构未完成前结束 | Truncated | — | — |
| 3 | 结构完整但内容非法 | InvalidData | — | — |
| 4 | 能力边界 | UnsupportedFeature | UnsupportedFeature | UnsupportedFeature |
| 5 | 尺寸超限 | DimensionTooLarge | DimensionTooLarge | DimensionTooLarge |
| 6 | 目标缓冲不足 | DestinationTooSmall | DestinationTooSmall | DestinationTooSmall |
| 7 | 像素数据缺失 | Incomplete | — | — |
| 8 | 参数非法 | — | InvalidArgument | InvalidArgument |
| 9 | 编码器内部约束 | — | CannotEncode | — |

`EncodeError.BufferTooSmall` 与 `DestinationTooSmall` 同义，合并为后者并改值 4 → 6。不保留旧名。

### 2. 查询类入口对能力缺失统一降级

规则：只读查询永不因「格式没有该能力」失败，转换类操作保持 `UnsupportedFeature`。

- `TryReadPageCount`：已知格式但未声明 `Pages` 时返回 `pageCount = 1` 并成功；格式无法识别仍返回 `InvalidSignature`。
- `TryEnumerateFrames`：保持「静态图返回单帧」。
- `TryReadMetadata`：保持「空快照且 `None`」。
- `TryDecodePage` 与 `TryDecode` 是转换类入口，维持 `UnsupportedFeature`。

## 后果

- 跨层错误处理可以按数值归并通用概念，无需三套 switch。
- `EncodeError.DestinationTooSmall` 的含义与解码侧一致：目标不足，`bytesWritten` 回填所需大小。
- 三套类型保留，编译期仍能区分「编码入口不会返回 InvalidSignature」。
- 页数查询对 PNG/JPEG 等单页格式返回 1，调用方不需要分支判断「该格式有没有多页概念」。

## 验证

1. `dotnet build ImgCs.slnx -c Release`：0 警告 0 错误。
2. 全量测试全绿，含 `EncodeError.DestinationTooSmall` 断言更新（31 处源码与测试引用）。
3. `TiffMultiPageTests.NonTiff_PageCountReturnsOne_DecodePageUnsupported` 锁定新语义：页数查询返回 1，按页解码仍拒绝。
4. `PublicAPI.Shipped.txt` 的枚举值行与源码一致。
