# BufferPool 长度契约审计（I-04）

> 日期：2026-12-01
> 规则：`Rent(minimumSize)` 返回的数组长度可能大于请求长度；数组是所有权句柄，`Span` 才是有效数据视图。
> 新增 `Rent(minimumSize, out Span<byte> requestedView)` 用于有效长度必须等于请求长度的调用点。需要池容量的调用点继续使用单参数重载。

## 生产调用点分类

| 类别 | 调用点 | 契约处理 |
|---|---|---|
| 已采用请求视图 | GIF 量化索引、WebP ALPH alpha、VP8L 主工作区与调色板展开区、VP8 有损载荷拷贝 | 使用 `Rent(size, out var view)`，只把 `view` 当有效数据 |
| 显式有效长度 | PNG inflate 原始行、TIFF tile/strip 写出、GIF LZW 输出、Zlib 输出 | 传 `rawSize`、`expected`、`length` 或 `AsSpan(0, written)`，不把池容量当产物长度 |
| 需要实际容量 | 门面流读取扩容、JPEG/PBM/QOI/WebP/PNG/GIF 编码上界、Zlib 压缩与试压探针 | 继续使用单参数 `Rent`；调用语义明确要求“至少这么大”，实际容量可更大 |
| 固定尺寸工作区 | JPEG 双槽条带与末行、TIFF tile/strip 复用缓冲、VP8 Y/U/V 平面 | 数组长度只作存储容量；有效行列数由图像尺寸与 stride 决定 |

## 已迁移的关键调用点

- `GifCodec.TryEncode`：`indicesView` 固定为 `pixelCount`，量化与 LZW 不再依赖池块实际长度。
- `WebpCodec.TryApplyAlpha`：`alpha` 固定为 `pixelCount`，避免把池块尾部容量当作透明像素。
- `Vp8lDecoder.TryDecodeInto` / `TryDecodeAlpha`：主工作区与展开区使用请求视图，再转换为 `uint` 跨度。
- `Vp8Decoder.TryDecode`：输入只拷贝到 `payloadView`，解码器仍接收完整所有权数组。

## 验证

- `RentWithView_ExposesOnlyRequestedLength`：视图长度等于请求值，写入反映到所有权数组。
- `RentWithView_ReturnRestoresOutstandingCount`：视图填充后正常归还未破坏记账。
- `Return_ForeignArrayTwice_Throws`：外来数组首次归还仍按兼容契约接受，第二次归还在 DEBUG 下失败。
- `Return_SameBufferTwice_Throws` 与并发重复归还测试覆盖本池数组。
- Release 全量测试通过。

## 边界

`Return` 只接收 `byte[]`，没有租借令牌，因此 DEBUG 门禁无法判断调用者身份。数组归还后再次租借时，旧所有者的迟到归还会先把状态改为已归还，真正所有者的下一次归还才会失败；门禁能发现别名，但不能把错误归因到具体调用者。消除这一限制需要引入租借令牌或 `IDisposable` 句柄，与 ADR-010 保留 `byte[] Rent/Return` 的决策冲突，本轮不改变公开内部契约。
