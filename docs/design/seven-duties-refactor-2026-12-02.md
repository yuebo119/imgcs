# 七职责重构方案（2026-12-02）

> 对应 ADR-022 乙组第 2 项的实施细化。三条建议来自架构评价：codec 内部统一职责、Imaging 层重划、测试按能力重组。
> 目标形态定义见 `docs/architecture-v3.md` 第 4.4 与 4.5 节。

## 0. 关键前提：同程序集内拆文件不影响性能

此前的风险判断有一处错误归因，先纠正。

| 事实 | 来源 |
|---|---|
| BL-42 的倒退来自跨程序集移动类型（Core 到 Jpeg），不是拆文件 | `architecture.md` 2.1、`perf-falsified-index.json` BL-42 |
| JIT 编译单元是程序集，不是源文件。同程序集内把类型从一个文件挪到另一个文件，编译产物与 JIT 看到的元数据完全相同 | [事实] C# 编译模型 |

由此得到三条可执行原则：

1. **纯文件拆分零性能风险**：类型与方法体不变，只是分布到不同文件。
2. **partial 分片零性能风险**：同一类型按职责分片到多个文件，类型不变。
3. **拆分类型才有风险**：把一个类改写成多个类，改变字段归属与方法数量。本方案不做这类拆分，除非天然类型边界已经存在。

`ab-verify` 因此只对"拆分类型"的项执行。纯文件与 partial 拆分用全量测试加产物对拍验证。

## 1. 拆分原则

| 序 | 原则 | 说明 |
|---|---|---|
| 1 | 只挪不改 | 拆分过程中方法体逐字不动。行数变化只来自 using 与类型头 |
| 2 | 类型边界优先 | 一个文件里有多个顶层类型时，按类型分文件（零风险且收益明确） |
| 3 | partial 分片其次 | 单个大类超过 800 行时，按职责区域拆 partial 文件（零风险） |
| 4 | 不新建抽象 | 拆分为可读性服务，不引入新接口、新参数、新间接层 |
| 5 | 每项独立提交 | 一个格式一个提交，失败可单独回退 |

## 2. 执行结果（2026-12-02）

状态：`DONE` 已完成并验证，`PARTIAL` 部分完成，`TODO` 未执行（附原因与执行方法）。

### 2.1 测试目录按能力重组

| 编号 | 任务 | 结果 | 状态 |
|---|---|---|---|
| R-01 | 建立能力域目录 | 建 `Codecs/`、`Capability/`、`Conformance/`、`Robustness/`、`Imaging/`、`Api/`、`Core/` | DONE |
| R-02 | 迁移格式测试 | 9 个格式子目录，共 40 个文件 | DONE |
| R-03 | 迁移能力测试 | 9 个文件进 `Capability/` | DONE |
| R-04 | 迁移一致性与鲁棒性测试 | 9 + 4 个文件 | DONE |
| R-05 | 迁移图像处理测试 | 10 个文件进 `Imaging/` | DONE |
| R-06 | 删除空里程碑目录 | M3 至 M9 与 Jpeg/Png 目录全部删除；5 个子命名空间统一为 `ImgCs.Tests` | DONE |

验收：856 项测试数量不变，断言未改。

### 2.2 Imaging 层重划

| 编号 | 任务 | 结果 | 状态 |
|---|---|---|---|
| I-01 | 拆 `ImageOps.cs` | 1087 行拆为 5 个 partial：几何 398、逐像素滤镜 331、卷积合成 222、变换量化 99、共享校验 68 | DONE |
| I-02 | 拆 `Filters.cs` | 634 行拆为 3 个 partial：RGBA8 快路径 267、通用布局 326、数值辅助 53 | DONE |
| I-03 | 复核门禁 | file-size 与 naming 基线重生成，两门禁通过 | DONE |

### 2.3 JPEG 七职责

| 编号 | 任务 | 结果 | 状态 |
|---|---|---|---|
| J-01 | 拆入口类型 | `JpegCodec` 移入 `JpegCodec.cs`（92 行） | DONE |
| J-02 | 拆辅助类型 | `ZigZag` 移入 `ZigZag.cs`（30 行），`ComponentPlane` 移入 `ComponentPlane.cs`（47 行） | DONE |
| J-03 | 拆熵写类型 | `JpegBitWriter` 与 `HuffmanEncodeTable` 移入 `JpegBitWriter.cs`（169 行） | DONE |
| J-04 | progressive 分片 | `JpegProgressiveDecoder` 拆为 5 个 partial：主流程 261、首扫 291、精修 302、回退 230、重建 104 | DONE |
| J-05 | 采样内核拆分 | `Kernels/Upsample.cs` 630 行按类型边界拆为 `Upsample.cs` 223、`ColorConvert.cs` 260、`ColorConvert.Legacy.cs` 166 | DONE |

`JpegDecoder.cs` 684 降至 526，`JpegEncoder.cs` 862 降至 698。

### 2.4 WebP 七职责

| 编号 | 任务 | 结果 | 状态 |
|---|---|---|---|
| W-01 | 拆 VP8 布尔解码 | `Vp8BoolDecoder` 移入 `Vp8/Vp8BoolDecoder.cs`（178 行）；`Vp8Decoder.cs` 2117 降至 1936 | DONE |
| W-02 | VP8 主类分片 | 部分完成：诊断字段与开关已拆入 `Vp8Decoder.Diagnostics.cs`，1936 降至 1814。主流程、宏块头、系数、变换、IDCT、输出六区合计约 1700 行未拆，需专用会话 | PARTIAL |
| W-03 | 拆 VP8L 辅助类型 | `Vp8lBitReader` 125 行与 `Vp8lHuffman` 196 行各自成文件；`Vp8lDecoder.cs` 1606 降至 1289 | DONE |
| W-04 | VP8L 解码分片 | 拆为 6 个 partial：主文件 392、熵段 377、逆预测 294、变换 115、ALPH 79、颜色索引 67 | DONE |
| W-05 | VP8L 编码分片 | 拆为 6 个 partial：主文件 247、主循环 398、预测 224、写出 155、码表 165、位写入 89 | DONE |

### 2.5 收尾

| 编号 | 任务 | 结果 | 状态 |
|---|---|---|---|
| F-01 | 基线重生成 | file-size 超限文件 23 降至 21；naming 保持 4 | DONE |
| F-02 | 全量验证 | `verify.sh` 十三步全绿 | DONE |
| F-03 | 文档同步 | 本文件与 `architecture-v3.md` 6.4 节 | DONE |

## 3. 未完成项的执行方法

W-02 剩余六个区域（主流程与宏块头、TryDecode、系数 token、变换、IDCT、输出）合计约 1700 行，都需要读取完整区域后才能搬运。执行方法：

1. 用 `grep -n "static "` 与文件内的注释分区确认边界。
2. 改类声明为 `partial`（已是），按区域逐段搬到新文件。
3. 每搬一个区域跑一次 `dotnet build`，保证工作树任何时刻可编译。
4. 全部搬完跑 `dotnet test` 与 WebP 有损解码的产物对拍。

风险仍为零：partial 分片不改变类型元数据。诊断字段分片已按此方法完成，可作范式。

## 4. 验收总则

| 项 | 判据 | 实测 |
|---|---|---|
| 测试数量 | 保持 856 | 856 |
| 产物一致性 | 无损逐字节、有损像素一致 | 856 项含往返与对拍 |
| 文件规模 | 拆分后单文件不超 500 行（JPEG/WebP 分片）或 400 行（其它） | 21 个超限文件均在基线内 |
| 性能 | 纯文件与 partial 拆分不跑 ab-verify | `verify.sh` bench 自检通过 |
| 回退 | 每项独立提交 | 5 个重构提交可单独 revert |

## 5. 不做的事

| 项 | 理由 |
|---|---|
| 把 `JpegProgressiveDecoder` 拆成多个类 | 改变字段归属与方法数量，属"拆分类型"，需 ab-verify 且 BL-42 同族风险。partial 分片已解决可读性 |
| 把 `GifCodec` 拆成六文件 | ADR-009 决策 4 曾裁决只改文档不重排；本轮不推翻，触发条件是 GIF 编码进入优化轮 |
| 把 `TiffDecoder` 拆为条带与平铺两个类 | 同属拆分类型；`TiffDecoder` 767 行未超 800 阈值 |
| 引入 `ICodecBackend` 接口 | ADR-009 已裁决，AOT 下无收益 |
| 测试断言内容变更 | 本方案只移动测试文件，不改断言 |
