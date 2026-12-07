# ADR-033：CMYK/YCCK JPEG 解码

- 状态：已接受（2026-12-07）
- 决策人：项目负责人（「按最优方案，完整实现」授权，来源 FR-01）
- 关联：ADR-020（JPEG 缩放与范围）、ADR-024（错误语义）、`format-scope.md` §2.1、`docs/compliance.md` §2/§5

## 背景

印刷导出、扫描件与设计稿常见 4 分量 JPEG。本库此前把 4 分量一律按 `UnsupportedFeature` 拒绝（`format-scope.md` 把 CMYK 与 12 位列在同一行）。换库审计确认消费方的资产管线需要解码这类文件并重建为 sRGB，否则相关图片在模板变换路径上构建失败。

T.81 定义的是编码语法与熵流，没有规定 CMYK 的存储约定与色彩转换公式；Adobe APP14 的 `transform` 标志是事实上的行业约定。因此本决策必须把「按哪种约定解释」写清楚，否则同一文件在不同实现间会得到不同颜色。

## 决策

### 1. 支持范围

- `SOF0`（基线）与 `SOF2`（渐进式）的 4 分量、8 位、Huffman 熵流。
- 分量采样因子按文件声明处理；`1×1` 与 YCCK 的色度子采样都走现有上采样器。
- 算术编码（`SOF9`）、12 位、无损 JPEG（`SOF3`）仍返回 `UnsupportedFeature`，不因本决策改变。
- 输出固定为 RGBA8（`DecodeOptions.PixelFormat` 的其它布局在门面层转换一次），alpha 恒为 255，`ImageInfo.HasAlpha = false`、`BitsPerChannel = 8`、`Format = Jpeg`。

### 2. 色彩约定

按 APP14 `transform` 标志分派：

| transform | 解释 | 转换 |
|---:|---|---|
| 2 | YCCK | 先按 JFIF YCbCr→RGB 全范围公式得到 `C/M/Y` 油墨量，再与反转存储的 K 做乘性混色：`R = (255 - C) × K_stored / 255` |
| 0 | CMYK（Adobe 反转存储） | `R = C_stored × K_stored / 255`，`G`、`B` 同式；`C_stored = 255 - 油墨量` |
| 无 APP14 | 按 CMYK 直通 | 同 transform = 0 |

存储值 `C_stored = 255 - C_ink` 来自 Adobe 的「反转存储」约定；sRGB 转换用乘性减法混色（`(255 - 油墨量) × (255 - K_ink) / 255`），等价于两个存储值的乘积除以 255。该约定与 JPEG 规范无关，属于事实标准；实现与文档都按此声明，不做自适应猜测。

ICC 剖面（APP2）只透传原始字节（`TryReadMetadata`），解码路径**不做** ICC 色彩管理；带 ICC 的 CMYK 样本按上述约定转换，差异由验收判据（PSNR/平均通道差）界定。这与 `requirements.md` §6「ICC 色彩空间转换不做」一致。

### 3. 数据流

1. `JpegParser` 接受 4 分量并记录 APP14 `transform`；无 APP14 时默认 0。
2. 四个分量各自熵解码、反量化、IDCT，按采样因子上采样到全分辨率。
3. 4 分量缓冲交给新增的 CMYK/YCCK 转换内核，直接写目标 RGBA8 行：
   - YCCK：复用现有 YCbCr→RGB 内核得到 C/M/Y 油墨量，再与存储的 K 做乘性混色；
   - CMYK：`storedC × storedK / 255` 的整数形式（`+127` 四舍五入），无浮点。
4. `TryReadInfo` 对 4 分量返回源尺寸与 `Format.Jpeg`，不再提前拒绝。

### 4. 错误边界

| 输入 | 结果 |
|---|---|
| 4 分量 SOF0/SOF2，结构完整 | 成功 |
| 4 分量 SOF9 / 12 位 / SOF3 | `UnsupportedFeature` |
| 分量数不是 1/3/4 | `UnsupportedFeature` |
| APP14 长度非法、熵流损坏、采样因子越界 | `InvalidData` / `Truncated` |

### 5. 性能与确定性

- 新增转换内核走整数运算（ADR-005），不引入浮点；SIMD 形态按 `Kernels/` 登记（`kernel: jpeg.cmyk`），无实测收益的向量化不接入。
- CMYK 是新增路径，不影响既有 1/3 分量解码的产物与耗时；JPEG 基准键的判定语料不含 CMYK，性能判定沿用既有行，另在测试侧记录一次耗时观察（不进阈值表）。

## 后果

- 4 分量 JPEG 从「显式不支持」变为「支持」，`format-scope.md` §2.1 的 CMYK 行、`README.md` 已知限制段与 `docs/usage.md` 的错误说明同步更新。
- 12 位仍不支持，错误枚举从 `UnsupportedFeature` 的合并项拆开列示（FR-10 的错误语义表）。
- 不做 ICC 转换是产品边界，不是遗漏；带 ICC 的样本以约定公式 + PSNR 判据验收。

## 验证

1. PIL 13 生成 16×16、256×256、1024×1024 四种样本（基线 CMYK、渐进式 CMYK、YCCK、带 ICC 的 CMYK）；`TryReadInfo` 全部成功并返回源尺寸。
2. 与独立黑盒解码器（PIL，按同一 CMYK 约定）对比：sRGB 输出 PSNR ≥ 40 dB、平均通道差 ≤ 2；YCCK 与 CMYK 分开记录。
3. 既有 JPEG 基线/渐进式用例的产物与像素回归不变（1/3 分量路径零改动）。
4. 4 分量算术编码、12 位样本返回 `UnsupportedFeature`；损坏 APP14/熵流返回 `InvalidData` 或 `Truncated`。
5. Release 构建 0 警告；AOT 探针含 CMYK 用例；确定性用例连续两次解码逐字节一致。
