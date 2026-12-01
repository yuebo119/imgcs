# ADR-012：ICO / CUR / ANI 图标容器接入

- 状态：已接受（2026-12-01，随「处理层 + 低成本格式扩展 + 能力补齐」方案审批）
- 决策人：项目负责人（2026-12-01 方案审批）
- 关联：ADR-007（公开 API）、ADR-011（统一 API）、ADR-TGA-32-33（显式拒绝先例）、`format-scope.md` §3、`requirements.md` §6（动画不做）
- 触发：用户裁决「格式扩展·低成本线，ICO/CUR/ANI 优先」

## 背景

范围候选报告建议 ICO/CUR/ANI「复用 PNG 与 BMP，估计 1-2 天」。代码核查后两处复用缝不同：

1. PNG 条目：以 8 字节 PNG 签名开头的条目是完整 PNG 流，`PngCodec.TryDecode(in DecodeRequest, ...)` 可直接解码条目切片。
2. DIB 条目：`BmpCodec.TryParseHeader` 强制要求 `data[0..1]=='B','M'` 并从偏移 14 读 DIB 头（`BmpCodec.cs:154-161`）；ICO 内嵌 DIB 没有 14 字节文件头，高度是 XOR 位图与 AND 掩码之和（真实高度 = 高度/2），1/4/8 位还要把 AND 掩码转 alpha。DIB 像素解码不能复用 `BmpCodec`。

## 决策

### 1. 枚举与识别

- `ImageFormat` 增加 `Ico = 10`、`Cur = 11`、`Ani = 12`。ANI 需要枚举值才能经统一入口分派，推翻本 ADR 初稿「ANI 不单列枚举」的建议。
- `FormatDetector` 识别：ICO 为 `00 00 01 00`、CUR 为 `00 00 02 00`（并校验条目数非零与头部长度），ANI 为 `RIFF`+`ACON`。ICO/CUR 判定必须放在 TGA 启发式之前（ADR-007 已登记 BMP/ICO 与 TGA 同形误判）。

### 2. 容器解析

- `ICONDIR`：`reserved(2)=0`、`type(2)`（1=ICO，2=CUR）、`count(2)`。
- `ICONDIRENTRY`（16 字节）：`width(1，0 表示 256)`、`height(1，0 表示 256)`、`colorCount(1)`、`reserved(1)`、`planes(2)`/CUR 为 `hotspotX(2)`、`bitCount(2)`/CUR 为 `hotspotY(2)`、`bytesInRes(4)`、`imageOffset(4)`。
- 校验：条目数上限、`imageOffset + bytesInRes` 不越界、每项尺寸经 `DecodeOptions` 硬上限。

### 3. 条目解码与门面编排

C-11 与架构测试禁止 Codecs 互引，ICO 编解码不能直接调用 `PngCodec`。因此：

- `ImgCs.Codecs.Icon` 只负责容器解析、DIB 条目解码（XOR 位图 + AND 掩码，真实高度 = 高度/2）与容器写出。
- 门面 `ImgCs`（组合根）负责编排：解析容器选出条目后，PNG 条目构造子 `DecodeRequest` 调 `PngCodec.TryDecode`，DIB 条目调 `IconCodec.TryDecodeDib`。编码时门面先调 `PngCodec.TryEncode` 生成条目载荷，再交 `IconCodec` 组装容器。
- **不重构 `BmpCodec`**：BMP 解码已到内存带宽量级（25 GB/s），ICO 图标体积小、非性能目标，独立轻量 DIB 路径更安全。

### 4. 多尺寸选择

- 首版 `TryReadInfo` 与 `TryDecode` 选「像素面积最大」的条目；`ImageInfo` 报告该条目尺寸，`HasAlpha=true`。
- 按调用方目标尺寸选最近条目列后续版本。

### 5. 编码

- ICO 编码：门面用 `PngEncoder` 把源图编成单张 PNG 条目，`IconCodec` 写 `ICONDIR`+`ICONDIRENTRY`；CUR 额外写 hotspot（`CurEncodeOptions`）。
- 支持单尺寸与多尺寸编码：多尺寸由调用方提供各尺寸帧（可用 `ImgCs.Imaging.ImageOps.Resize` 生成），容器层不引入缩放依赖；CUR 每帧可带自己的热点。

### 6. ANI 范围（已裁决）

- 只做「格式识别 + 解出内嵌 ICO 的首帧」。完整动画时间轴与帧合成不做，与 `requirements.md` §6 一致。
- ANI 解析：`RIFF`+`ACON`，在 `LIST`/`fram` 中取第一个 `icon` 块作为内嵌 ICO，再走 ICO 解码路径。编码不支持。

### 7. 安全与确定性

- 沿用 `DecodeOptions` 收紧输入字节、边长与像素上限；条目数与递归（ANI 内嵌 ICO）深度显式设限。
- 输出统一 RGBA8；确定性要求同 ADR-005。

## 后果与风险

- BMP 热路径零改动。
- 正确性难点：DIB 高度/2、AND 掩码转 alpha、1/4/8 位调色板索引；需要独立黑盒 oracle 与手工构造样本对拍。
- ICO/CUR 不设为性能目标格式：perf 处理为「结构下限/观察」，不新增紧阈值键。
- 法律：ICONDIR/ICONDIRENTRY/DIB/RIFF-ACON 均为公开规范，无专利问题。

## 交付时必须同步

- `format-scope.md` §2.1/§2.2 增 ICO/CUR/ANI 行；§3 排除表按本 ADR 改写。
- `perf-thresholds.md` 增「结构下限/观察」行。
- `README.md` 与 `requirements.md` 的格式计数同步。
- `ImageFormat` 枚举、`FormatDetector`、`ImageCodec` switch、`PublicAPI.Unshipped.txt`。
- 测试：`IcoCapabilityTests`、`CurCapabilityTests`、`AniTests`、截断、畸形、oracle 对拍。

## 已裁决事项（原开放问题）

1. ANI 范围：识别 + 首帧。
2. 多尺寸默认：取像素面积最大。
3. oracle：优先用独立黑盒解码器（Windows 图标加载器或等价工具）；不可用时用手工构造样本 + 双精度参考，并在测试中登记「部分验证」。

## 任务拆分

见 `docs/task-plan.md` M6 任务表（T-M6-01 起）。
