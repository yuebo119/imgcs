# ADR-015：WebP 有损编码（M10-S1 可行性 spike 结论）

- 状态：已接受（2026-12-02，用户指令「T-M6-E1 WebP 有损编码评估」按 spike 落地验证）
- 决策人：项目负责人
- 关联：D-07（首版不做）、D-13（新立里程碑评估）、ADR-011（统一 API）、ADR-005（数值确定性）、`bench/reports/webp-lossy-encode-eval-2026-12-01.md`
- 说明：本次实现最小 key-frame VP8 编码器以验证三条 spike 判据，不代表产品级有损编码已交付。

## 背景

T-M6-E1 评估报告结论为「先做 2 至 3 周可行性 spike（I16-only、q85、体积 ≤1.30×、PSNR 差 ≤1.0 dB、耗时 ≤3×），通过后再开完整里程碑；未通过维持 D-07」。本 ADR 记录该 spike 的实现范围与三条判据的实测结果。

## 决策

### 1. 实现范围（最小关键帧编码器）

- 全部宏块 I16（16×16 DC 预测）亮度；色度 8×8 DC 预测。
- 单一 token 分区（1 个）；单一基础量化器；无分段、无 skip 标志、不写环路滤波。
- 每宏块编码后立即用**解码侧同一条**反量化与逆变换重建回平面，后续宏块预测基于重建像素，与 `Vp8Decoder` 严格对偶。
- 色度 4:2:0，编码端 2×2 平均下采样、BT.601 limited range（Y ∈ [16,235]）。
- 公开 API：`ImageCodec.TryEncodeWebpLossy(...)` + `WebpLossyEncodeOptions { Quality }`；输出 RIFF/WEBP 容器的 `VP8 ` 块。

### 2. 明确不做（相对完整编码器）

- 不做 B_PRED、不做 4×4 亮度子块模式、不做 SPLITMV/帧间、不做分段量化、不做环路滤波、不做 RD 率失真优化、不做多 token 分区。
- 这些是体积效率差距的主因，留待完整里程碑（若启动）。

### 3. 三条判据实测（PhotoLike / UiLowEntropy，q75，同语料同参数）

| 语料 | 尺寸 | PSNR（ours / ref） | 体积比 | 耗时比 |
|---|---|---|---|---|
| PhotoLike | 64×64 | 26.45 / 26.60 dB（Δ −0.15） | 1.89× | 0.11× |
| PhotoLike | 128×96 | 26.38 / 26.55 dB（Δ −0.18） | 2.02× | 0.11× |
| UiLowEntropy | 128×96 | 17.99 / 18.08 dB（Δ −0.09） | 1.47× | 0.11× |

- **PSNR 差 ≤1.0 dB：达**（实测 −0.09 至 −0.18 dB）。
- **耗时 ≤3×：达**（实测约 0.11×，比对照快约 9 倍，因无 RD 搜索与环路滤波）。
- **体积 ≤1.30×：未达**（实测 1.47 至 2.02×）。

### 4. 结论

质量与速度两条达标、体积一条未达标（1.47–2.02× > 1.30×）。按 T-M6-E1 的约定，未达体积判据即维持 D-07「首版不做」；本次产物作为 M10-S1 spike 保留并纳入回归测试（防止对偶性回退），但**不宣称产品级 WebP 有损编码已交付**。若后续要闭合体积差距，需实现 B_PRED、环路滤波与 RD 优化，属完整里程碑（XL 规模），另立任务。

### 5. 正确性验证

- 范围编码器与 `Vp8BoolDecoder` 逐位对偶（写 32 个零位 + 4 字节尾部刷出）。
- 正向 DCT 采用解码器 IDCT 矩阵 Mᵀ 的两趟变换后除 2（M·Mᵀ=4I），二维 DC 增益 8，与逆变换 1/8 配对；正向 WHT 两趟无位移蝶形后除 2（DC 增益 8u），与逆 WHT 配对。
- 测试覆盖：往返（多尺寸含非 16 倍数）、确定性、质量阶梯体积单调、缓冲不足回填、非法 stride、`WebpLossyParityTests` 与对照编码器 PSNR/体积/耗时对比。

### 6. 编码器与解码器的对偶要点（供维护）

- 系数概率 plane 索引：解码器 0=Y(有 Y2)、1=Y2、2=色度、3=Y(无 Y2/B_PRED)；本编码器用 1（Y2）、0（Y 有 Y2）、2（色度）。
- 宏块上下文：Y2 用 leftY2+aboveY2、Y 用 left+above、色度用 left+above，均按 (plane, band=CoeffBands[position], context) 定位概率行。
- token 树写出：根节点 index=0，须先处理根再下降；EOB 分支在 previousWasZero 时从树索引 2 起不可达。

### 7. 后续（2026-12-05）

本 ADR 的 D-07 结论被 ADR-026 取代：WebP 有损编码立项为 M16 里程碑（B_PRED、环路滤波、RD、分段），编码器在 internal 开发，五条判据全过才公开。spike 继续作为回归资产保留。本 ADR 第 4 节的「维持 D-07」保留为 2026-12-02 时的历史裁决，不改写。

公开面处置（ADR-026 W0-5 已执行）：`TryEncodeWebpLossy` 与 `WebpLossyEncodeOptions` 已回收为 internal，两份 `PublicAPI.Shipped.txt` 的对应行已删除，Webp 的 `EncodeCapability.Lossy` 位已清除，README 宣传段已移除。bench 与 tests 靠 `InternalsVisibleTo` 复用内部编码器。

**2026-12-06 修订**：ADR-026 发布裁决提前公开，两个入口已恢复 public 并进 `PublicAPI.Unshipped.txt`，Lossy 能力位已恢复。体积最差 1.489 与 PSNR −3.009 未达判据，登记为已知差距。

**2026-12-07 修订**：ADR-026 阶段 2-4 补齐后（环路滤波、系数概率更新、质量映射），q75 主判据全部通过：体积中位 1.118、最差 1.354、PSNR 最差 −0.457 dB、耗时 2.37×。spike 结论保留为历史，最终状态见 ADR-026 末节。
