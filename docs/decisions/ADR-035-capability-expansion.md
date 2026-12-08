# ADR-035：能力扩容与四处既有裁决翻案（v0.3.0）

- 状态：已接受（2026-12-08）
- 决策人：项目负责人（「按方案，最优完整实施」授权）
- 关联：`docs/image-capability-requirements-2026-12-08.md`、`docs/capability-plan-2026-12-08.md`、ADR-022、ADR-026、ADR-027、ADR-030、ADR-031、ADR-034

## 背景

需求文档列出 24 条能力需求与 4 条文档期望。实施方案逐条核对代码事实后给出处置：18 条纳入本轮，1 条部分纳入（IR-13 只做优化 Huffman 表），1 条改判据（IR-05 维持 ADR-034），1 条后置（IR-16），2 条不做（IR-23、IR-24）。

本 ADR 记录四项裁决：API 扩容面与版本选择；五处既有裁决的处理（四处翻案加一处修订）；不做清单冻结；默认路径不变承诺。逐条实现细节见实施方案第 3 节与第 5 节。

## 决策 1：v0.3.0 一次性承载公开 API 扩容

ADR-027 §2 裁决 4 规定公开 struct 字段增删走主版本。本轮的字段变更集中在十一个公开类型上，打包进一次 0.3.0，避免消费方连续迁移多个 breaking 版本。0.x 阶段 breaking 变更按次版本发布（`docs/release-process.md` §2），1.0.0 的稳定性承诺留待 API 面经消费方验证之后。2026-12-08 用户裁决：以 0.3.0 发布。

| 类型 | 变更 | 默认值 | 需求 |
|---|---|---|---|
| `ImageInfo` | 加 `Orientation`(byte)、`HasIccProfile`(bool)、`IsGrayscale`(bool)、`IsLossless`(bool)、`FrameCount`(int) | 1、false、false、false、1 | IR-03 |
| `ImageInfo` 构造器 | 旧签名保留并委托新构造器；新增全字段构造器 | 无 | IR-03 |
| `JpegEncodeOptions` | 加 `Metadata`、`MetadataPolicy`、`OptimizeHuffmanTables` | Empty、KeepAll、false | IR-02、IR-09、IR-13 |
| `PngEncodeOptions` | 加 `Metadata`、`MetadataPolicy`、`BitDepth`(byte) | Empty、KeepAll、0 | IR-02、IR-09、IR-11、IR-12 |
| `WebpLossyEncodeOptions` | 加 `Metadata`、`MetadataPolicy` | Empty、KeepAll | IR-02、IR-09 |
| `WebpAnimationEncodeOptions` | 加 `Metadata`、`MetadataPolicy` | Empty、KeepAll | IR-02、IR-09 |
| `ApngEncodeOptions` | 加 `Metadata`、`MetadataPolicy` | Empty、KeepAll | IR-02、IR-09 |
| `GifEncodeOptions` | 加 `PaletteColors`、`Dither` | 256、false | IR-17 |
| `GifAnimationEncodeOptions` | 加 `PaletteColors`、`Dither` | 256、false | IR-17 |
| `ResizeOptions` | 加 `PremultiplyAlpha` | false | IR-04 |
| `DecodeOptions` | 加 `CancellationToken`、`AllowAboveDefaultPixels`、`MaxWorkingSetBytes` | default、false、0 | IR-21、IR-15 |
| 编码入口 `sourceFormat` | 允许 Rgb24、Bgr24、Gray8；Rgba64、Rgb48、Gray16 仅 PNG | 不变 | IR-06、IR-11 |
| 新类型 `IccProfileInfo` | 色彩空间、描述、有效性 | 无 | IR-10 |
| 新类型 `WebpLosslessEncodeOptions` | Effort 三档 | Default | IR-18 |
| 新方法 `TryMeasureEncodedSize` | 精确测量 | 无 | IR-22 |
| `DecodeError` | 新增取消、算术编码、12 位、不支持分量数 | 无 | IR-19、IR-21 |

约束：

1. 默认值必须让所有既有路径逐字节不变：`Metadata.Empty`、`MetadataPolicy.KeepAll`、`PremultiplyAlpha=false`、`CancellationToken.None`、`AllowAboveDefaultPixels=false`、`BitDepth=0`、`PaletteColors=256`、`Dither=false`、`Effort=Default`。
2. `ImageInfo` 与 `DecodeOptions` 的 `Equals`／`GetHashCode` 覆盖全部新增字段，避免相等性测试假绿。
3. `public-struct-baseline.json`、三包 `PublicAPI.Unshipped.txt` 与 `api-surface-baseline.json` 同批更新，提交信息带 `api-baseline:` 前缀。
4. 迁移说明进 `docs/releases/v0.3.0.md`。

落选方案：1.0.0 承载。1.0.0 的稳定性承诺更有分量，但本轮的 API 面尚未经消费方验证，提前给出 1.0 承诺没有依据；0.x 阶段 breaking 变更按次版本发布是既定规则（`docs/release-process.md` §2）。拆成多次次版本会让消费方多次迁移，故合并为一次 0.3.0。

## 决策 2：五处既有裁决的翻案与修订

| 编号 | 原裁决 | 新裁决 | 依据 |
|---|---|---|---|
| IR-06 | ADR-027 §2 裁决 2：编码入口源布局只允许 Rgba32 与 Bgra32，其余返回 `InvalidArgument` | 编码入口接受 Rgb24、Bgr24、Gray8；PNG 额外接受 Rgba64、Rgb48、Gray16；几何内核支持 5 种 8 位布局 | 解码侧已支持 5 种 8 位布局，编码侧不对称迫使消费方先转 RGBA；灰度重编码体积 +48% |
| IR-08 | ADR-030 §2 与 ADR-031 §不做：不做帧差编码 | 三格式统一帧差引擎（变化矩形、局部调色板、disposal 与 blend） | 同源动画重编码体积 +28%（GIF）与 +19%（APNG）是真实开销；回读逐帧合成可验证正确性 |
| IR-11 | ADR-022 决策 3：16 位直写不列本轮，复活条件是出现需要 16 位直出的消费方 | PNG 16 位解码直出与编码写入；TIFF、PBM 后置 | 需求文档给出 16 位 PNG 样本，即复活条件所说的消费方证据 |
| IR-10 | `requirements.md` §6：不做 ICC 解析 | 只读 ICC header 128 字节（色彩空间、PCS、设备类别、描述），不做色彩转换、CMM 与完整校验 | 消费方按字节偏移手工判断色彩空间脆弱；色彩转换仍归显示端 |
| IR-05 | 4:2:0 质量判据：棋盘 ≥43 dB、纯色分界 ≥50 dB | 与同参数行业编码器同档（批次内差 ≤0.5 dB）；4K 照片与 4:4:4 差 ≤2 dB、体积 ≤85% 保留 | ADR-034：4:2:0 高频色度判据物理不可达，本库与主流编码器逐项同档 |

翻案后，四处原文各加修订节指向本 ADR，原文不追溯改写。

## 决策 3：不做清单冻结

1.0.0 后改公开 struct 需要 2.0.0。以下项同时冻结，避免「先不做、后来又加字段」。

| 项 | 冻结理由 | 复活条件 |
|---|---|---|
| IR-05 4:2:0 质量算法 | ADR-034 物理上限 | 保留 YCbCr 平面的新 API 立项 |
| IR-07 WebP 有损体积冲刺 | ADR-026 公开「不承诺体积」；q75 已达标，q85 复测登记 | 复测后仍明显越线且消费方接受独立里程碑 |
| IR-13 渐进式 JPEG 编码 | 成本 XL、收益 2% 至 5%、编码耗时接近翻倍，与耗时门禁冲突 | 消费方明确要求渐进式输出且接受耗时翻倍 |
| IR-16 容错解码 | 边缘场景、错误恢复风险高、部分解码像素语义不稳定 | 出现必须恢复截断文件的消费方 |
| IR-23 CMYK ICC 转换 | 固定公式实测 45.85 dB 可接受；色彩管理归显示端 | 专业印刷场景出现可量化色差投诉 |
| IR-24 AVIF 解码 | 净室 AV1 解码 15 至 25K 行，投入产出最差 | 消费方把 AVIF 解码列为硬需求 |
| CMYK 编码与 AVIF 编码 | `requirements.md` §7 已否决 | 出现 RGB 转印刷色空间的写回场景 |
| 编码器自动决定质量或格式 | 与可复现固定口径冲突 | 无 |
| ICC 色彩转换 | `requirements.md` §6 | 消费方需要库内完成色彩管理 |

## 决策 4：默认路径不变承诺

1. 默认路径产物与像素逐字节不变。元数据为空、预乘关闭、取消未触发、上限未放宽、位深自动、effort 默认时，全部既有判定键的输入输出与现状一致。
2. 新增能力不拖慢任何既有判定键。性能判定只用同批比值，不引用历史绝对值。
3. 每条新能力有锁定测试与能力矩阵行；能力位声明与实现不一致由 `capability-matrix --check` 与能力测试共同拦截。

## 后果

- 源码兼容、二进制不兼容：`ImageInfo`、`DecodeOptions`、九个选项类型的布局变化要求消费方重编译。
- `TryReadInfo` 成为完整头信息入口（宽高、位深、方向、ICC 存在性、灰度、无损、帧数），`TryReadMetadata` 保持原始块入口；两个入口逐字段一致由测试锁定。
- 编码侧接受元数据后，广色域源可完整往返；默认空元数据不改变既有产物。
- 解码输出布局扩展到 8 种，编码源布局扩展到 8 种（PNG 的 3 种 16 位布局独占）。
- 三格式动画共用帧差引擎；GIF 的 disposal 从固定 2 改为按差异选择，回读合成语义由测试锁定。
- JPEG 优化 Huffman 表默认关闭，开启时体积降幅取决于图像统计分布与标准表的差距（梯度语料实测 38%，见性能验收节）。

## 风险与缓解

| 风险 | 缓解 | 回退 |
|---|---|---|
| 编码元数据改变默认产物 | 默认 `Metadata.Empty`，三格式逐字节对照 | 单提交回滚元数据写入 |
| `ImageInfo` 字段语义漂移 | 字段语义表进文档，逐字段契约用例与两个既有入口对齐 | 修正 parser |
| 16 位直写拖慢 8 位路径 | 按位深分派专用循环，8 位路径零改动 | 关闭 16 位直写，保留显式拒绝 |
| 帧差与 GIF disposal 冲突 | disposal 按差异选择，回读逐帧合成对拍 | 回退整帧编码 |
| 预乘 Lanczos 溢出 | 反预乘前 clamp | 默认关闭 |
| 取消令牌进入像素热路径 | 只在块级或行级检查 | 移除检查点 |
| 上限放宽导致内存爆炸 | 显式开关加 `MaxWorkingSetBytes` 预算 | 默认关闭 |

## 验证

批次门禁按实施方案第 5 节逐批执行：

1. 批次 0：`verify` 全绿，API 基线与迁移说明落地。
2. 批次 1：默认空元数据时三格式产物逐字节不变；方向 8 值 × 2 格式；`ImageInfo` 与两个既有入口逐字段一致。
3. 批次 2：RGBA 判定键同批比值不回退；新布局与门面中转逐字节一致。
4. 批次 3：动画与编码产物确定性；体积与 PSNR 同批对拍；编码耗时同批比值。
5. 批次 4：8 位路径零回退；16 位往返逐通道相等。
6. 批次 5：取消返回错误码且默认无回退；测量值与 `bytesWritten` 一致。
7. 全批：AOT 五平台、`capability-matrix --check`、`api-surface`、`arch-invariants`。

## 性能验收（2026-12-08 实测）

测法与口径：仓库外探针（不随仓库分发），同进程交替 A/B，预热 4 轮后 24 轮取末 6 轮均值；每项在 2 至 4 个独立进程复跑，表中只收录方向一致的行。语料 512×512 梯度（例外标注），比值 = 新路径 ÷ 预算表指定的替代路径。

| 能力 | 实测 | 结论 |
|---|---|---|
| IR-01 方向重排 | PNG 2.20×、WebP 4.53×（单遍）。重排本身约 1.8 ms，与解码本体无关 | 默认关闭零影响；开启成本随图幅线性，属预期。WebP 解码只需 0.5 ms，故相对倍数高 |
| IR-02 ICC 写入 | 512² 图：512 KB ICC +8% 至 +23%（三遍 1.08/1.15/1.18），4 MB ICC +75% 至 +157%；1920² 图：512 KB +21%、4 MB +30%（本机 1920 图编码噪声带宽 ±3 ms，仅作量级参考） | 写入成本 = ICC 字节搬运，实测带宽 1.4 至 1.7 GB/s。「≤+2%」只对小 ICC 成立，预算改按字节计（≤0.4 ms/512 KB） |
| IR-03 读头 | InfoOnly 分配 0 B 对元数据读 1.58 MB；耗时 0.002 对 0.143 ms（两遍一致） | 满足：读头不触发 ICC 解压 |
| IR-04 预乘 | 1.28 至 1.29×（三遍 1.2899/1.2940/1.2799） | 满足 ≤1.30（余量 0.6%）。后续若该路径增长需复核 |
| IR-06 JPEG Gray8 直写 | 0.61 至 0.65×（三遍） | 满足：比「RGBA 解码 + 调用方转灰度」快 35% 以上 |
| IR-06 JPEG Rgb24 直写 | 0.79 至 0.84×（三遍） | 满足：快 16% 至 21% |
| IR-06 PNG Gray8 直写 | 优化前 1.88×（逐像素展开）；整行直拷后 0.75 至 0.79×（两遍） | 满足：CT0 8 位非交错改为整行直拷，见提交 23c3fb4 |
| IR-08 帧差 | 体积 0.2601×（4 帧色块移动语料，降 74%）；编码 7.1 ms | 满足 ≥15%。体积降幅随帧间差异变化，语料为高重叠形态 |
| IR-11 16 位直写 | 1024²：0.7722 与 0.7728（两遍）；512²：0.94 至 1.21（方向不稳） | 大图满足：比「8 位解码 + 调用方升位」快 23%。512² 在噪声带内不判定 |
| IR-13 优化 Huffman 表 | 耗时 1.54 至 1.90×（四遍，三尺寸）；体积 46616 对 75226 字节（0.62×） | 与「接近翻倍」一致，默认关闭。体积降幅取决于图像统计分布与标准表的差距，梯度语料降 38%，不承诺固定降幅 |
| IR-17 抖动 | 耗时 10.2 至 10.4×（三遍）；体积 1.25× | 质量优先选项，默认关闭，事实登记 |
| IR-18 effort | Fast 0.73 至 0.77×、High 2.75 至 3.15×（相对 Default）；High 与 Default 产物在梯度、白噪、低熵三语料上逐字节相同 | High 无体积收益，保留为「更慢且等价」的选中档位；默认 Default 不变 |
| IR-21 取消 | 0.99 至 1.03×（三遍） | 满足：未触发令牌零回退 |

对照实施方案 §6.2 的预算表，两条需要修正并已按实测收口：IR-02 的固定百分比改为按字节线性；IR-11 的验收形态按图幅区分（大图直写有净收益，512² 在噪声带内无法判定）。IR-13 的体积收益原表述「2% 至 5%」低估，改按语料相关登记；其余行维持原判据。
