# 任务清单与执行计划

> 状态：v1.0（2026-11-18）。本文件把需求与方案文档中的承诺拆成可执行任务。
> 分工：本文件管「做什么、先后顺序、做完怎么验」；要做什么在 `docs/requirements.md`，能力边界在 `docs/format-scope.md`，分层与数据流在 `docs/architecture.md`，性能目标与路线在 `docs/performance-plan.md`，逐项验收线在 `perf-thresholds.md`，预算与门禁在 `perf-budgets.md`。

## 1. 使用规则

| 项 | 规则 |
|---|---|
| 编号 | `T-<里程碑>-<两位序号>`，编号一经分配不复用；取消的任务保留编号并标 dropped |
| 依赖 | 「依赖」列写前置任务编号；填「无」表示可立即开工 |
| 规模 | S：一次提交可完成；M：两到三次提交；L：须先拆成多个任务再开工，拆分建议写在任务行内 |
| 完成 | 「完成判据」与「验收命令」同时通过才可标 done；判据必须可机械验证，不接受主观描述 |
| 提交 | 提交信息带任务编号，如 `feat：JPEG 基线解码（T-M1-07）`；单次提交只做一件事 |
| 状态 | 任务表不设状态列，状态以 `.ai/state.md` 与 git 提交为准；dropped 任务在任务行内标注理由 |
| 收尾 | 任务完成后更新 `.ai/state.md`；里程碑完成后按 `AGENTS.md` 文档同步表核对 |

## 2. 里程碑总览

| 里程碑 | 主题 | 出口判据 | 依据 |
|---|---|---|---|
| M0 | 开工前置（性能五件 + 正确性三件） | bench 自检绿；对拍 oracle 两条路径可跑；corpus-gen 与 corpus-mutate 就位；阈值表对账完成；AOT 发布链路与对照可用性探针结论已登记；八件逐项闭环 | `docs/performance-plan.md` 第 4 节、`docs/requirements.md` 5.1、NFR-04 |
| M1 | JPEG 解码试点 | 落后同批最快对照 ≤15%；不可迁移结论 ≤2 条；ADR-JPEG-PROG 已立项 | `docs/performance-plan.md` 第 7、8 节 |
| M2 | PNG 编解码 | 落后 ≤8%；inflate 段占比登记；ADR-PNG-FILTER 已立项；`perf-budgets.md` 已转防回潮线 | `docs/performance-plan.md` 第 8 节、ADR-006 |
| M3 | P1 批（BMP、TGA、PBM、QOI） | 四格式阈值 stop；DoD 全过 | `docs/format-scope.md` 第 1 节 |
| M4 | P2 批（GIF、TIFF） | 两格式阈值 stop；ADR-GIF-QUANT 已立项 | `docs/format-scope.md` 第 1 节 |
| M5 | WebP 与收尾 | 除 WebP 有损编码（D-07 不做）外全部阈值 stop；需求文档第 5 节五条；发布前检查六项 | `docs/performance-plan.md` 第 8 节、`docs/requirements.md` 第 5 节 |
| M6 | 范围扩展：ICO/CUR/ANI 接入 + WebP 有损评估 | ICO/CUR 编解码 DoD 全过且 ADR-012 已接受；ANI 按 ADR-012 第 6 节范围；WebP 有损编码评估报告已出（不实现）；README/requirements/format-scope 计数同步 | `docs/decisions/ADR-012-ico-cur-ani.md`、`docs/format-scope.md` §3 |
| M9 | EXR 浮点 HDR 编解码 | scanline RGBA half/float、NONE/RLE/ZIPS/ZIP 双向互操作；oracle 对拍；AOT 全过 | `docs/decisions/ADR-014-exr.md`、`docs/format-scope.md` §2.1/§2.2 |
| M10 | WebP 有损编码可行性 spike（S1） | 最小关键帧 I16 编码器往返正确；三条判据 PSNR 差 ≤1.0 dB 与耗时 ≤3× 达、体积 ≤1.30× 未达（实测 1.47–2.02×）；维持 D-07 | `docs/decisions/ADR-015-webp-lossy-encode.md` |
| M11 | 能力扩展：解码布局、滤镜/几何、TIFF 平铺与浮点、PNG 有损调色板 | ADR-016 四项逐项落地；新 API 进 AOT 探针；`bash tools/verify.sh` 十步全绿 | `docs/decisions/ADR-016-pixelformat-filters-tiff-ext.md` |
| M12 | Imaging 通用化：Primitives 层、多布局滤镜、滤镜扩到 17 项 | ADR-017 三项逐项落地；架构测试加 Primitives 边界断言；`bash tools/verify.sh` 十步全绿 | `docs/decisions/ADR-017-imaging-generalization.md` |
| M13 | 能力面补齐：元数据、16 位输出、Imaging SIMD、PNG 区域解码 | ADR-018 四项逐项落地（JPEG DCT 缩放降级为待立项）；新 API 进 AOT 探针；`bash tools/verify.sh` 十步全绿 | `docs/decisions/ADR-018-metadata-highdepth-region-simd.md` |
| M14 | 能力面补齐第二批：流式 I/O、动画帧枚举、JPEG 1/8 缩放、TIFF 多页 | ADR-019 四项逐项落地；新 API 进 AOT 探针；`bash tools/verify.sh` 十步全绿 | `docs/decisions/ADR-019-streaming-animation-scaledecode-multipage.md` |
| M15 | 缩放与容器补全：JPEG 四档缩放、4:2:0、BigTIFF | ADR-020 三项逐项落地；新 API 进 AOT 探针；`bash tools/verify.sh` 十步全绿 | `docs/decisions/ADR-020-jpeg-scale-and-bigtiff.md` |

M1 出口是 M2 的前置（用 JPEG 验证数据流与内核形态）；M3 与 M4 的编码开发可并行，但基准测量必须同机同批串行，不得跨批比较。

## 3. 格式完成定义（DoD）

每个格式的每个方向（解码、编码）全部满足才算完成，不按单个任务判定。任务表里的「DoD 全过」即指本节各项。

| # | 项 | 判据 | 承载物 |
|---|---|---|---|
| 1 | 能力矩阵 | 矩阵内每格有通过用例；矩阵外每格返回 `false` 加错误码，不得静默产出像素 | `XxxCapabilityTests` |
| 2 | 截断 | ≥3 个截断位置（头部、数据段中间、尾部）返回失败，不抛异常 | `XxxRobustnessTests` |
| 3 | 畸形 | ≥2 个畸形样本在有限步内失败；不越界读写、不无界分配 | 同上 |
| 4 | 模糊 | 连续 30 分钟无崩溃、无超时；覆盖路径数入台账 | `tools/corpus-mutate` 加本地模糊脚本 |
| 5 | 对拍 | 无损逐字节一致；有损 PSNR ≥38 dB 且最大绝对误差 ≤3 LSB | `tests/` 对拍 oracle |
| 6 | SIMD 三档 | 标量、`Vector256`、`Vector128` 输出逐字节一致 | `XxxKernelTests` |
| 7 | 分配与工作集 | 解码 `TryDecodeInto` <1 KB/次；编码不超 `perf-budgets.md` 声明；1920×1080 解码峰值工作集 ≤ 输出像素量 × 2 | 基准断言与工作集专项用例 |
| 8 | 基准接入 | 每个基准键有 `IBenchCase`；`perf-thresholds.md` 有行且已填实测 | `bench/` 加阈值表 |
| 9 | AOT-first | 该格式首个实现即跑 AOT 发布产物，不等批次末；0 裁剪警告；AOT 与 JIT 产物哈希一致；性能判定以 AOT 为准 | 发布验证脚本 |
| 10 | 确定性 | 同输入重复编码逐字节相同；x64 与 ARM64 产物哈希相同（有环境时，见 D-06） | 测试 |
| 11 | 线程安全 | 不同实例并发解码同一输入，结果与串行一致；热循环不读可变静态字段 | 并发测试 |
| 12 | 文档同步 | `format-scope.md`、`perf-thresholds.md`、`README.md`、ADR 索引已更新 | 提交内核对 |
| 13 | 净室 | 注释只引规范章节；无外部库名与文件名；常量表可追溯到规范或自行推导 | 每批自查，M5 汇总（`docs/compliance.md` 第 7 节） |
| 14 | 性能阶段 | 阶段 0 正确性用例全绿后才动性能；阶段 1 分配与工作集达标后才做算法级；阶段 2 每项有内核加速比 ≥1.3× 的沙盒证据；阶段 3 只做 `microform-checklist.md` 命中项，不做猜测性重写（`performance-plan.md` 第 5 节） | 提交记录与 `.ai/perf-ledger.md` 表 4 |

## 4. M0 任务（开工前置）

八件与任务的对应关系：

| 开局件 | 状态 | 任务 |
|---|---|---|
| 性能五件 1 测量骨架 | 完成（bench 自检绿） | T-M0-05 至 T-M0-08 |
| 性能五件 2 分项阈值表 | 完成（36 行，覆盖对账已记） | T-M0-12 |
| 性能五件 3 微形态清单 | 完成 | 无（`microform-checklist.md`） |
| 性能五件 4 死路索引 | 完成（骨架就位，待首轮证伪） | 无（`perf-falsified-index.json`） |
| 性能五件 5 试点单元 | 完成（JPEG 解码） | 选择理由见 `docs/performance-plan.md` 第 7 节；判据落 T-M1-14 |
| 正确性三件 1 对拍 oracle | 完成 | T-M0-09 |
| 正确性三件 2 corpus-gen | 完成 | T-M0-10 |
| 正确性三件 3 corpus-mutate | 完成 | T-M0-11 |
| 工程前置 | 完成（AOT 链接受环境限制，见 `perf-budgets.md` 4.1） | T-M0-01 至 T-M0-04、T-M0-12 至 T-M0-14、T-M0-16 |

### M0 任务表

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据与验收命令 |
|---|---|---|---|---|---|
| T-M0-01 | solution 与构建基线 | 无 | M | `ImgCs.slnx`、`global.json`、`Directory.Build.props`、`Directory.Packages.props`、`.editorconfig`、`src/ImgCs.Abstractions/`、`src/ImgCs.Core/`、`src/ImgCs/` | 判据：`dotnet build -c Release` 0 警告 0 错误；`global.json` 锁 SDK 11.0.100；`Directory.Build.props` 启用 `Nullable=enable`、`TreatWarningsAsErrors=true`、`IsAotCompatible=true`、`PublishAot=true`；`.editorconfig` 含性能分析器规则段（NFR-07）；AOT 分析器 0 警告。命令：`dotnet build -c Release` 与 `dotnet publish -c Release -r win-x64 -p:PublishAot=true` |
| T-M0-02 | 测试骨架与 TestKit | T-M0-01 | M | `tests/ImgCs.Tests/`、`tests/ImgCs.ArchitectureTests/`、`tests/ImgCs.TestKit/` | 判据：测试框架为 xUnit v3 加 Microsoft.Testing.Platform（D-05）；`dotnet test` 全绿且至少 1 个真断言（非空测试）；架构测试断言依赖方向（Codecs 互不引用、Core 不引用 Codecs）；TestKit 提供对拍与语料的公共接口占位。命令：`dotnet test -c Release` |
| T-M0-03 | 公开 API 契约定案 | T-M0-01 | M | `docs/decisions/ADR-007-public-api.md`、`src/ImgCs.Abstractions/` 类型、各项目 `PublicAPI.Unshipped.txt` | 判据：ADR 回答五问（门面形态、解码签名、编码两段式签名、选项继承、错误码集合）并记录放弃选项；满足 D-04 的性能硬约束（静态门面、解码直写调用方缓冲、编码两段式、热路径无接口分派、选项在入口一次解析为内部只读 struct）；PublicAPI 分析器 0 警告；类型可空标注完整（C-14）。命令：`dotnet build -c Release` |
| T-M0-04 | 门面与格式识别 | T-M0-03 | M | `src/ImgCs/` 门面、魔数表、9 格式能力声明 | 判据：每格式一个魔数用例通过（FR-A-01）；能力声明表覆盖 9 格式 × 2 方向，每格标支持或不支持，与 `format-scope.md` 矩阵的人工核对记录写入 ADR-007；TGA 无固定魔数，启发式识别策略在 ADR-007 登记并有误判测试；矩阵外格式返回不支持。命令：`dotnet test --filter Category=FormatDetection` |
| T-M0-05 | bench 自检一：哨兵注入 10% | T-M0-13 | S | `Program.cs` 的 `--selfcheck sentinel` 模式、假用例 | 判据：人为放慢 10% 后 `Sentinel.Validate` 报红且退出码非 0；不放慢时绿；容差为 2%（ADR-004）。命令：`dotnet run -c Release --project bench/ImgCs.Benchmarks -- --selfcheck sentinel` |
| T-M0-06 | bench 自检二：计时形态 | 无 | S | `--selfcheck timing`、`CaseRunner` 行为测试 | 判据：预热次数与迭代次数可观察（计数器）；中位数与手工计算一致；`MeasureKernel` 不触发 GC 屏障。命令：`dotnet run -c Release --project bench/ImgCs.Benchmarks -- --selfcheck timing` |
| T-M0-07 | bench 自检三：语料确定性 | 无 | S | `--selfcheck corpus` | 判据：同种子两次 SHA-256 相同；不同 profile 哈希不同；三 profile 的算法、种子、尺寸、SHA-256 写入 `docs/corpus-registry.md`。命令：`dotnet run -c Release --project bench/ImgCs.Benchmarks -- --selfcheck corpus` |
| T-M0-08 | bench 自检四：产物哈希与首差 | 无 | S | `--selfcheck oracle` | 判据：已知差异位置返回正确索引；等长相同返回 -1；长度不同返回公共长度；SHA-256 与已知向量一致。命令：`dotnet run -c Release --project bench/ImgCs.Benchmarks -- --selfcheck oracle` |
| T-M0-09 | 对拍 oracle 两条路径 | T-M0-02 | M | `tests/ImgCs.TestKit/Oracle.cs` | 判据：无损路径（逐字节、首差、SHA-256）与有损路径（PSNR、最大绝对误差）各有可运行用例；用构造数据手算 PSNR 与实现一致（容差 1e-9）；长度不等、全黑图、全白图边界有测试。命令：`dotnet test --filter Category=Oracle` |
| T-M0-10 | corpus-gen 落地 | T-M0-02 | M | `tools/ImgCs.CorpusGen/`、`bench/corpus/` 输出、清单 JSON | 判据：两次运行产物哈希相同；三个合成语料 SHA-256 登记进 `docs/corpus-registry.md`；生成参数（算法、种子、尺寸）写入清单；复用 TestKit 语料实现，不复制 `CorpusKit` 逻辑。命令：`dotnet run --project tools/ImgCs.CorpusGen` 连跑两次比对哈希 |
| T-M0-11 | corpus-mutate 落地 | T-M0-10 | M | `tools/ImgCs.CorpusMutate/` | 判据：截断（头、中、尾）与损坏（字节翻转、长度字段越界、魔数破坏）策略可组合；按 D-03 覆盖 6 个可脚本构造的格式，每样本产出 ≥5 变体与清单 JSON；空输入与目录缺失返回非零；样本来源符合 requirements 5.1-3（脚本生成，不手写）。命令：`dotnet run --project tools/ImgCs.CorpusMutate -- <样本目录>` |
| T-M0-12 | 阈值表覆盖对账 | 无 | S | `perf-thresholds.md` 补行或合并说明 | 判据：对照 `format-scope.md` 2.1 与 2.2 逐格核对，每格有行或在该表表头下方注明合并理由；判定动作列无空值。已知待核缺口：JPEG 解码 extended（SOF1）与重启间隔变体；TIFF 解码 LZW、PackBits、Predictor；TGA 解码 RLE 与非 RLE；PBM 解码 P1 至 P6；JPEG 编码 4:4:4 与 4:2:0 采样率；TGA 编码类型 2 与类型 10。命令：逐格核对后 `grep -c "continue" perf-thresholds.md` 与行数一并记入对账说明 |
| T-M0-13 | 文档与代码一致性修复 | 无 | S | 哨兵容差统一、ADR-006 措辞 | 判据：哨兵容差在 ADR-004、`performance-plan.md`、`microform-checklist.md`、`OracleKit.cs` 四处统一为 2%（当前代码与清单为 3%）；ADR-006 的「M1 起记录 inflate 占比」改为 M2 起（首个含 inflate 的批次）。`perf-budgets.md` 2.1 的口径按 D-02 裁决结果在 T-M0-15 更新，不在本任务内。命令：`grep -rn "3%" docs bench microform-checklist.md` 在哨兵语境下为 0 |
| T-M0-14 | 验证入口脚本 | T-M0-01、T-M0-02、T-M0-05 至 T-M0-11、T-M0-16 | S | `tools/verify.sh` | 判据：一条命令串起 build、test、架构测试、AOT publish、`eps-perf-check --project .`、bench 自检；AOT 产物能跑 bench 自检；`--format <格式>` 参数按格式跑该格式的 DoD 子集（对拍、截断、畸形、分配、AOT），供 M1 至 M5 复用；任一步失败退出码非 0；输出各步耗时。命令：`bash tools/verify.sh` |
| T-M0-16 | AOT 发布链路与对照可用性探针 | T-M0-01 | M | `tools/aot-probe/`、`bench/reports/aot-probe-<日期>.md` | 判据：`dotnet publish -c Release -r win-x64 -p:PublishAot=true` 产出可执行文件并运行成功；开始前确定并锁定每个对照包的版本，写入 `bench/` 工程与报告，锁定后同批不升级；逐个引用 `docs/performance-plan.md` 2.2 节列出的对照实现，记录 AOT 下的编译警告、运行时异常与耗时；结论三选一（全部可用、部分可用并列名单、全部不可用并给替代测量形态提案），写入报告并更新 `perf-budgets.md` 第 4 节与 T-M1-13 的判定形态。命令：`dotnet publish -c Release -r win-x64 -p:PublishAot=true` 加 `bash tools/aot-probe/run.sh` |
| T-M0-15 | M0 出口验收 | 全部 | S | `bench/reports/m0-exit-<日期>.md` | 判据：八件逐项标注 done 或 dropped（带理由）；`eps-perf-check --project .` 全绿；bench 自检绿；build、test 与 AOT publish 全绿；AOT 探针结论已登记；`perf-budgets.md` 2.1 的基准覆盖数与 D-02 口径一致；`.ai/state.md` 指向 M1。命令：`bash tools/verify.sh` 加逐项人工核对 |
### M0 执行顺序

三条轨道可并行，汇合点在 T-M0-14 与 T-M0-15。

D-02 与 D-03 已裁决（见第 10 节），M0 出口判据按裁决执行。

| 轨道 | 顺序 | 文件集 |
|---|---|---|
| A 工程与测试 | 01 → 16（可与 02 并行）→ 02 → 09 → 10 → 11 | `src/`、`tests/`、`tools/` |
| B 契约与门面 | 01 → 03 → 04 | `src/`、`docs/decisions/` |
| C bench 与文档 | 13 → 05 → 06、07、08 并行；12 独立 | `bench/`、`perf-thresholds.md` |

T-M0-13 在轨道 C 里先做，因为 T-M0-05 依赖统一的容差。

## 5. M1 任务（JPEG 解码试点）

验收命令统一为 `bash tools/verify.sh --format jpeg`；非格式级任务用行内命令。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M1-01 | ADR-JPEG-PROG 立项 | 无 | S | `docs/decisions/ADR-JPEG-PROG.md` | 系数缓冲形态、上限、释放点、超池直分配登记；`docs/decisions/README.md` 待立项表移除该行；`docs/architecture.md` 第 3 节例外引用 |
| T-M1-02 | Core 位流与 Huffman | T-M0-01 | M | `src/ImgCs.Core/BitReader.cs`、`src/ImgCs.Core/Huffman/` | 字级 refill（microform 第四层第 8 条）；单符号均摊 O(1)；跨字节边界与截断测试；延迟受限段不堆 SIMD |
| T-M1-03 | Core 内存基元 | T-M0-01 | M | `src/ImgCs.Core/Memory/` | ≤1 MB 走 `ArrayPool<byte>.Shared`；>1 MB 走分级池（256 KB / 1 MB / 4 MB / 16 MB）；池上限与溢出信号；租借、归还、溢出单测（ADR-003） |
| T-M1-04 | JPEG 段解析 | T-M1-02 | M | `src/ImgCs.Codecs.Jpeg/JpegParser.cs` | SOF0、SOF1、SOF2、DQT、DHT、DRI、SOS、APPn 全部解析；段长与截断校验；算术编码、CMYK、12 位返回对应错误码；头部读取满足 FR-D-03 |
| T-M1-05 | 反量化与整数 IDCT | T-M1-02 | L | `Kernels/Idct.cs` | 按 ISO/IEC 23002-1 一致性流程验证；DC-only 块输出等于 DC/8（规范恒等式）；标量、`Vector256`、`Vector128` 输出逐字节一致；内核加速比 ≥1.3×，用 bench 骨架的 `IKernelCase` 沙盒采集并登记表 4 |
| T-M1-06 | 上采样与色彩转换 | T-M1-05 | M | `src/ImgCs.Core/Color/`、`Kernels/Upsample.cs` | 4:4:4、4:2:2、4:2:0 三档；整数实现（ADR-005）；三档 SIMD 一致；接口形态可供 WebP 有损复用 |
| T-M1-07 | 基线解码端到端 | T-M1-03、04、05、06 | M | `JpegDecoder.cs` | `TryDecodeInto` 目标缓冲足够时 <1 KB/次；条带化滚动；重启间隔；SOF0 与 SOF1 共用解码路径，仅段标记与表选择不同；`JpegDecoder` 单方法 ≤80 行（architecture 第 7 节） |
| T-M1-08 | 渐进式解码 | T-M1-07、T-M1-01 | L | `JpegProgressiveDecoder.cs` | 多扫描与 EOB run；系数缓冲不超 ADR 上限；与基线共用写出段。拆分建议：DC 扫描、AC 扫描、系数缓冲管理 |
| T-M1-09 | 测试侧浮点精确参考 | T-M1-07 | M | `tests/ImgCs.TestKit/Reference/JpegFloatReference.cs` | 双精度完整链（Huffman 到色彩转换）；只进测试工程，不进 `src/`（ADR-005）；DC-only 恒等式验证参考自身正确 |
| T-M1-10 | 对拍与能力矩阵 | T-M1-07、08、09、T-M0-09 | M | `tests/ImgCs.Tests/Jpeg/` | 矩阵含基线、扩展（SOF1）、渐进式三类变体，逐格全绿；截断 ≥3；畸形 ≥2；PSNR ≥38 dB 且最大误差 ≤3 LSB；差异像素占比 >5% 时给解释（requirements 2.4） |
| T-M1-11 | 模糊测试 | T-M1-10 | S | `tools/fuzz.sh` 本地脚本 | 脚本连续运行 30 分钟无崩溃与超时，不依赖 CI；覆盖路径数入台账（FR-D-07）；命令：`bash tools/fuzz.sh jpeg 30m` |
| T-M1-12 | bench 接入与首基线 | T-M1-07 | M | `bench/ImgCs.Benchmarks/Cases/JpegDecodeCase.cs` | 阈值表 JPEG 解码四行填实测；哨兵绿；Huffman、IDCT、上采样、色彩四段占比登记到 `.ai/perf-ledger.md` 表 4；复杂度阶梯用例（64、256、1920 三点，耗时随像素线性）与峰值工作集用例（≤ 输出像素量 × 2）就位；对照包版本锁进工程文件 |
| T-M1-13 | AOT 验证 | T-M1-07、T-M0-16 | S | 发布验证脚本 | AOT 产物跑通 JPEG 用例；0 裁剪警告；与 JIT 产物哈希一致（ADR-005）；AOT 与 JIT 的耗时差距登记进台账，阈值判定以 AOT 为准 |
| T-M1-14 | M1 出口验收 | 全部 | S | `bench/reports/m1-exit-<日期>.md` | 落后同批最快对照 ≤15%；不可迁移结论 ≤2 条（performance-plan 第 7 节）；DoD 全过；`perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 3 已更新；`perf-thresholds.md` 的 JPEG 各目标耗时列由人裁决填写（D-08）；Core 基元（T-M1-02、T-M1-03、T-M1-06）就绪声明，后续格式任务可依赖；`.ai/state.md` 指向 M2 |

## 6. M2 任务（PNG 编解码）

本节任务隐含依赖 M1 的 Core 基元（T-M1-02、T-M1-03）；验收命令统一为 `bash tools/verify.sh --format png`。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M2-01 | ADR-PNG-FILTER 立项 | 无 | S | `docs/decisions/ADR-PNG-FILTER.md` | 滤波自适应策略（启发式或穷举）、与压缩档的交互、质量与体积影响；截止 M2 前 |
| T-M2-02 | PNG 解析 | T-M0-04 | M | `PngParser.cs` | 块结构、CRC 校验、IHDR、PLTE、tRNS、IDAT、IEND；未知块按规范跳过；截断与 CRC 错返回 false |
| T-M2-03 | inflate 封装 | T-M2-02 | M | `src/ImgCs.Core/Compression/` | BCL `ZLibStream` 流式读取；IDAT 分块拼接；无额外整图拷贝；ADR-006 下限候选已登记 |
| T-M2-04 | 滤波逆运算 | T-M2-03 | M | `Kernels/Unfilter.cs` | 5 种滤波；标量、`Vector256`、`Vector128` 一致；Paeth 按数据随机性评估无分支写法（microform 第三层第 1 条） |
| T-M2-05 | 位深展开与调色板 | T-M2-04 | M | `Kernels/BitDepth.cs` | 1、2、4、8、16 位展开；FR-D-08 归一化逐值核对（0、1、128、32767、65535 与随机采样）；调色板加 tRNS |
| T-M2-06 | Adam7 交错 | T-M2-05 | M | `Adam7.cs` | 7 趟；与无交错输出逐字节一致；1×1、7×1、8×8 边界用例 |
| T-M2-07 | PNG 编码 | T-M2-04、T-M2-01 | L | `PngEncoder.cs` | 滤波自适应按 ADR；zlib 档位按 `format-scope.md` 第 6 节钉死并写入基准键；输出色彩覆盖灰度、RGB、RGBA、调色板四种（format-scope 2.2）；两段式输出（FR-E-04）；无损往返逐字节一致。拆分建议：滤波选择、zlib 写出、两段式容量计算 |
| T-M2-08 | 对拍与鲁棒性 | T-M2-06、07 | M | `tests/ImgCs.Tests/Png/` | 矩阵全绿；截断 ≥3；畸形 ≥2；无损逐字节；30 分钟模糊 |
| T-M2-09 | bench 与基线 | T-M2-06、07 | M | PNG 用例类 | 解码四键与编码一键填实测；inflate 段占比登记（ADR-006 检查方式）；复杂度阶梯与峰值工作集用例随格式接入 |
| T-M2-11 | perf-budgets 转防回潮线 | T-M2-09 | S | `perf-budgets.md` 与 `.ai/perf-ledger.md` | 判据：用 M2 实测值锚定 PNG 与已有格式的预算，逐项改为「实测值加余量」的防回潮线；文件头语义与门禁表触发时机同步（越线即红）；未实测的项保留冲刺目标并标「待首批基线」 |
| T-M2-10 | AOT 与 M2 出口 | T-M2-11 | S | `bench/reports/m2-exit-<日期>.md` | 落后 ≤8%；DoD 全过；`perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 3 已更新；`.ai/state.md` 指向 M3 |

## 7. M3 任务（P1 批：BMP、TGA、PBM、QOI）

本节任务隐含依赖 M1 的 Core 基元；验收命令统一为 `bash tools/verify.sh --format <格式名>`。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M3-01 | QOI 编解码 | T-M0-04 | M | `src/ImgCs.Codecs.Qoi/` | DoD 全过；全部操作码；RGB 与 RGBA；阈值 stop |
| T-M3-02 | BMP 编解码 | T-M0-04 | M | `src/ImgCs.Codecs.Bmp/` | DoD；1、4、8、16、24、32 位；未压缩、RLE4、RLE8、位域；ICO 与 CUR 只做头部识别不解码 |
| T-M3-03 | PBM 编解码 | T-M0-04 | S | `src/ImgCs.Codecs.Pbm/` | DoD；P1 至 P6；16 位按 FR-D-08 归一化；ASCII 与二进制 |
| T-M3-04 | TGA 编解码 | T-M0-04 | M | `src/ImgCs.Codecs.Tga/` | DoD；类型 1、2、3、9、10、11、32、33；RLE；识别启发式误判测试（与 T-M0-04 联动） |
| T-M3-05 | M3 批级验收 | 01 至 04 | S | `bench/reports/m3-exit-<日期>.md` | 四格式阈值 stop；DoD 全过；`perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 3 已更新；`.ai/state.md` 指向 M4 |

## 8. M4 任务（P2 批：GIF、TIFF）

本节任务隐含依赖 M1 的 Core 基元；验收命令统一为 `bash tools/verify.sh --format <格式名>`。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M4-01 | ADR-GIF-QUANT 立项 | 无 | S | `docs/decisions/ADR-GIF-QUANT.md` | 量化算法（中位切分或八叉树）、256 色、质量判据、与编码体积的关系；截止 M4 前 |
| T-M4-02 | GIF 解码 | T-M0-04 | M | `src/ImgCs.Codecs.Gif/` | DoD；LZW；调色板；透明索引；只解首帧，帧处置忽略 |
| T-M4-03 | GIF 编码 | T-M4-01、02 | M | 同上 | DoD；量化加 LZW；固定 256 色；单帧 |
| T-M4-04 | TIFF 解码 | T-M0-04 | L | `src/ImgCs.Codecs.Tiff/` | DoD；条带与平铺；无压缩、LZW、Deflate、PackBits；Predictor 1 与 2；Orientation 1；色彩类型覆盖灰度、RGB、调色板、Alpha（format-scope 2.1）；16 位归一化。拆分建议：容器与条带、压缩解码、平铺、Predictor |
| T-M4-05 | TIFF 编码 | T-M4-04 | M | 同上 | DoD；无压缩与 Deflate；只写条带；两段式输出 |
| T-M4-06 | TIFF 显式拒绝 | T-M4-04 | S | 测试 | Orientation 2 至 8、BigTIFF、多页返回不支持加错误码，不得静默解码 |
| T-M4-07 | M4 批级验收 | 全部 | S | `bench/reports/m4-exit-<日期>.md` | 两格式阈值 stop；DoD 全过；`perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 3 已更新；`.ai/state.md` 指向 M5 |

## 9. M5 任务（WebP 与收尾）

本节任务隐含依赖 M1 的 Core 基元；验收命令统一为 `bash tools/verify.sh --format <格式名>`，收尾任务用行内判据。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M5-01 | WebP 容器解析 | T-M0-04 | S | `src/ImgCs.Codecs.Webp/WebpContainer.cs` | RIFF 块遍历；VP8、VP8L、ALPH 分派；截断与非法块返回 false |
| T-M5-02 | WebP 有损解码 | T-M5-01、T-M1-06 | L | `Vp8/` | DoD；帧内预测、反变换、环路滤波；ALPH 平面解码与 alpha 合成；有损 PSNR 判据。拆分建议：容器与帧头、熵解码、预测与反变换、环路滤波 |
| T-M5-03 | WebP 无损解码 | T-M5-01 | L | `Vp8l/` | DoD；比特流、回溯匹配、颜色缓存；ALPH 块（含无损 alpha）解码。拆分建议：比特流与元数据、回溯匹配、颜色缓存与变换 |
| T-M5-04 | WebP 无损编码 | T-M5-03 | L | `Vp8l/Encoder` | DoD；两段式；effort 档位按 `format-scope.md` 第 6 节钉死。拆分建议：无回溯基线、回溯搜索、熵编码优化 |
| T-M5-05 | WebP 有损编码 | — | — | 无（不做） | dropped：D-07 裁决首版不做；`perf-thresholds.md` 该行保留 review 并写裁决记录；复活需另立里程碑并重估工作量 |
| T-M5-06 | 收尾验收 | 全部 | M | `bench/reports/m5-exit-<日期>.md` | requirements 第 5 节五条逐条核对；`docs/compliance.md` 第 7 节六项；阈值 continue 归零或带书面理由与复核时点；AOT 全过；`perf-falsified-index.json` 与 `.ai/perf-ledger.md` 表 1 至表 4 已更新；`THIRD-PARTY-NOTICES.md` 的对照实现与语料条目核对完成；README 格式清单与实现一致。本库许可定案不属本任务（D-10：项目完成后确定，只阻塞发布） |

## 10. M6 任务（范围扩展：ICO/CUR/ANI 与 WebP 有损评估）

> 动机与设计见 `docs/decisions/ADR-012-ico-cur-ani.md`。M6 在性能终态（`.ai/state.md` 记录的 31 键 5 键 >1 已裁决接受）之后启动，属范围扩展阶段，不改动既有性能结论。ICO/CUR 不设紧性能目标，perf 处理为「结构下限/观察」。验收命令统一为 `bash tools/verify.sh --format ico|cur`，非格式级任务用行内判据。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M6-01 | ADR-012 接受与三项开放问题裁决 | 无 | S | `docs/decisions/ADR-012-ico-cur-ani.md` 状态改「已接受」 | 判据：ANI 范围、多尺寸默认、oracle 来源三项有裁决记录；`format-scope.md` §3 的 ICO/CUR/ANI 行按裁决改写 |
| T-M6-02 | ICO/CUR 容器解析 | T-M0-04 | M | `src/ImgCs.Codecs.Icon/`（ICONDIR/ICONDIRENTRY） | 判据：头部解析、条目数上限、`imageOffset+bytesInRes` 越界、截断返回 false；`TryReadInfo` 报告最大条目尺寸；矩阵外返回 UnsupportedFeature |
| T-M6-03 | DIB 条目解码（XOR 位图 + AND 掩码转 alpha） | T-M6-02 | L | `Icon/DibEntryDecoder.cs` | 判据：1/4/8/16/24/32 位样例解码 RGBA 正确；真实高度 = 高度/2；AND 掩码 alpha 正确；与 oracle 对拍逐像素一致。**不重构 `BmpCodec`**（保护其 25 GB/s 热路径）。拆分建议：DIB 头解析、XOR 位图各 bpp、AND 掩码合成 |
| T-M6-04 | PNG 条目复用 + 多尺寸选择 | T-M6-02 | M | 复用 `PngDecoder.TryDecode`；最大条目选择 | 判据：PNG 条目解码与独立 PNG 解码逐字节一致；多尺寸取像素面积最大；CUR hotspot 读取正确 |
| T-M6-05 | ICO/CUR 编码 | T-M6-04 | M | `Icon/IcoEncoder.cs` | 判据：单尺寸与多尺寸编码产物可被独立解码器读回；CUR 每帧热点写出正确；两段式容量不足回填所需大小 |
| T-M6-06 | ANI（按 ADR-012 §6 范围） | T-M6-04 | M | `Icon/AniReader.cs` | 判据：识别 `RIFF`+`ACON`；解出内嵌 ICO 首帧；越出首帧范围返回 UnsupportedFeature；不实现动画时间轴（requirements §6） |
| T-M6-07 | 能力/robustness/oracle 测试 + AOT | T-M6-03、04、05、06 | M | `tests/ImgCs.Tests/M6/IcoCapabilityTests.cs` 等 | 判据：`format-scope.md` 矩阵内每格通过、矩阵外显式不支持；截断 ≥3、畸形 ≥2；oracle 对拍；AOT 发布产物全过、0 裁剪警告 |
| T-M6-08 | 文档计数同步交付 | T-M6-07 | S | README、requirements、format-scope、perf-thresholds、ADR 索引 | 判据：AGENTS.md 文档同步表逐项核对；计数从「9 种」更新到实际值；提交内 `grep` 旧计数零残留 |
| T-M6-E1 | WebP 有损编码评估（里程碑评估，不实现） | 无 | M | `bench/reports/webp-lossy-encode-eval-2026-12-01.md` | 已完成：结论为先做 2 至 3 周可行性 spike（I16-only，q85，体积 ≤1.30×、PSNR 差 ≤1.0 dB、耗时 ≤3×），通过后再开 M9；未通过维持 D-07。本任务只回答「要不要做」，不改 `src/` |

## 10.1 M9 任务（EXR 编解码）

> 设计与范围见 `docs/decisions/ADR-014-exr.md`。EXR 只做 scanline、单部件、RGBA half/float 与 NONE/RLE/ZIPS/ZIP；拒绝 tiled/deep/multipart/PIZ/B44/DWA。通用 RGBA8 解码返回 `UnsupportedFeature`，专用 float API 在门面。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M9-01 | ADR-014 与范围裁决 | 无 | S | `docs/decisions/ADR-014-exr.md` | 范围、浮点 API、压缩子集、oracle 与拒绝项已记录 |
| T-M9-02 | EXR 头部解析 | T-M0-04 | M | `ExrParser.cs`、`ExrTypes.cs` | 魔数/版本/属性/chlist/offset table；越界与截断返回 false；拒绝 tiled/deep/multipart |
| T-M9-03 | 块压缩 | T-M9-02 | M | `ExrCompression.cs` | NONE/RLE/ZIPS/ZIP 编解码；ZIP even/odd + 差分；RLE signed count |
| T-M9-04 | 解码器 | T-M9-02、T-M9-03 | M | `ExrDecoder.cs` | 扫描线优先布局；HALF/FLOAT/UINT→float；alpha 缺省 1.0；拒绝 PIZ/B44/DWA |
| T-M9-05 | 编码器 | T-M9-02、T-M9-03 | M | `ExrEncoder.cs` | RGBA half/float；四种压缩；offset table；两段式容量 |
| T-M9-06 | 门面与浮点 API | T-M9-04、T-M9-05 | M | `ImageCodec.Exr.cs`、PublicAPI | `TryDecodeExr`/`TryDecodeExrInto`/`TryEncodeExr`；通用 RGBA8 返回 UnsupportedFeature |
| T-M9-07 | 测试与 oracle | T-M9-06 | M | `tests/ImgCs.Tests/M9/ExrTests.cs` | 四种压缩 × HALF/FLOAT 往返；测试侧 EXR oracle 双向对拍；截断/畸形；确定性 |
| T-M9-08 | AOT 与文档同步 | T-M9-07 | S | AOT 探针、README、format-scope、requirements、architecture | AOT 0 警告；文档计数与矩阵同步；verify.sh 全绿 |

## 10.2 M10 任务（WebP 有损编码可行性 spike）

> 设计与结论见 `docs/decisions/ADR-015-webp-lossy-encode.md`。本次只实现最小关键帧 I16 编码器验证三条 spike 判据，不宣称产品级有损编码已交付；体积判据未达，维持 D-07。B_PRED、环路滤波、RD 优化留待完整里程碑（XL 规模）。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M10-S1-01 | 范围编码器与解码器逐位对偶 | 无 | M | `Vp8/Vp8RangeEncoder.cs` | 与 `Vp8BoolDecoder` 往返逐位一致；树/字面量/增量写出正确 |
| T-M10-S1-02 | 正向变换与重建回路 | T-M10-S1-01 | L | `Vp8/Vp8Encoder.cs` | 正向 DCT/WHT 与逆变换增益配对（往返 ≤2/≤4 LSB）；每宏块重建写回，与解码器严格对偶 |
| T-M10-S1-03 | 图像级编码器与容器 | T-M10-S1-02 | M | `WebpCodec.TryEncodeLossy`、`WebpLossyEncodeOptions`、门面 | RIFF/WEBP/`VP8 ` 容器；多尺寸与非 16 倍数往返正确 |
| T-M10-S1-04 | 三条判据与测试 | T-M10-S1-03 | M | `tests/.../WebpLossyEncodeTests.cs`、`WebpLossyParityTests.cs` | 往返、确定性、质量阶梯、缓冲回填、对拍（PSNR 差、体积比、耗时比） |

## 10.3 M11 任务（能力扩展，ADR-016）

> 范围与边界见 `docs/decisions/ADR-016-pixelformat-filters-tiff-ext.md`。四项能力均为 opt-in，默认路径产物与行为不变；动画、ICC、EXIF 字段级解析、16 位/预乘布局、内嵌 JPEG 维持不做。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M11-01 | ADR-016 与文档索引 | 无 | S | `docs/decisions/ADR-016-*.md`、`decisions/README.md`、`architecture.md` §13 | 范围表、拒绝项、影响节已记录；两处索引已加行 |
| T-M11-02 | 8 位解码布局 | T-M11-01 | M | `PixelFormat`、`DecodeOptions.PixelFormat`、`ImageCodec.TryDecode/TryDecodeInto` | 各布局与 RGBA 参考转换逐字节一致；容量按目标 bpp 校验；分配上界用例 |
| T-M11-03 | 采样器扩充与滤镜最小集 | T-M11-01 | M | `ResamplerKind` 加 Bicubic/Lanczos2、`Filters.cs`、`ImageOps` 七滤镜 | 与双精度参考 PSNR ≥45 dB；未知采样器返回 `UnsupportedFeature`；alpha 不变 |
| T-M11-04 | TIFF 平铺编码与浮点 | T-M11-01 | L | `TiffEncodeOptions.Tiling/TileWidth`、`TryDecodeTiffFloat`/`TryEncodeTiffFloat` | 平铺产物本库解码与条带逐字节一致；浮点往返逐值一致；非法 TileWidth 返回 `InvalidArgument` |
| T-M11-05 | 任意角度旋转与仿射 | T-M11-03 | M | `RotateOptions`/`AffineOptions`、`ImageOps.Rotate/Affine/GetRotateSize/GetAffineSize` | 0° 恒等逐字节；90° 与 `Transform` 一致；奇异矩阵与不支持采样器返回错误 |
| T-M11-06 | 区域解码 | T-M11-02 | M | `PixelRegion`、`ImageCodec.TryDecodeRegion` | 子区域与整图对应区逐字节一致；越界 `InvalidData`、容量不足 `DestinationTooSmall` |
| T-M11-07 | 颜色量化与 PNG 有损调色板 | T-M11-03 | M | `WuQuantizer`（Core）、`ImageOps.Quantize`、`PngEncodeOptions.PaletteColors/Dither` | 颜色数不超上限；单色与远距两色精确；产物小于同参数无损且独立解码器可读回；透明输入回退无损 |
| T-M11-08 | AOT 与文档同步 | T-M11-02~07 | S | AOT 探针、README、requirements、format-scope、architecture | AOT 0 警告；新 API 全在探针内；`bash tools/verify.sh` 十步全绿 |

## 10.4 M12 任务（Imaging 通用化，ADR-017）

> 范围与边界见 `docs/decisions/ADR-017-imaging-generalization.md`。三项能力：新建 Primitives 层解耦 Core、滤镜支持 5 种像素布局、滤镜集扩到 17 项。几何操作维持只吃 RGBA8；叠字/元数据/EXIF 自动转正维持不做。

| 编号 | 任务 | 依赖 | 规模 | 交付物 | 完成判据 |
|---|---|---|---|---|---|
| T-M12-01 | ADR-017 与文档索引 | 无 | S | `docs/decisions/ADR-017-*.md`、`decisions/README.md`、`architecture.md` §2/§13、ADR-016 指针 | 三项裁决、边界、影响节已记录；索引与 supersede 指针已加 |
| T-M12-02 | 拆 Primitives 层 | T-M12-01 | M | `src/ImgCs.Primitives/`（BufferPool/WuQuantizer 迁入 + PixelFormatInfo 新增）、架构测试 3 条 | `git mv` 保留历史；Core/Imaging 引用它；`GetBytesPerPixel` 纯转发；全量测试绿 |
| T-M12-03 | 多布局滤镜 API | T-M12-02 | M | `Filters.cs` 7 项改布局参数、`ImageOps` 签名加 `PixelFormat`、`Ensure` 按 bpp | 5 布局各布局与 RGBA8 参考逐字节一致；3 通道与 Gray8 的不支持项返回 UnsupportedFeature；28 处调用点同步 |
| T-M12-04 | 档一逐像素滤镜 | T-M12-03 | M | Hue/ColorBalance/Colorize/Opacity/Sigmoid + 5 个选项类型 | 恒等条件断言；越界返回 InvalidArgument；确定性 |
| T-M12-05 | 档二卷积滤镜 | T-M12-03 | L | `Convolution.cs`、GaussianBlur、UnsharpMask | 常量图不变；Sigma 单调性；USM Amount=0 恒等；bench 数字记录 |
| T-M12-06 | 档三组合滤镜 | T-M12-03 | L | Pixelate、Overlay（4 种混合）、Mask | 块大小 1 恒等；Normal 混合与不透明覆盖一致；尺寸不一致返回 InvalidArgument |
| T-M12-07 | AOT 与 bench 探针 | T-M12-04~06 | S | AOT 探针 `ImagingCase()`、`ImagingFiltersProbe.cs` + `Program.cs` 分支 | AOT 0 警告；10 项新滤镜全在探针内；bench 可跑出数字 |
| T-M12-08 | 文档同步与全量验证 | T-M12-07 | S | README、requirements、architecture | `bash tools/verify.sh` 十步全绿；README 滤镜表 17 项 |

## 11. 裁决记录

裁决取向：性能路径优先。与性能路径竞争的范围项关闭或延后（D-07），基础设施项只保留能机械验证的最小集（D-02、D-03），测量项取更严格的一侧（D-01）。

| 编号 | 议题 | 裁决 | 依据与影响 | 落点 |
|---|---|---|---|---|
| D-01 | 哨兵容差 | 统一 2% | 取更严格的一侧；ADR-004 是决策载体，代码与清单跟随。2% 更早暴露漂移，误报率略升用「两批同向」规则抵消 | T-M0-05、T-M0-13 |
| D-02 | M0 基准覆盖口径 | `perf-budgets.md` 2.1 的 M0 下限改为「≥1 个基准类，可为自检类」；格式类从 M1 起计数 | M0 是实施前置，提前写格式会把资源从 JPEG 试点挪走；对拍框架已由 T-M0-09 用构造数据验证，不需要真实格式 | `perf-budgets.md` 2.1、T-M0-15 |
| D-03 | 畸形样本时序 | M0 覆盖 6 个可脚本构造的格式（QOI、BMP、PBM、TGA、PNG、TIFF）；JPEG、GIF、WebP 随对应批次补齐 | 三者的种子样本需要编码器，M0 无编码器；M0 用占位样本验证工具链，样本有效性在批次内验证 | `requirements.md` 5.1-3、T-M0-11 |
| D-04 | 公开 API 形态 | 静态门面加每格式静态方法；解码直写调用方缓冲；编码两段式；热路径无接口与虚调用；选项在入口一次解析为内部只读 struct | 接口分派与选项对象访问是固定开销，在 64×64 小图上会主导耗时；AOT 下接口调用不内联，与 AOT-first 冲突 | `ADR-007`、T-M0-03 |
| D-05 | 测试框架 | xUnit v3 加 Microsoft.Testing.Platform | 与 `net11.0` 工具链一致，原生支持 MTP；测试框架不进产品，不影响性能 | T-M0-02 |
| D-06 | ARM64 确定性 | 同平台确定性先行；ARM64 用独立环境验证，未验证前 NFR-06 标「部分验证」；不阻塞 M0 至 M5 | 首版对 ARM64 只承诺正确性不承诺性能（requirements 第 1 节优先表），x64 是性能判定平台 | DoD-10、`.ai/state.md` |
| D-07 | WebP 有损编码 | 首版不做 | VP8 编码器工作量接近 JPEG 编码器，做它会摊薄其余格式的收敛投入，并让 M5「全阈值 stop」无法收尾；关闭后资源集中在 8 个格式与 WebP 的两种现有路径 | `format-scope.md` 1、2.2、3，`requirements.md` FR-E-02，`performance-plan.md` 第 9 节，`perf-thresholds.md` |
| D-08 | 首批目标绝对值 | 等首批基线产出后填写，不用推测值 | 推测值会绑架实施，与 `performance-plan.md` 第 1 节同款纪律 | T-M1-12、T-M2-09 |
| D-09 | 对照实现是否自有项目 | 纳入目标集的条件改为「本机可复现且版本锁定」；自有项目从目标集移除，只作参考 | 目标是「不慢于同批最快对照」，自有项目不能当对手；不可复现的对照会让比值失去意义 | `performance-plan.md` 第 1 节 |
| D-10 | 本库许可 | 已定案（2026-11-20 项目负责人定案，2026-12-06 复核确认）：MIT，全文见仓库根 `LICENSE`，三包 `PackageLicenseExpression=MIT` | 许可选择与性能路径无关；定案记录见 `THIRD-PARTY-NOTICES.md` 第三节与 `docs/compliance.md` 第 7 节 | `THIRD-PARTY-NOTICES.md` 第三节、`LICENSE`、三包 nuspec |
| D-11 | 追赶预算 | 保持 M1 落后 ≤15%、M2 ≤8%、M3 起 1.00× | 提前加码会推迟试点结论并放大 M1 风险；目标不是首次即达标（`performance-plan.md` 1.1 节） | M1、M2 出口 |
| D-12 | 下一阶段方向 | 格式扩展·低成本线，ICO/CUR/ANI 优先 | 性能已到接受终态（31 键 5 键 >1 已裁决），剩余深挖多为算法层且已反复证伪、ROI 低；范围扩展进入新阶段，由 ADR-012 承载设计与能力矩阵变更 | ADR-012、M6 |
| D-13 | WebP 有损编码 | 新立里程碑评估，不直接实现 | 是替代对照图像库的硬缺口，但 VP8 编码器为 XL 规模；先评估工作量、风险与对判定体系的影响再决定是否实现，评估由 T-M6-E1 承载；不推翻 D-07 的「首版不做」 | T-M6-E1 |
| D-14 | DG-05 条件能力重开 | 重开四项：8 位解码布局、Imaging 最小滤镜集、TIFF 平铺编码与浮点、PNG 有损调色板 | 四项均为纯 API 扩展或已有内核复用，不改默认路径产物；动画/ICC/EXIF 字段级/16 位与预乘布局/内嵌 JPEG 维持不做（内嵌 JPEG 撞 C-11 禁止 Codecs 互引）。**其中「16 位维持不做」由 D-16 推翻**（16 位输出布局已落地），其余排除项继续有效 | ADR-016、M11 |
| D-15 | Imaging 通用化与滤镜扩集 | 新建 Primitives 层；滤镜支持 5 种像素布局；滤镜集 7→17 项（含卷积与合成）；旧 RGBA8 签名直接替换 | 通用性是「其他项目也能用」的直接要求：拆层去掉编解码体积负担，多布局让解码输出可直接喂滤镜。不做旧重载是为避免 API 面翻倍；几何操作维持 RGBA8-only，因其重采样内核按 4 通道硬编码，通用化收益低于成本。叠字/元数据/EXIF 自动转正维持不做 | ADR-017、M12 |
| D-16 | 能力面补齐四项 | 元数据走独立 `TryReadMetadata`（不扩 ImageInfo）；16 位扩展 `PixelFormat` 枚举（supersede D-14 的「16 位维持不做」）；Imaging 卷积与重采样向量化；PNG 整宽区域走按需行窗口。JPEG DCT 缩放降级为待立项，`ScaleDenom` 不落地 | 元数据不扩 ImageInfo 是因后者是纯标量快照，塞 ReadOnlyMemory 会改变其语义（与 ADR-016 §2、ADR-010 DG-05 一致）；16 位扩展枚举而非新增独立入口，是因独立入口会让调用方在两套 API 间判断，而 PixelFormat 已能表达布局意图；DCT 缩放放弃本轮是因缩放 IDCT 会改变分量平面尺寸，上采样/色彩转换/行写出三处按原始尺寸硬编码坐标，需同步改造整条尺寸链，风险高于收益 | ADR-018、M13 |
| D-17 | 能力面补齐第二批四项 | 流式 I/O 走「读满再走 span 路径」，不保证零分配；动画帧枚举收 `ICollection` 且每帧输出已合成画布；JPEG 缩放只做 1/8 且限 4:4:4 与灰度；TIFF 多页走独立入口，既有单页入口仍拒绝多页 | 四个取舍的共同依据是「风险要能被代码结构隔离」：新增入口不动既有 API 与默认路径。流式不做真流式是因九个格式解析器全按整份可见设计，改造等于重写；动画收 ICollection 是因每帧整画布，100 帧 1080p 约 830 MB，需让调用方能流式消费；1/8 单档是因 1/2 与 1/4 需缩减 IDCT 族；多页独立入口是为避免既有调用方静默拿到第一页（D-16 的 DCT 缩放同理：声明一档就只做这一档） | ADR-019、M14 |
| D-18 | 缩放补全与 BigTIFF | JPEG 缩放扩到 2/4/8 三档（加 1 原尺寸共四档）；1/8 支持 4:2:0；BigTIFF 解码支持。动画编码与 BigTIFF 编码维持不做 | 4:2:0 是 ADR-019 的错误判定：1/8 时每块退化为一像素，按采样率分配平面即可，原实现每 MCU 每分量只读一块是缺陷。1/2 与 1/4 复用同一尺寸链只需补 N×N IDCT，归一化须与 N 无关（DC-only 恒为 DC/8，首次误用 √(2/N) 致相关性 0.499）。BigTIFF 用 TiffLayout 参数化，改动不触及像素路径。动画编码需帧差与时间轴模型，独立大工程，性价比明显低于前三项 | ADR-020、M15 |

原待定项 D-10（本库许可）已于 2026-11-20 定案 MIT、2026-12-06 复核确认，无剩余待决项。其余项已可执行。执行中若出现与裁决冲突的证据，按 `AGENTS.md` 的停止条件显式报告，不静默改判。

## 12. 进度口径

| 口径 | 定义 | 数据源 |
|---|---|---|
| 实现进度 | 已按任务完成的提交数除以总任务数（dropped 不计入分母）；以 git 提交与 `.ai/state.md` 记录为准 | `.ai/state.md` 的 phase |
| 验证完成度 | 验收命令或判据可执行且通过的任务数除以同口径分母；M1 至 M6 统一走 `bash tools/verify.sh --format <格式>`，非格式级任务用行内命令 | 阶段出口报告（`bench/reports/`）与 `.ai/state.md` |
| 里程碑 | M0 至 M6 逐项闭环，不按百分比折算 | `.ai/state.md` 的 phase 与「未决」 |

两栏分开陈述，不合并。时点数值不写死在本文件，以数据源列所指为准。
