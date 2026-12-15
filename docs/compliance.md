# 净室与合规

> 本文件定义实现过程中允许接触什么、禁止接触什么，以及发布前必须完成的检查。
> 违反本文件的实现即使性能达标也不得合入。

## 1. 净室基本规则

| 编号 | 规则 |
|---|---|
| CR-01 | 只允许阅读公开格式规范正文与公开论文 |
| CR-02 | 不得打开任何参考实现的源码、头文件、生成代码、反编译输出、符号表、PDB |
| CR-03 | 不得用代码检索工具搜索参考实现的代码 |
| CR-04 | 不得把参考实现代码、常量表、注释粘贴进提示词、issue、`src/` 或文档 |
| CR-05 | 参考实现只作黑盒：调用公开 API，测量耗时，比对产物 |
| CR-06 | 实现与命名完全自主。注释只引规范章节号，不写"某库的做法" |
| CR-07 | 文档、注释、提交信息不写对照实现名称。允许出现的位置仅限：对照黑盒基础设施的包引用与用例标识（代码层面），即 bench 树工程（`ImgCs.Benchmarks`、`ImgCs.RefProbe`、`bench/Directory.Packages.props`）、`tools/scripts/Checks/FetchRefs.cs`（对照包按需下载脚本，含包名与版本）、根 `Directory.Build.targets`（对照包动态注入）、`tests/ImgCs.Tests` 的对拍引用（产测试流与期望值，只调公开 API）及其 `tests/Directory.Packages.props`、`tools/aot-probe/run.cs` 的探针标识；`THIRD-PARTY-NOTICES.md` 的许可声明；`docs/format-scope.md` 与 `docs/corpus-registry.md` 的语料来源登记；`docs/compliance.md` 第 5 节的专利排除清单；`tools/scripts/Checks/ReportChart.cs` 的一次性代称映射（项目A/项目B 与真实身份的对应，2026-11-21 项目负责人授权，只在报告与图表顶部出现一次）；`README.md` 性能节的对照代称映射标记区段（`<!-- name-scan: allowed start -->` 至 `<!-- name-scan: allowed end -->`，2026-12-06 项目负责人授权，只允许名称与版本的统一标注，其余 README 正文照常扫描）；`docs/decisions/ADR-035-reference-packages-fetch.md` 的对照包按需下载决策记录；`docs/compliance-log.md` 的违规事件记录（名称是被记录的对象）；`tools/forbidden-names.txt` 的名单自引用（检测器规则表，名称是被屏蔽的对象）。机械检查：`dotnet tools/scripts/name-scan.cs`（已接入 `dotnet tools/scripts/verify.cs`，扫描 `git log --all` 全历史正文与 `src/`、`docs/`、`tools/`、`perf-thresholds.md`、`perf-falsified-index.json` 正文；README 先剔除上述标记区段再扫描）。多对照性能呈现（性能文档与报告中的对照数据列）已于 2026-11-19 按 ADR-008 退役，唯一性能基准为 `bench/baselines/` 基线表 |

违反任一条的记录进 `docs/compliance-log.md`，并在当轮交付报告中披露。

### 1.1 代称表（写文档、注释、提交信息时直接用）

需要指向对照侧时，从下表取词，不要写库名。名称清单的单一事实源是 `tools/forbidden-names.txt`。

| 场景 | 代称 |
|---|---|
| 与基线或对照实现做耗时/体积比较 | 基线、对照实现、项目A、项目B（映射见报告图表顶部的一次性说明） |
| 用外部工具产位流或像素真值做分叉实验 | 外部真值解码器、真值工具 |
| 指某一类第三方实现（不特指某一个） | 对照库 |
| 指本项目自己的历史基线 | 基准项目 |

**两级机械载体**（缺一即漏）：

| 层 | 载体 | 时机 |
|---|---|---|
| 写时拦截 | `tools/githooks/commit-msg`（名单读 `tools/forbidden-names.txt`） | `git commit` 提交信息含名称即拒绝，提交不产生 |
| 事后全量 | `dotnet tools/scripts/name-scan.cs`（接入 `dotnet tools/scripts/verify.cs` 第 7 步） | 扫 `git log --all` 全历史正文与 `src/`、`docs/`、`tools/` 正文 |

钩子需一次性安装：`git config core.hooksPath tools/githooks`（`name-scan.cs` 会检查并提示未安装）。

## 2. 允许阅读的规范

| 格式 | 规范来源 |
|---|---|
| JPEG | ITU-T T.81（JPEG 基线）、T.83（无损 JPEG，若未来实施）、JFIF 规范 |
| PNG | ISO/IEC 15948、W3C PNG 规范、官方测试集说明文档 |
| GIF | GIF89a 规范 |
| BMP | Microsoft 位图格式文档 |
| TIFF | Adobe TIFF 6.0 规范 |
| WebP | Google WebP 容器与压缩规范 |
| QOI | QOI 格式规范文档 |
| TGA | Truevision TGA 规范 |
| PBM | Netpbm 格式规范 |

规范正文之外的教学文章、博客、问答站内容不视为规范。需要参考时只取其结论并用规范核对。

## 3. 禁开清单（按类别，不点名具体库）

| 类别 | 具体对象 |
|---|---|
| GPL / AGPL / SSPL 许可的任何实现 | 一律禁开，无例外 |
| 商业许可的图像库 | 禁开源码，只允许作为黑盒对照 |
| 参考实现的 NuGet 包内源码 | 禁开，只能引用二进制并调用公开 API |
| 反编译产物 | 禁开，包括字符串表与方法名表 |
| 对照实现的调试符号 | 禁开 |

## 4. 黑盒对照的操作边界

允许：

1. 调用对照实现的公开 API 解码与编码同一份语料。
2. 记录其耗时、分配、输出字节数与哈希。
3. 比较产物像素是否在容差内一致。

禁止：

1. 用调试器或采样器观察其内部调用栈并据此改写本库实现。
2. 读取其程序集的元数据、字符串表、资源表。
3. 把其输出文件当作实现参考反推内部结构。

采样归因只用于判断"哪一段慢"，不用于判断"它怎么实现"。任何采样结论只能推出"本段值得优化"，不能推出"照它那样写"。

## 5. 专利排除清单

以下方法不实现：

| 项 | 状态 |
|---|---|
| JPEG XS（ISO/IEC 21122） | 标准必要专利池，收费 |
| JPEG XL | 熵编码核心专利未决 |
| JPEG 2000 Part 2 及以后、HTJ2K | 只允许 Part 1 核心 |
| JPEG AI（ISO/IEC 6048） | 必要专利未逐件核实 |
| 按图像内容生成量化表（Guetzli、Jpegli 自适应死区、内容自适应 QTable） | 特定专利在有效期内 |
| 并行 Huffman 解码与并行 IDCT 的组合 | 特定司法辖区有在用专利 |

新增任何编码策略前先核对本表；不确定时按"暂不实现"处理并列入待裁决。

### 5.1 已实现格式的专利状态

第 5 节只列不做的方法。本节记录已实现格式的专利依据，供第三方审计对照。**本表是工程自评，不构成法律意见**；商业发行前建议由法务逐项复核。

| 格式或能力 | 规范来源 | 专利状态 | 依据强度 |
|---|---|---|---|
| JPEG 基线、渐进（Huffman 熵） | ITU-T T.81（1992）、JFIF | 历史专利池已在 2000 年代到期；Forgent US 4,698,672 于 2006-10 到期并停止执行；本库未实现算术编码（T.81 Annex D，IBM/AT&T/三菱专利） | 强：ITU 期刊 2020 作者注「All JPEG-1 patents have now expired」；未逐件 FTO |
| PNG | ISO/IEC 15948:2003、W3C PNG | 规范声明无已知必要专利；Third Edition 在 W3C RF 政策下 | 强：W3C PNG 2nd Edition 2003 声明「not aware of any royalty-bearing patents」 |
| GIF（LZW） | GIF89a | Unisys LZW 专利到期 | 强：Unisys 官方页 US 4,558,302 于 2003-06-20 到期，欧 2004-06-18 |
| TIFF（LZW、Deflate、PackBits） | TIFF 6.0（Adobe） | LZW 同上；Deflate 专利到期；PackBits 无已知专利 | 强：PKWARE US 5,051,745 于 2008-09-24 到期；LZW 同 GIF |
| WebP 有损（VP8） | RFC 6386、WebP 容器规范 | WebM bitstream license 免费不可撤销；MPEG LA 与 11 家持有人 2013-03 协议授权 Google 向任何 VP8 实现者再许可；Nokia 诉 VP8 于曼海姆地方法院 2013-08-05（7 O 201/12）败诉。VP8 Patent Cross-License 要求使用者回授自身 VP8 必要专利并承诺不起诉其他许可方 | 强但有条件：ADR-026 记有许可条款与案号；回授与不起诉条款须在使用与再许可时遵守 |
| WebP 无损（VP8L） | RFC 9649 | 可能涉及仍在有效期内的第三方专利；公开声明对独立实现的覆盖存在不确定性；无公开诉讼 | 不足：商业发行前须法务复核；处置见 ADR-028 |
| 编码器优化（RD、trellis、分段量化、率控制） | 各格式规范之外的本库实现技术 | 部分实现技术可能涉及第三方专利，不属于格式必要专利；RDO 与 lambda 的核心专利已过期；2026-12-08 实现块内上下文 DP（16 系数 × 4 状态、含 EOB 回溯），非跨块或全帧联合 trellis | 中：商业发行前须法务复核 |
| BMP、TGA、PBM、QOI | 各自公开规范 | 无压缩算法专利 | 中：公开规范，未逐项 FTO |
| ICO、CUR、ANI | ICONDIR/DIB、RIFF ACON 公开规范 | 无专利问题（ADR-012） | 中 |
| EXR（NONE/RLE/ZIPS/ZIP） | OpenEXR 规范（ILM，BSD-3-Clause） | BSD-3-Clause 覆盖实现；只做上述四种压缩，PIZ/B44/DWA 与 tiled/deep/multipart 显式拒绝 | 中偏强：规避专利压缩方法 |
| 重采样、滤镜、Wu 量化、Floyd-Steinberg 抖动 | ADR-016、ADR-017 | 公开论文或已进入公有领域的算法 | 中：未逐项 FTO |
| 动画容器写出（GIF 循环扩展、APNG acTL/fcTL/fdAT、WebP ANIM/ANMF） | GIF89a、ISO/IEC 15948、WebP 容器规范 | 容器语法属规范正文，无新增算法专利；复用各格式既有的 LZW/VP8/VP8L 编码路径 | 中：与对应格式同源（见上表 GIF/PNG/WebP 行） |

维护规则：新增格式或新增编码策略时同步本表，并在提交信息注明查表结论与本表行号；依据强度标「强」的项须附具体条款、案号或官方声明；标「不足」或「不确定」的项在正式商业发行前必须由法务复核。本表是工程自评，不构成法律意见。

## 6. 语料登记

外部语料进仓库前必须登记：

| 字段 | 说明 |
|---|---|
| 名称与来源 URL | 原始出处 |
| 版本或获取日期 | 可复现 |
| 校验和 | SHA-256 |
| 许可 | 明确允许再分发与衍生的条款 |
| 用途 | 正确性 / 性能 / 两者 |

登记表在 `docs/corpus-registry.md`，未登记的语料不得提交。成套数据集（同源同许可的规范测试套件，如 PngSuite）可整 suite 登一行，逐文件哈希以随库 manifest 文件承载；不入库的大语料（脚本下载）逐文件哈希记在下载目录的 manifest 中，登记行注明获取脚本。

自行生成的语料登记生成参数（算法、种子、尺寸、参数），保证任何人可复现同一份字节。

## 7. 发布前检查

| 检查 | 方式 |
|---|---|
| 源码无参考实现痕迹 | 检索源码与注释中的外部库名、文件名、函数名、内部类型名 |
| 常量表可追溯 | 每个查表必须能指向规范章节或本库自行推导的公式 |
| 语料全部登记 | 对照 `docs/corpus-registry.md` 逐项核 |
| 许可文件完整 | `THIRD-PARTY-NOTICES.md` 覆盖全部对照实现与测试数据 |
| 专利清单复核 | 第 5 节逐项再过一遍 |
| 相似性审查 | 已完成（2026-12-06，隔离只读审查）：四路抽样 37 对文件（JPEG 10、PNG/WebP 12、其余格式 15），PNG/WebP 子集另做 52 个本库文件对 31 个参考文件的标识符 4-gram 比对（最大 Jaccard 0.010、containment 0.156）；结论为未发现复制迹象。残余点：JPEG 5 条通用技巧可解释；GIF LZW 骨架弱相似，有连续自研优化记录（BL-99/BL-100）；两处注释已修正。审查未做法律实质相似性分析，未固定参考实现版本 |
| git 历史名称清理 | 已完成（2026-11-19）：filter-branch 重写 79 提交，历史 blob 中基准项目真名 13 处全部替换为代称，新链 `git log --all -S` 与全 blob grep 终扫零命中；备份 bundle 已于 2026-11-20 经项目负责人授权删除（删除前新链 fsck 与全量测试多轮验证）。**补充清理（2026-11-22）**：提交信息中的对照实现名称 34 个提交、56 处（11-19 起写入，11-19 那次清理只覆盖基准项目真名，未覆盖对照实现名）经项目负责人授权重写，从 `18cb466` 重写至 HEAD 共 168 个提交，重写后名称扫描 0 命中；备份 bundle 在仓库外（路径记于项目本地记录，不随仓库分发）。两次清理均已闭环 |
| 本库许可 | 已定案（2026-11-20，D-10 关闭）：MIT，全文见仓库根 `LICENSE`；审查索引备于 `bench/reports/similarity-review-index-2026-11-20.md`（审查已于 2026-12-06 完成，见上表相似性审查行） |
