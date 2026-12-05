# WebP 有损编码达标里程碑（M16）

> 用途：本文件是独立窗口实施该里程碑的唯一入口，自包含。开始前只读本文件与 `docs/compliance.md` 第 1、3、4、5 节。
> 前置裁决：ADR-015（spike 结论，PSNR 与耗时达标、体积未达）、ADR-026（本里程碑立项与判据口径）、`docs/api-architecture-audit-2026-12-05.md` 第 7 节。
> 状态：已立项（ADR-026 已接受，2026-12-05）。文档与 ADR 已定稿；实施从 W0-5 公开面回收开始。
> 公开面约束：现状 `TryEncodeWebpLossy` 与 `WebpLossyEncodeOptions` 是 public 且在 `PublicAPI.Shipped.txt`（2026-12-05 核对）。W0-5 先回收为 internal 并删对应行；达标后 W4-4 一次性转 public，属纯增量。

## 1. 目标与判据

体积 1.47 至 2.02 倍（ADR-015 的 PhotoLike/UiLowEntropy 两语料口径）是 ADR-015 唯一未达项。目标是把编码器做到产品级，判据全部满足才公开 API。

| 判据 | 阈值 | 口径 |
|---|---|---|
| 体积比 | 中位数 ≤1.30，最差语料 ≤1.40 | 同 q、同语料，ours 产物字节数 / 对照编码器产物字节数 |
| PSNR 差 | ≤ 0.5 dB | 两侧产物统一用对照解码器解码后对源比，ours PSNR 减对照 PSNR，同 q；避免本库解码差异混入 |
| 耗时比 | ≤3.0 | 同机同批、同进程交替，ours / 对照，多轮取中位 |
| 产物可解码 | 独立解码器读回成功 | 对照实现解码 ours 产物，像素按 PSNR 判据 |
| 确定性 | 逐字节一致 | 同输入同参数连续两次编码产物相等（ADR-005） |

判据载体：ADR-026 已修订 `docs/requirements.md` 2.5 与 FR-E-02、`perf-thresholds.md` 第 3 节与 WebP-lossy 行。2.5 的通用体积线 1.05× 不适用于本格式，理由见 ADR-026；PSNR 沿用 2.5 的 0.5 dB（ADR-015 实测 −0.09 至 −0.18 dB，余量充足）。

语料口径：与 bench 判定同源的六档 `TestCorpusProfile`：PhotoLike、UiLowEntropy、Gradient、WhiteNoise、TextLike、MixedPanels。文本是有损编码的典型弱点，纳入判定。尺寸覆盖 64×64、128×96、256×256、512×512 与非 16 倍数（如 17×13）。q75 全六档全尺寸作主判据；q50、q90 只在 128×96 与 512×512 两档跑，作质量阶梯稳定性检查。另加外部图观察批，不进判定。

体积中位数与最差值两栏都要记录，只报中位数视为口径不全。

## 2. 现状盘点

| 组件 | 现状 | 文件 |
|---|---|---|
| 编码器 | 最小关键帧：全部宏块 I16（DC）预测、色度 DC 预测、单 token 分区、单一基础量化器、无 skip、无 B_PRED、无环路滤波、无 RD | `src/ImgCs.Codecs.Webp/Vp8/Vp8Encoder.cs`（394 行）、`Vp8Encoder.Kernels.cs`（188 行） |
| 熵编码 | bool 区间编码器与 token 树写出已实现；B_PRED 无 Y2 的系数路径需扩展 | `Vp8RangeEncoder.cs`（190 行）、`Vp8Encoder.Tokens.cs`（123 行） |
| 16×16 预测 | `Predict16(int mode, int x, int y)` 已实现四种 I16 模式 | `src/ImgCs.Codecs.Webp/Vp8/Vp8Decoder.Predict.cs` |
| 4×4 预测 | 十模式齐全（case 0 至 8 加 default 的 B_HU），可直接抽为编码侧共享内核 | 同上 |
| IDCT 与反量化 | 已实现，编码侧重建已对偶（ADR-015 第 5 节） | `Vp8Decoder.Idct.cs`、`Predict.cs` 的 `DequantizeBlock` |
| 环路滤波 | 已实现并由 `Vp8Decoder.Frame.cs:157` 调用；`LoopFilterFrame()` 是私有方法，绑定解码状态（`_mbYMode`、`_mbSkip`） | `src/ImgCs.Codecs.Webp/Vp8/Vp8LoopFilter.cs`（221 行），注释引用 RFC 6386 第 15 节 |
| 对照测试 | `WebpLossyParityTests` 已用对照编码器比 PSNR、体积、耗时，当前体积回归防线 2.5 倍；现覆盖 PhotoLike/UiLowEntropy 两组尺寸，W0-2 扩到六语料五尺寸 | `tests/ImgCs.Tests/Codecs/Webp/WebpLossyParityTests.cs` |
| 往返测试 | `WebpLossyEncodeTests` 覆盖往返、确定性、质量阶梯、缓冲不足、非 16 倍数 | 同目录 |
| bench 探针 | 无有损编码专用探针，只有成本与解码探针 | `bench/ImgCs.Benchmarks/WebpCostAbProbe.cs` 等 |

关键结论：解码器已具备十种 B_PRED 模式与环路滤波的数学实现，编码侧的主要工作是把这些数学变成可复用的静态内核并按对偶调用，不需要从零推导算法。

### 2.1 W0-2 首次基线（2026-12-05）

六语料 q75 首测，数据入库 `bench/results/webp-lossy-baseline-2026-12-05.json`，共 54 组（q75 三十组、q50/q90 各十二组）。

| 语料 | 体积比中位（q75） | 最差尺寸 | PSNR 差范围 | 说明 |
|---|---:|---|---:|---|
| Gradient | 5.31 | 13.59 @512×512 | −0.05 至 −1.10 | 体积数量级缺口，尺寸越大越差 |
| PhotoLike | 2.02 | 2.56 @512×512 | −0.12 至 −0.18 | 与 ADR-015 同量级 |
| TextLike | 2.01 | 2.06 @512×512 | −1.91 至 −2.13 | 质量缺口，疑与量化映射有关 |
| MixedPanels | 1.85 | 2.21 @512×512 | −0.08 至 +0.02 | |
| UiLowEntropy | 1.47 | 1.99 @256×256 | −4.85 至 −0.01 | 小尺寸质量缺口 |
| WhiteNoise | 0.63 | 0.70 @17×13 | −4.72 至 −5.00 | 体积与质量同时低于参考，q75 实际强度偏狠 |

汇总：q75 体积中位 1.87、最差 13.59；PSNR 最差 −5.00 dB；耗时最大 0.23×。

两个结论：

1. 质量档映射需要校准（新任务 W0-7）。WhiteNoise 与 UiLow 小尺寸的 PSNR 差 −4.7 至 −5.0，同时体积只有参考的 0.6 至 0.7 倍，说明 ours 的 q75 实际量化强度高于参考。按同 q 的 PSNR 对齐后，这两类语料的体积比会上升，阶段目标按校准后基线重设。
2. Gradient 是唯一数量级缺口。平滑渐变在参考编码器下压到 9 KB（512×512），ours 写 124 KB。B_PRED、滤波与 RD 的常规收益不足以覆盖 10 倍差距，需要在阶段 1 与阶段 4 专项验证 skip 与残差稀疏化；阶段 4 后仍 >1.40 时按第 7 节维持 internal。

同日补充：首次用对照解码器解 ours 产物时发现 frame tag 漏写 `show_frame` 位（RFC 6386 §9.1 bit 4），标准解码器拒绝「不可见首帧」。已在 `Vp8Encoder.cs` 修复（tag 或上 `0x10`），产物可被对照解码器解码。PSNR 在统一解码口径（两侧均用对照解码器）下几乎不变，质量缺口不是解码差异。

质量档扫描（q75/90/95/100，WhiteNoise 512×512、TextLike 512×512、UiLow 64×64）证伪了「q 映射偏差」假设：WhiteNoise 的 PSNR 差在四档均为 −4.72 至 −4.73 dB，体积从 0.63 升到 1.17；UiLow 64×64 同样四档不动（−4.85 至 −4.88）；TextLike 从 −1.93 到 −3.47 反而更差。瓶颈是编码通路的固定损失（RGB→YUV 转换或 4:2:0 下采样），不是量化器。W0-7 改写为固定损失归因。

### 2.2 B_PRED 后复测（W1-2/W1-3，2026-12-05）

十模式 SAD 决策与逐块重建已落地，数据入库 `bench/results/webp-lossy-bpred-2026-12-05.json`。

| 指标 | W0-2 基线 | B_PRED 后 | 阶段目标 |
|---|---:|---:|---:|
| q75 体积中位 | 1.87 | 1.31 | 两语料 1.30 至 1.38（已超） |
| 最差语料 | Gradient 13.59 | Gradient 4.45 | |
| 耗时最大 | 0.28× | 0.38× | ≤3.0× |

按语料中位：Gradient 5.31→2.40、PhotoLike 2.02→1.24、TextLike 2.01→1.45、MixedPanels 1.85→1.38、UiLow 1.47→1.06、WhiteNoise 0.63→0.54。Gradient 的降幅验证了「该语料每行重复、B_VE 垂直预测可压到零残差」的判断。剩余缺口：Gradient 512 仍 4.45×，TextLike 1.45×，PSNR 固定损失未解（W0-7）。

W1-2b 的 I16 四模式实测后回退：V/H/TM 预测接入决策，体积中位 1.3055→1.3035（−0.15%），耗时 0.38×→0.45×（+20%），按「小于 5% 不做」的纪律回退决策，四模式内核保留在 `Vp8Prediction` 供阶段 3 RD 复用。期间修复一个上下文缺陷：I16 宏块之后的 B 模式上下文必须按 yMode 映射（0→0、1→2、2→3、3→1），先前无条件填 0，H/V/TM 模式下会让下一个宏块的概率行错位、重建严重偏移。新增 `Vp8RangeCoderTests` 对拍 KfYMode 与 BMode 树的全部叶值。

W4-2 的 skip 标志实测后回退：启用 `mb_no_skip_coeff=1` 并让 I16 宏块预判全零，体积中位 1.3055→1.3091（+0.3%），最差 4.447→4.461。原因是 skip 要求整宏块（Y2 + 16 Y + 8 UV）系数全零，而色度 DC 预测的残差在六语料上普遍非零，skip 命中率低；每个宏块多出的 skip 位成本超过省下的 EOB token。按「小于 5% 不做」回退。若后续引入宏块级量化器自适应（segmentation）让色度残差更常为零，可重测。

熵编码概率自适应的假设也不成立（2026-12-05 核实）：VP8 的系数概率更新发生在帧末（`update_coeff_probs`，受 `refresh_entropy_probs` 控制），单帧 keyframe 内所有宏块使用默认概率表；本库解码器每帧复制 `DefaultCoeffProbs`，不做帧内更新。编码器固定表是正确的，这条线没有单帧收益。

三条候选（I16 四模式、skip、熵自适应）排除后，体积缺口的剩余手段收敛到阶段 3 的 RD 与 trellis 量化，以及待法务确认的 segmentation。阶段 2 的滤波只承担质量目标。

### 2.3 RD 与 ALPH 后复测（W3-1/W3-2/W0-3，2026-12-05）

三项落地：宏块级 RD、色度三模式联合 RD、B_PRED 前三候选 RD，以及 W0-3 裁决为「实现 ALPH」后的透明通道。

1. **宏块级 RD**：决策从 SAD 升级为 `J = SSD + lambda * rate`。I16 四模式各算完整代价（预测→变换→量化→位成本→重建→SSD），B_PRED 逐块缓存量化系数与重建，两条路径按 J 取小。位成本由 `Vp8RateModel` 的 `-log2(p)` 表给出（Q8 定点，概率取默认表，单帧内不变）。lambda 取 AC 量化步长平方的 1/4。
2. **色度三模式联合 RD**：色度从硬编码 DC 升级为 DC/V/H 三模式；VP8 每宏块只有一个 uv_mode，U/V 联合取总代价最小。这一条是 Gradient 从 3.94 降到 1.29 的决定因素——行重复内容的色度残差在 DC 预测下是整段垂直斜坡，V 模式把它退化为常数，每块只剩一个 DC token。
3. **B_PRED 前三候选 RD**：逐块先用 SAD 取前三候选模式，再按 J 精选。只按 SAD 会让「预测更准但系数更贵」的方向模式在周期纹理上胜出。

| 指标 | B_PRED 后 | RD 后 | RD + ALPH 后 | 判据 |
|---|---:|---:|---:|---:|
| q75 体积中位 | 1.3055 | 1.0948 | 1.2146 | ≤1.30 |
| 最差语料 | Gradient 4.4473 | TextLike 1.4876 | UiLow 2.4926 | ≤1.40 |
| PSNR 最差 | −5.0064 dB | −5.0064 dB | −2.4374 dB | ≤0.5 dB |
| 耗时最大 | 0.38× | 1.09× | 1.15× | ≤3.0× |

按语料中位（RD 后、ALPH 前）：Gradient 2.40→1.26、MixedPanels 1.31、PhotoLike 1.00、TextLike 1.41、UiLow 1.03、WhiteNoise 0.52。

ALPH 的归因结论推翻了 2.2 的「固定损失」假设：WhiteNoise 与 UiLow 的语料 alpha 是随机值，本库此前忽略 alpha、解码输出 255，PSNR 差全部来自透明通道。RGB 三通道两侧 PSNR 差 ≤0.3 dB，换算 RGB-only 约 0.1 dB。实现 ALPH 后带透明语料的 PSNR 反超参考 0.1 至 0.16 dB，alpha 逐像素一致。容器细节：多 chunk 容器里 VP8 chunk 的数据长度向上取偶——帧数据按内部 frame tag 读，尾部多出的 0 被忽略，而对照解码器按 chunk size 推进、不跳过最后一个 chunk 的尾部 padding。

剩余两项缺口：

- **UiLow 2.4926**。alpha 走 VP8L 调色板路径（≤256 色不应用预测变换），常量段只压到 0.81 bit/像素，与理想值差约 3 倍；同时亮度本身已有 1.48 倍缺口——内容是大面积平坦背景加每 2 行一个 128 像素随机条，随机 4×4 块的非零系数比参考多一倍。两项合并才能把该语料压到 1.40 以内。
- **TextLike 64×64 的 PSNR −2.4374 dB**。alpha 缺口消除后的剩余项：小图的高频条纹在 4:2:0 下损失更大，参考在同一 q 下保留了更多亮度细节。

### 2.4 未达标项的三条证伪（2026-12-05）

**lambda 标定证伪。** 从 `acStep^2/16384` 到 `acStep^2/4`（4096 倍范围）逐档跑 54 组：体积中位 1.2150 与 1.2146、PSNR 最差 −2.434 与 −2.437，全部落在噪声内。决策是角点解——I16 与 B_PRED 的重建质量相差不足 0.1%，rate 项无论系数取多大都主导排序，lambda 没有调参空间。

**alpha 编码已到信息论下限。** UiLow 512 的 alpha 是 32768 个随机像素（每 4096 字节一段 512 字节，共 256 段 × 128 像素，占 12.5%），编码 33930 字节对 32768 的下限只差 3.5%。常量段由距离 1 行程与跨行匹配压到几百字节，`LastStats` 实测 32668 字面量 + 2 行程 + 255 跨行匹配。全随机形态实测 8.015 bit/像素，调色板路径工作在最优。此前按「64 段」估算的 3 倍空间不成立。

**alpha 占比取舍证伪。** 对照编码器对 UiLow 的 alpha 决策随尺寸变化：17×13（58% 非不透明）与 64×64（12.5%）写 ALPH，128×96、256×256、512×512（均约 12.5%）不写。没有可用阈值复制这一行为。按占比丢弃透明会把 UiLow 64×64 的 PSNR 差从 −0.01 拉到 −4.85 dB，违反 ADR-026 第 80 行「不允许用体积换 PSNR 越线」，因此保留「有透明像素即编码」。

**两项缺口的真实性质**：UiLow 512 的 2.4926 是在为参考丢弃的 12.4% 透明像素付 33930 字节，同时它的 PSNR 比参考高 4.8 dB；扣掉 alpha 后亮度侧的差距是 1.48 倍（49666 对 33532）。TextLike 的 1.4876 与 −2.4374 dB 是纯编码效率差距。两者都需要 segmentation 或 per-MB 量化器（C-07 待法务书面结论），trellis 量化的 2–5% 不改变达标状态，且当前决策已偏向 rate、trellis 会进一步压低 PSNR。

## 3. 技术方案

### 3.1 总体数据流

```
输入 RGBA8
  → 色彩转换（已有，BT.601 limited range）
  → 宏块遍历
      → 模式决策（I16 四模式 / B_PRED 十模式，阶段 1 用 SAD，阶段 3 升级 RD）
      → 预测（复用解码器预测数学）
      → 残差变换 + 量化（阶段 3 加 trellis）
      → 反量化 + 逆变换重建（已有）
      → 重建帧（阶段 2 加环路滤波）
  → 熵编码（已有，阶段 1 扩展 B_PRED 宏块无 Y2 的路径）
```

### 3.2 阶段 1：B_PRED 与模式决策

要做的事：

1. 把 4×4 预测从 `Vp8Decoder` 的实例方法抽成可被编码器调用的形态。首选做法是抽成 `internal static` 的纯函数（输入上/左/左上边界像素与模式，输出 4×4 块），解码器与编码器共用。若抽取影响解码热路径性能，退化为编码侧独立实现并在文件头登记 kernel。2026-12-05 核实 `Predict4` 十模式齐全（case 0 至 8 加 default 的 B_HU），抽取不涉及补算法。
2. 编码器为每个 4×4 块在十种模式中选一个。阶段 1 用 SAD（预测块与源块的绝对差和）加少量码率惩罚，不做完整 RD。
3. 扩展系数编码：B_PRED 宏块没有 Y2 块，16 个 4×4 块各自编系数。这是与 I16 路径的关键分支，需要与解码器的 `BModePred` 分支严格对偶。
4. 宏块级选择：对每个宏块分别计算 I16 最佳模式与 B_PRED 的 SAD 合计，取较小者。

文件：`Vp8Encoder.cs`、`Vp8Encoder.Kernels.cs`、可能新增 `Vp8Encoder.Intra.cs`。预测内核抽取涉及 `Vp8Decoder.Predict.cs`。

验收：

1. 往返测试通过，产物可被对照解码器读回。
2. PhotoLike/UiLowEntropy 两语料 q75 体积比从 1.47 至 2.02 降到 1.30 至 1.38（阶段目标，不作为公开判据）；六语料基线在 W0-2 测出后按实测值重设阶段目标。
3. PSNR 差 ≤0.5 dB。
4. 耗时比不超过 3.0。
5. 确定性测试通过。

风险：B_PRED 的 4×4 预测依赖重建后的邻居像素，编码器必须严格按解码顺序重建，否则出现漂移。用一个「编码器重建帧 == 解码器输出」的逐像素断言测试锁定。

### 3.3 阶段 2：环路滤波

前置重构：`Vp8LoopFilter` 目前是解码器私有方法，编码侧无法调用。先把滤波数学抽成 `internal static` 纯函数，输入平面、stride、边界位置、`interior/edge/hevThreshold` 参数，输出滤波后平面。解码器的 `LoopFilterFrame` 改为调用该内核，行为必须逐像素不变（`Vp8Decoder.Frame.cs:157` 已调用，抽取后由既有解码测试与外部语料锁定）。

编码侧要做的事：

1. 滤波参数决策：阶段 2 用固定映射（由 q 推导 level 与 sharpness），阶段 4 再调。
2. 模式自适应：宏块边界与子块边界的区分、`skipInner` 条件，与解码器一致。
3. **滤波时机与体积的关系（2026-12-05 纠正）**：VP8 的环路滤波是整帧重建后的后处理（RFC 6386 第 15 节），不参与预测。编码器的模式决策与重建必须使用**未滤波**帧，否则与解码器漂移；滤波只作用于输出帧。单帧 keyframe 没有后续帧作参考，因此阶段 2 **不产生体积收益**，目标是降低块效应、提升 PSNR 与视觉质量。原先「体积再降 3 至 8%」的假设作废，体积缺口留给阶段 3 的 RD 与熵编码自适应。

文件：`Vp8LoopFilter.cs`、`Vp8Encoder.cs`。

验收：

1. 解码器回归：抽取前后的解码像素逐字节一致（用外部语料与既有测试锁定）。
2. 编码产物经本库解码后 PSNR 提升或持平，体积比不劣化（体积收益不在本阶段）。
3. 对照解码器读回通过。

风险：滤波参数与解码侧不一致会造成参考帧漂移。用「编码器滤波后帧 == 解码器滤波后帧」断言锁定。

### 3.4 阶段 3：RD 优化

要做的事：

1. 代价函数 `J = SSD + lambda * rate`，lambda 由 q 推导，具体形式在实现时用实验拟合，登记到 kernel 文件头。
2. 宏块模式选择从 SAD 升级为 RD：I16 四模式与 B_PRED 的候选模式都算 J，取最小。
3. 系数 trellis 量化：对每个系数在相邻量化电平间做动态规划，权衡失真与码率。
4. 色度模式按同样代价函数选择。

文件：`Vp8Encoder.cs` 或新增 `Vp8Encoder.Rd.cs`。

验收：

1. 六语料 q75 体积比中位进入 1.15 至 1.30。
2. PSNR 差 ≤0.5 dB，优先保证不劣化。
3. 耗时比不超过 3.0；若超，先降搜索范围（模式预筛）再考虑放弃 trellis。
4. 确定性不变。

风险：RD 调参是本里程碑的最大不确定项。lambda 与量化器的匹配需要多轮实测，不能用单语料结论。

### 3.5 阶段 4：分段与调参

要做的事：

1. 分段量化：按宏块方差或活动度分 1 至 4 段，每段一个量化器索引。默认 1 段（关闭）。
2. skip 标志：无系数的宏块置 `mb_skip_coeff`，熵编码跳过。
3. 多语料、多质量档调参：固定一组默认参数，覆盖 q50、q75、q90。
4. alpha 策略落地：W0-3 裁决支持（VP8X + ALPH）或显式限制（忽略 alpha、输出不透明，选项与 README 写明）。未裁决前不公开。
5. 达标判定：按第 1 节判据全量测量，产出报告。

文件：`Vp8Encoder.cs`、选项结构。

验收：第 1 节五条判据全部满足。未满足时按第 7 节处置，不放松判据。

风险：分段可能触 C-07 专利边界（第 5 节）。未获确认前只做 1 段路径。

## 4. API 设计草案（internal 期间定稿）

公开时字段不再变。实现期间在 `WebpLossyEncodeOptions` 上按此定稿，字段只增不改。

| 字段 | 类型 | 默认 | 语义 |
|---|---|---|---|
| `Quality` | `int` | 75 | 0 至 100，映射到基础量化器 |
| `Method` | `WebpLossyMethod` | `Balanced` | `Fastest` / `Fast` / `Balanced` / `Best`，映射到模式搜索范围与 RD 开关 |
| `Segments` | `int` | 1 | 1 至 4，1 表示关闭分段 |
| `FilterStrength` | `int` | 由 Quality 推导 | 0 至 100，0 表示关闭环路滤波 |

规则：

1. 四个字段的范围在 `init` 校验，越界抛 `ArgumentOutOfRangeException`，与 ADR-025 的编码选项规则一致。
2. 不加入与无损相关的字段。
3. 公开时 `TryEncodeWebpLossy` 与选项结构同时进 `PublicAPI.Unshipped.txt`，下个次版本转 `Shipped`。
4. `EncodeCapability.Lossy` 在达标后重新置到 Webp 行，并重新生成 `docs/capability-matrix.md`。
5. alpha 行为由 W0-3 裁决：支持则新增明确字段并在判据内验证；不支持则在选项注释与 README 写明「忽略 alpha，输出不透明」，不允许静默丢透明。

## 5. 合规与法务前置

| 项 | 要求 |
|---|---|
| 净室 | 只读 RFC 6386（VP8 Data Format and Decoding Guide）、WebP 容器规范与公开论文。不打开任何参考实现源码、头文件、反编译输出 |
| 对照使用 | 对照编码器只作黑盒：调用公开 API、比较产物字节数、PSNR、耗时。禁止用调试器观察其内部调用栈 |
| segmentation | 实现前完成法务确认（C-07 与 compliance 第 5 节）。C-07 排除「按图像内容生成量化表」，分段量化与 per-MB 量化器是否落入该定义需书面结论。未确认前只做 1 段路径，`Segments` 字段仍可保留但只接受 1 |
| alpha | W0-3 裁决支持（VP8X + ALPH）或显式限制。不支持时选项与 README 必须写明忽略 alpha，不允许静默丢透明 |
| 环路滤波 | RFC 6386 第 15 节为公开规范，无专利障碍记录。实现时保留规范章节引用，不写对照实现名称 |
| 命名 | 注释只引规范章节，不写「某库的做法」 |

## 6. 任务清单

| ID | 任务 | 文件 | 依赖 | 验收 |
|---|---|---|---|---|
| W0-1 | ADR-026 立项（判据、语料口径、出口） | `docs/decisions/ADR-026-webp-lossy-product.md` | 无 | 已完成（2026-12-05 接受） |
| W0-2 | 基线复测：PhotoLike/UiLowEntropy 复现 ADR-015 的 1.47 至 2.02；六语料 q75 首次基线 | `WebpLossyParityTests` | W0-1 | 测试矩阵扩到六语料五尺寸；两语料复现与六语料首测分别记录，数据入库 |
| W0-3 | 法务清单：segmentation、per-MB 量化器、滤波参数、alpha 策略 | `docs/compliance.md` 增补或独立记录 | 无 | 书面结论 |
| W0-4 | 选项结构定稿（internal） | `EncodeOptions.cs` | W0-1 | 字段与第 4 节一致，init 校验 |
| W0-5 | 公开面回收：两入口改 internal、删 Shipped 行、加 IVT、清 Webp 能力位、README 删宣传段、重新生成能力矩阵 | `ImageCodec.Encode.cs`、`EncodeOptions.cs`、`ImgCs.csproj`、两份 `PublicAPI.Shipped.txt`、`CodecCapabilityTable.cs`、`README.md` | W0-1 | Release 0 警告（RS0017 抓漏删）；`grep TryEncodeWebpLossy src/` 只剩 internal；`capability-matrix --check` 通过；全量测试绿 |
| W0-6 | 载体同步：requirements 2.5 与 FR-E-02、perf-thresholds 第 3 节与 WebP-lossy 行、format-scope 矩阵与排除项、ADR-015 后续节 | 四份文档 | W0-1 | 旧「首版不做」与新判据在相关章节一致；历史记录与 ADR 原文不改写 |
| W0-7 | 固定损失归因：分离 RGB→YUV 转换、4:2:0 下采样、解码上采样的误差贡献（WhiteNoise/UiLow 小图 q100 仍 −4.7 dB） | 探针 + `Vp8Encoder.cs` | W0-2 | 归因报告；修复后六语料 PSNR 差 ≤0.5 dB 或登记结构上限 |
| W1-1 | 4×4 预测内核抽成共享静态函数 | `Vp8Decoder.Predict.cs` | W0-4 | 解码像素逐字节不变 |
| W1-2 | B_PRED 模式选择（SAD） | `Vp8Encoder.cs` | W1-1 | 往返与对照解码绿 |
| W1-3 | B_PRED 系数编码路径（无 Y2） | `Vp8Encoder.Kernels.cs` | W1-2 | 产物可解码，PSNR 达标 |
| W1-4 | 编码器重建帧与解码器输出逐像素断言 | 新测试 | W1-2 | 断言通过 |
| W1-5 | 阶段 1 测量 | 测试与报告 | W1-3 | 两语料体积进入 1.30 至 1.38 |
| W2-1 | 滤波数学抽成共享静态内核 | `Vp8LoopFilter.cs` | W1-5 | 解码像素逐字节不变 |
| W2-2 | 编码环内滤波接入 | `Vp8Encoder.cs` | W2-1 | 重建帧一致断言通过 |
| W2-3 | 滤波参数固定映射 | `Vp8Encoder.cs` | W2-2 | PSNR 提升或持平，体积不劣化 |
| W2-4 | 阶段 2 测量 | 测试与报告 | W2-3 | 滤波开启后产物可解码、PSNR 提升、体积不劣化（本阶段不承担体积收益） |
| W3-1 | lambda 模型与代价函数 | 新 `Vp8Encoder.Rd.cs` | W2-4 | 单元测试锁定代价计算 |
| W3-2 | 宏块模式 RD 选择 | 同上 | W3-1 | 六语料体积中位进入 1.15 至 1.30 |
| W3-3 | 系数 trellis 量化 | 同上 | W3-2 | PSNR 不劣化，体积再降 |
| W3-4 | 阶段 3 测量 | 测试与报告 | W3-3 | 判据全绿 |
| W4-1 | 分段量化（待法务） | `Vp8Encoder.cs` | W0-3、W3-4 | 1 段路径行为不变，多段可选 |
| W4-2 | skip 标志 | `Vp8Encoder.cs` | W3-4 | 产物可解码，体积下降 |
| W4-3 | 多语料多质量档调参 | 参数表 | W4-2 | 三档质量稳定 |
| W4-4 | 达标判定与公开裁决 | 报告 + ADR-026 更新 | W4-3 | 第 1 节五条全过才公开；公开动作含恢复 Shipped 行、能力位、README 段与能力矩阵 |
| W4-5 | alpha 策略落地 | `WebpCodec.cs`、选项结构 | W0-3 | 支持或显式限制均须有测试锁定 |

## 7. 出口与失败处置

| 情形 | 处置 |
|---|---|
| 阶段 4 体积中位数 >1.30 | 维持 internal，登记未达标原因与剩余差距，不放松判据。可继续调参，但不公开 |
| Gradient 阶段 4 后体积 >1.40 | 该语料基线 13.59×，是数量级缺口；按未达标维持 internal，登记为结构上限候选 |
| PSNR 差 > 0.5 dB | 优先修质量，不允许用体积换 PSNR 越线 |
| 耗时 >3.0 | 降搜索范围（SAD 预筛、模式子集），仍超则登记结构上限 |
| 法务未过 | 只做 1 段路径，`Segments` 只接受 1；达标后公开时在选项注释写明 |
| 中途发现与主审计冲突 | 以主审计的 API 冻结规则优先，本文档的 API 草案服从 ADR-026 |

## 8. 与主审计的关系

`docs/api-architecture-audit-2026-12-05.md` 第 7 节的 WebP 有损处置，在本里程碑启动后改为：**internal 开发，达标后公开**。审计第 7 节「PublicAPI 不动」的表述与现状（两入口已 public）组合起来无法实现「达标后一次性公开」，因此 W0-5 先回收公开面，W0-6 同步审计文档的措辞。其余三项裁决（Imaging bpp、选项校验统一、上界 0 语义）与 T0 正确性修复不受本里程碑影响，可并行。

冻结时点：主审计的 API 冻结不等待本里程碑。达标后按第 4 节一次性公开，属纯增量。

## 9. 参考

| 资料 | 用途 |
|---|---|
| `docs/decisions/ADR-015-webp-lossy-encode.md` | spike 范围、三条判据实测、编码器与解码器对偶要点 |
| `docs/decisions/ADR-026-webp-lossy-product.md` | 本里程碑的立项、判据单列口径、六语料与尺寸矩阵、出口 |
| RFC 6386（VP8 Data Format and Decoding Guide），第 15 节环路滤波 | 滤波参数与边界条件，源码注释已引用该节 |
| `docs/compliance.md` 第 1、3、4、5 节 | 净室边界、禁开清单、黑盒对照边界、专利排除 |
| `docs/api-architecture-audit-2026-12-05.md` | 公开面冻结规则、T2-1 的原始处置 |
| `tests/ImgCs.Tests/Codecs/Webp/WebpLossyParityTests.cs` | 对照测量框架，当前体积回归防线 2.5 倍，达标后收紧到 1.30 与 1.40 |
