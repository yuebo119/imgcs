# ADR-022：架构 v3，能力表、统一解码 Job 与固定文件职责

- 状态：已接受（2026-12-02 提案，2026-12-06 冻结为已接受）
- 取代：无
- 部分修订：ADR-007（公开 API 契约）、ADR-009（架构 v2 的决策 2）
- 延续：ADR-011（统一标准 API）、ADR-021（API 面收敛）
- 详细设计：`docs/architecture.md`（合并版，v3 设计已并入）
- 论证：`docs/architecture-v3-argument.md`（逐条评估七项决策，含自我反驳与决策门）

## 背景

ADR-016 至 ADR-021 在 2026-12-01 至 2026-12-02 之间向库里加了八组能力：8 位解码布局、17 项滤镜、TIFF 平铺与浮点、PNG 有损调色板、元数据透传、16 位输出、按需区域解码、JPEG DCT 缩放、流式入口、动画帧枚举、TIFF 多页与 BigTIFF。每组能力落地时都开了新入口，没有回到统一模型里改造。

结果是当前代码的四个可测量事实：

1. `ImageCodec` 有 42 个公开方法，分布在 10 个按能力切分的 partial 文件里。同一格式的解码语义存在多个入口，TIFF 有四个，EXR 有两个，PNG 有三个。
2. 能力矩阵在五处分别表达：公开 API、门面分派、codec 防御性检查、`format-scope.md` 人工表格、`XxxCapabilityTests` 手写用例。五处之间没有机械绑定。
3. stride 容量校验有 6 处实现，输入字节上限校验有 6 处，布局有效性校验有 3 处。新增入口漏掉一项时现有测试不会红。
4. 16 位源请求 16 位输出时经 8 位中转，丢低 8 位精度。`PixelOps.RgbaToRgba64` 只接受 `ReadOnlySpan<byte>` 源，全部 codec 只写 RGBA8 目标，`HighDepthOutputTests` 的 10 个测试方法全部使用 8 位源。

同时 `architecture.md` 第 2.1 节记录了一条反直觉事实：把 `JpegHuffmanTable` 与 `EntropyBitReader` 迁回 Jpeg 程序集后，渐进式解码慢 1 到 2 ms，迁移已回滚（BL-42）。根因是 JIT 不跨程序集内联。这条事实说明程序集边界是性能约束，当前的"Core 边界只做文档标注"（ADR-009 决策 2）不足以表达它。

## 决策

### 决策 1：能力矩阵成为单一事实源

新增 `ImgCs.Core.Capabilities.CodecCapabilityTable`，13 行，每行一个 `CodecEntry`，携带 `DecodeCapability` 与 `EncodeCapability` 两个位集、源位深上限、以及该格式会让哪些形态选项产生效果（`OptionScopes`）。

门面在格式识别之后、解析之前查表。不支持的能力直接返回 `UnsupportedFeature`，零解析成本。codec 不再承担防御性能力判断（例如 `TiffCodec` 内对 `file.IsFloat` 的检查，EXR 的 `InfoOnly` 特例分支）。

`docs/format-scope.md` 第 2 节的两张矩阵由 `tools/capability-matrix.mjs` 从表生成，`--check` 做双向一致校验，`--coverage` 校验每个声明的能力位都有对应用例。

### 决策 2：解码请求统一为 `DecodeJob`，输出域成为请求字段

`DecodeRequest` 升级为 `DecodeJob`，由三部分组成：

- `DecodeContext`：从 `DecodeOptions` 解析得到的值类型快照，含命中的能力位。
- `OutputSink`：`OutputDomain`（Bytes8、Float32）加对应的 span 与 stride。两种域由同一结构承载，不再各开一套入口；16 位布局走门面 8 位解码后升位，不占用独立输出域。
- `JobScope`：`ScopeKind`（Whole、RowWindow、Region、Frame、Page）加行窗口、矩形、帧索引、页索引。

`DecodeJob.TryPrepare` 成为唯一的校验与分配点，承担现在散在六处的输入上限、尺寸上限、目标容量与分配逻辑。`DecodeResult` 的分配字段改为 `AllocatedPixels`（`byte[]?` 与 `float[]?` 两个引用字段的联合），避免装箱。

浮点解码从"一套平行入口"降为"一种输出域"。`TiffCodec.TryDecodeFloat`、`TryDecodeFloatInto`、`TryParseFloatPlan` 与 `ExrCodec` 的独立签名被删除，公开 API 的 `Float` 后缀保留（ADR-021 的裁决不变），底层走同一个 `TryDecode(in DecodeJob, out DecodeResult)`。

### 决策 3：16 位静默降质先由显式拒绝消除

当前 16 位源请求 16 位布局时经 8 位中转，丢低 8 位且无提示。本决策分两步，第一步即生效：

1. 源位深大于 8 且请求 `Rgba64`、`Rgb48`、`Gray16` 时返回 `UnsupportedFeature`。`requirements.md` FR-D-09 与 `format-scope.md` 补该边界。成本约 10 行加两个测试。
2. `DecodeCapability.Depth16` 能力的直写通路（PNG、TIFF、PBM 三条）不列入本轮，复活条件是出现需要 16 位直出的消费方，或 `Imaging` 层增加 16 位布局支持。

理由见论证稿 2.3：显式拒绝消除"静默降质"这个最严重的问题，成本比三条直写通路低一个数量级；直写通路的收益取决于是否存在真实消费方，而该证据当前不存在。

**2026-12-08 复活记录**：第 2 步的复活条件命中。`docs/image-capability-requirements-2026-12-08.md` 给出 16 位 PNG 的消费方证据（16 位灰度 PNG 1262 B 输入被输出为 1-bit 调色板 242 B），按 ADR-035 决策 2 立项 PNG 16 位直出与编码写入；TIFF 与 PBM 仍按「无消费方证据」保持拒绝。原文不追溯改写。

### 决策 4：文件职责固定为七类，400 行上限

`Parser`、`Decoder`、`Encoder`、`FrameReader`、`Metadata`、`Plan`、`Kernels`。`Codec` 是入口，`Types` 是纯类型定义，两者不计入七类。

单文件超过 400 行需要在 `tools/file-size-baseline.txt` 登记（只许收敛，不许膨胀），由 `tools/file-size-check.mjs` 机械检查。文件名与顶层类型不匹配的情形同样走 `tools/naming-baseline.txt`，聚合文件（Types/Options/Enums/Constants 后缀）除外。

实测存量：400 行阈值下 23 个文件超限，命名不匹配 4 个。两者都只拦新增与膨胀，不要求立即清理。

`GifCodec.cs` 的混合职责曾按 ADR-009 决策 4 裁决"只改文档不重排"，本 ADR 把它重新列为待拆分项，触发条件是 GIF 编码进入优化轮。

### 决策 5：程序集边界成为显式规则，SharedSource 先做单点实验

新增 `src/SharedSource/` 目录，不产出程序集，由目标项目用 `<Compile Include>` 链接。准入三条同时成立：类型出现在每符号或每像素循环里、语义不专属某一格式、链接后 `ab-verify` 方向为正或噪声带内不倒退。

机制启用前只做一个实验：`Crc32` 链接进 Png 程序集，Core 保留原副本供其它项目。判据是 `ab-verify --kernel png-decode` 比值低于噪声带下沿；不可判定记为未通过。

`EntropyBitReader`、`JpegHuffmanTable`、`PixelOps` 热段三个候选在 `Crc32` 实验通过后才评估。

理由见论证稿 2.5：现有唯一实测证据（BL-42，迁回同程序集后渐进式慢 1 到 2 ms）指向与假设相反的方向；源码链接还会带来代码重复、i-cache 压力与两份副本优化形态不一致的代价。机制未验证前批量推广属于无证据行动。

## 理由

### 为什么不是"继续加 partial 文件"

当前 42 个方法每个都对，问题在增长速率。ADR-016 至 ADR-021 在两天内加了 8 组能力，按当前形态每组能力要动 5 到 8 处。能力表把这件事压到 2 处（表加一行、声明支持的格式加一位），且那 2 处都在同一文件内。

### 为什么输出域用 enum 加三个 span 字段，而不是泛型

泛型 `DecodeJob<T>` 会让每个 codec 为每种域特化一份，AOT 下代码量按格式数乘域数增长。三个 span 字段加一个 enum 的联合在 IL 上是三个引用加一个字节，热路径按 Domain 分支一次即可。`Span<byte>` 与 `Span<float>` 都是 16 字节，联合结构大小不变。

### 为什么保留静态 switch 分派

ADR-009 已裁决，`docs/design/extreme-redesign-plan.md` 3.2 也给了论证：门面每图调用一次，函数指针表能省的分支在此量级可忽略，属过度工程。v3 只清理 switch 内的格式特例（EXR 的 InfoOnly、图标的三格式共用），不改分派机制。

### 为什么不把诊断字段改成 ref struct 传递

会让所有 codec 方法签名多一个参数，且 `tools/diagnostic-guard.mjs` 已能机械拦截无门控用法。给一个已被门禁覆盖的妥协再加一层结构，代价大于收益。

### 为什么 16 位缺口列为本轮决策而不是登记了事

它是数据静默降质，不是性能或便利性问题。需求侧 `FR-D-09` 的表述没有覆盖 16 位源，测试侧 10 个方法也全部回避了这个组合，两处同时缺失说明它不是"有意为之的边界"。按 `requirements.md` 第 1 节的目标排序，正确性排在性能之前。

## 后果

### 正面

- 新增能力的改动位置从 5 到 8 处降到 2 处。
- 同一校验只有一处实现，行为漂移的窗口关闭。
- 16 位源到 16 位输出保留精度。
- 能力矩阵与文档、测试之间由工具绑定，人工同步的失效点消失。
- 程序集边界从"个案妥协"变成有准入条件的机制，BL-42 有可执行的复活路径。

### 负面

- P3 阶段会一次性替换所有解码路径，回归面覆盖全部 9 个格式。缓解方式是按格式分批切换。
- 文件拆分（P5）与代码布局相关，BL-42 已证明布局变化可以让性能倒退 1 到 2 ms。每项拆分必须 `ab-verify`。
- `TryDecodeTiffPage` 与 `TryReadTiffPageCount` 的改名是破坏性 API 变更。按 `no-compat-api-surface` 直接改，不留转发，需用户裁决。
- 能力表本身是一份需要维护的数据。若某个格式的能力变化而表没改，`--coverage` 会红，但没有运行时保护。

## 未采纳的备选

| 备选 | 否决理由 |
|---|---|
| 用 `ICodecBackend` 接口统一后端 | AOT 下仍是虚调用；接口表在每图一次的分派点没有收益，与 ADR-009 的裁决冲突 |
| 用泛型 `DecodeJob<T>` 承载输出域 | 每格式乘每域的特化，AOT 代码量膨胀 |
| 删除 `Float` 后缀，改为 `Span<float>` 重载 | ADR-021 刚裁决保留后缀；后缀承载"专用能力"语义，比重载更不易误用 |
| 保留 `DecodeRequest` 加字段 | 三个模式加行窗口已经让结构承载了过多语义，继续加字段会把 `TryPrepare` 变成分支森林 |
| 一次性重写全部 codec | 违反增量交付与性能验证纪律；P3 的分批切换已经能拿到主要收益 |

## 待裁决

1. `TryDecodeTiffPage` 与 `TryReadTiffPageCount` 是否直接改名为去格式名版本。建议直接改。
2. 16 位缺口是否按决策 3 的两步走。建议本轮只做显式拒绝，直写通路待消费方证据。
3. SharedSource 是否按决策 5 只做 `Crc32` 单点实验。建议是。

## 论证结论摘要

完整论证见 `docs/architecture-v3-argument.md`。该文件对本 ADR 做了三处修正，已回写到上文：

| 修正 | 位置 |
|---|---|
| 七项改造拆为"解决当前问题"与"只影响未来成本"两组 | 论证稿 1.3，实施顺序见 `docs/design/seven-duties-refactor-2026-12-02.md` |
| 16 位从"直写"改为"先显式拒绝" | 决策 3 |
| SharedSource 从"四候选取证"改为"单点实验" | 决策 5 |

论证稿对方案本身的综合评分为 6.5/10，低于"整体推进"的门槛。三项阻碍达到更高分的因素都不是设计问题，而是外部输入缺失：16 位直出的真实消费方、文件拆分的导航痛点证据、程序集边界的正收益实测。
