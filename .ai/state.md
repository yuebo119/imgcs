---
status: planning
phase: 立项——五份文档定稿，代码未开始。开工第一步是开局五件，不是业务代码（docs/performance-plan.md §4）。
updated: 2026-11-18
next: M0 开局五件：bench 骨架六件就位并自检四项；perf-thresholds 全格式行骨架（目标值待首批基线后裁决）；microform-checklist 按本项目裁剪；perf-falsified-index 骨架；试点选 JPEG 解码。
blocked: 无。
---

## 未决

1. WebP 有损编码是否实施（P3 可选，工作量接近 JPEG 编码器，需单独裁决）
2. 首批性能目标绝对值（等首批基线产出后填 `perf-thresholds.md`，不先用推测值）
3. TIFF 平铺（tiled）变体是否进首版（默认只做条带，平铺列入矩阵外显式拒绝）
