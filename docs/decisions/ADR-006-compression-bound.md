# ADR-006：压缩封装策略与 inflate 结构下限

- 状态：已采纳（2026-11-18）
- 决策人：项目负责人
- 关联：`docs/requirements.md` NFR-08、`perf-thresholds.md` 的 PNG 与 TIFF-Deflate 行

## 背景

PNG 解码与 TIFF Deflate 解码的热点都在 inflate。NFR-08 限定只用 BCL，BCL 的 `ZLibStream` 由运行时自带的原生 zlib 实现支撑，流式 API 的边界检查与拷贝开销让段级优化空间接近零。这构成一个结构下限，但下限值取决于语料与封装形态，不能凭推理断言。

## 决策

1. 首版用 BCL `ZLibStream`，不自实现 inflate。
2. 在 `.ai/perf-ledger.md` 表 4 预登记 inflate 段为结构下限候选。
3. 自实现 inflate 的启动条件，三条同时成立才启动：
   - inflate 段在 PNG 或 TIFF-Deflate 解码中占比 ≥ 40%（采样归因）；
   - 端到端落后同批最快对照 > 8%；
   - 已排除同一批中其他段的改进空间。

## 理由

1. 自实现 inflate 是数千行工作量，且要重新验证正确性，不能凭「可能更快」启动。
2. BCL 底层已是原生 zlib 实现，算法差距不大，差距主要在封装开销，收益上限可估算。
3. 用占比与端到端双阈值约束，避免在小占比段上投入。

## 放弃的选项

| 选项 | 放弃理由 |
|---|---|
| 直接自实现 inflate | 未测量即投入，违反「可测量才可优化」 |
| 引用第三方压缩库 | 违反 NFR-08 无外部运行时依赖 |
| P/Invoke 调系统 zlib | 引入平台依赖，AOT 分发复杂 |
| 引用 System.IO.Hashing 做硬件 CRC | 2026-11-22 用户裁决：维持 NFR-08「除 BCL 外不引用第三方运行时包」。该包虽为微软官方（MIT、含 PCLMULQDQ 加速、AOT 兼容），仍属第三方运行时包。代价是 PNG 解码的 CRC 段维持表法 2.55 GB/s（真实解码中 10.30 ms，占该键 26%）；收益是零依赖定位不变 |

## 后果

- PNG 与 TIFF-Deflate 的吞吐上限被 BCL 封装锁定，阈值表这两行可能长期 `continue`。
- 三条启动条件全部命中时需另立 ADR 并重估工期。

## 检查方式

M2 起（首个含 inflate 的批次）每批基准记录 inflate 段占比；占比与端到端落后同时越线时触发复评。
