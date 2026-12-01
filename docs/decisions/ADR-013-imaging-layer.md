# ADR-013：图像处理层（ImgCs.Imaging）

- 状态：已接受（2026-12-01，随「处理层 + 低成本格式扩展 + 能力补齐」方案审批）
- 决策人：项目负责人（2026-12-01 方案审批）
- 关联：ADR-001（分层）、ADR-003（内存）、ADR-005（数值确定性）、ADR-011（统一 API）、`requirements.md` §2.6

## 背景

编解码 9 格式已完成，但几何处理层在全库为零实现（`grep resize/scale/crop/rotate/lanczos` 只命中调色板最近色与量化表缩放等假阳性）。真实消费方的图片管线需求集中在任意宽缩放、裁剪与缩略图，而不是更多格式。处理层不改动任何编解码热路径，也不触 DG-05 决策门。

## 决策

### 1. 独立上层程序集

- 新建 `src/ImgCs.Imaging/`，引用 `ImgCs.Core` 与 `ImgCs.Abstractions`；Core 增加 `InternalsVisibleTo("ImgCs.Imaging")` 以复用 `BufferPool`。
- 依赖方向：`ImgCs.Imaging` 是上层可选模块，Core 与 Codecs 不得反向引用；架构测试新增两条断言。
- 不并入 `ImgCs` 门面，编解码用户不必被迫引入处理层。

### 2. 像素契约

- 输入输出统一 RGBA8、行主序、`stride >= width*4`、末行只需 `width*4`，与解码/编码契约一致。
- 所有操作写调用方缓冲；可恢复失败返回 `false` 并写 `ProcessingError`。

### 3. 重采样

- 采样器：Nearest、Bilinear、Lanczos3；默认 Lanczos3。
- 分离式两趟（水平到中间行集合，再垂直到目标）；下采样时核半径随缩放比扩展（抗锯齿）。
- 权重 Q16 定点，像素累加全整数；Lanczos3 的负瓣权重保留，不做非负钳制。
- 权重用双精度推导后量化到 Q16，权重表按 (源尺寸, 目标尺寸, 采样器) 缓存，上限 64 项、加锁线程安全。同平台同输入逐字节确定；跨平台权重推导列入 NFR-06 的「部分验证」口径（与 ARM64 现状一致）。
- alpha 按通道独立重采样，不预乘；透明边缘彩边列为已知限制，预乘留作后续选项。

### 4. 操作集合

`Resize`、`Crop`、`Pad`（背景色可选，默认透明）、`Transform`（90/180/270 旋转 + 水平/垂直翻转）、`Thumbnail`（等比缩略且不放大小图）、`ResizeToMode`（Fit/Fill/Crop/Pad/Stretch）。

### 5. 内存与上限

- 两趟中间缓冲走 `BufferPool`；尺寸上限与解码一致（1 亿像素），超出返回 `DimensionTooLarge`。
- 不做零分配承诺；稳态分配由权重表缓存与池回收控制，测试设 16 KB/次门禁。

## 后果与风险

- 无外部重采样 oracle：测试用双精度参考实现 + 不变量（常量图、1:1 恒等、整倍 Nearest、权重归一、旋转映射）验证，目标 PSNR ≥45 dB、最大误差 ≤2 LSB。
- 处理层不设紧性能阈值：基准探针只作观察，不进 `perf-thresholds.md` 判定。
- 不实现滤镜（无消费方）、动画、EXIF 方向与解码布局（DG-05 门后）。

## 验证

- `dotnet test --filter Category=imaging` 全绿。
- AOT 探针包含 Imaging 用例且 0 裁剪警告。
- `bash tools/verify.sh --format imaging` 的构建、测试、AOT、门禁全绿。
