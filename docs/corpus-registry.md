# 语料登记

> 外部语料进仓库前必须登记本表，未登记的不得提交（`docs/compliance.md` 第 6 节）。
> 自行生成的语料登记生成参数即可复现，无需外部许可。

## 一、自行生成

生成器单一实现：`tests/ImgCs.TestKit/TestCorpus.cs`（`tools/ImgCs.CorpusGen` 与 `bench/ImgCs.Benchmarks` 共用，不复制逻辑）。
算法：SplitMix64；种子：`0xC0FFEE`；尺寸：1920×1080；像素形态：RGBA8。以下 SHA-256 由 `dotnet run -c Release --project bench/ImgCs.Benchmarks -- --selfcheck corpus` 输出，同种子可复现。

| 名称 | 形态 | SHA-256 | 用途 |
|---|---|---|---|
| `WhiteNoise` | 均匀白噪声 | `B9624C071BE2BAD10201261E02607825BCDF04B2C54745BD592120939DF339BD` | 最难压缩，熵编码路径上限 |
| `Gradient` | 连续梯度加种子相位扰动 | `1E685B73C3E3CF47840AACA9F9AE3E607307407BA34F9E6B45D8B5F77D5A921C` | 高空间冗余，向量化路径 |
| `UiLowEntropy` | 大面积同色加稀疏噪声块 | `A99C55602C6C74770AE647BB07DA0AEFB4A9F9C082D88C576126C631C35AEA1B` | 低熵路径，固定开销敏感 |
| `PhotoLike` | 低频大色块加行首噪声 | `14369E29AEB2622745923556AD30A1059EBABF995BE93A2CDD52AE3D3442722B` | 近似照片分布 |
| `TextLike` | 白底高频短笔画 | `17CA4B0048EF170F57B3CB509223CBE6E439291E159E1B2305BAE1A219478D1D` | 文档扫描型高频路径 |
| `MixedPanels` | 四分屏混合（白噪/照片状/文字状/梯度各 1/4） | `F452D5414B6678A6F0CF7232C285ABA3D68250F717E1BA81AE869BAD81FE1D8B` | 混合内容段权重均衡暴露（2026-11-29 入库，复核触发「新语料入库」；JPEG 三段与 VP8L 三子段同图压测，白噪面板覆盖普通像素密集区） |
| `cmyk_progressive_64.jpg` | 渐进式 CMYK JPEG 夹具（64×64，PIL 13.0.0 生成：CMYK 梯度 `(x*4 % 256, y*4 % 256, 128, 0)`，quality 90，progressive） | `e109d4df852484975e3c02c62ed07445a18dcdbc704b97454fccc9fa25960030` | 4 分量渐进解码测试（对照实现的编码器只产基线 CMYK；嵌入 `tests/ImgCs.Tests/TestData/Jpeg/`，ADR-033） |

六个 profile 对应 `docs/performance-plan.md` 2.1 的五类语料加混合形态（2026-11-29 入库）。`bench` 每个基准键跑这六类，判定取最差语料；混合形态单列不计入五类统计口径，worst 选取时与五类同权（argmax）。

### 一之二、跨项目分发测试集 v1（2026-11-19）

唯一性能基准（ADR-008）所用的可分发测试集，供基准项目侧采集基线，两侧同像素。

| 项 | 值 |
|---|---|
| 生成命令 | `dotnet run -c Release --project tools/ImgCs.CorpusGen -- --out bench/corpus-set/v1 --seed 0xBEEF --sizes 1920x1080,256x256,64x64 --png` |
| 种子 | `0xBEEF`（与基准矩阵 `MatrixRunner` 同种子同像素，区别于上表落盘批的 `0xC0FFEE`） |
| 尺寸 × 形态 | 1920×1080 / 256×256 / 64×64 各五形态，共 15 个 PNG（无损容器） |
| 校验 | manifest.json 含每文件像素 SHA-256 与 PNG 文件 SHA-256 双锚；生成时内嵌往返校验（本库编码 → 本库解码 → 与源逐字节比对）；确定性复跑双哈希一致（2026-11-19 验证） |
| 分发 | `bench/corpus-set/` 不入库（可再生产物），zip 交付；真源 = 本表生成参数 |

### 一之三、解码输入流集（2026-11-21）

| 项 | 值 |
|---|---|
| 生成命令 | `MATRIX_DUMP=bench/corpus/streams dotnet run -c Release --project bench/ImgCs.Benchmarks -- --matrix` |
| 结构 | `bench/corpus/streams/<格式>/<键>-<形态>.bin` + `manifest.json`（逐流字节与 SHA-256、产出参照名） |
| 消费 | `--matrix --from-streams`（哈希不符即失败）；本库编不出的流（JPEG-progressive）由诊断侧黑盒产出，manifest 记 reference |
| 入库 | 不入库（可再生产物，种子 0xBEEF 与参照版本锁定）；基线侧分发随 v2 分发集 |

### 一之四、能力验收语料（2026-12-08，ADR-035 批次 0.3）

| 项 | 值 |
|---|---|
| 生成命令 | `dotnet run -c Release --project tools/ImgCs.CorpusGen -- --capability --out <目录>` |
| 产物 | 15 个文件：`orient{3,6}.{jpg,png,webp}`（方向 3/6）、`icc.{png,jpg}`（RGB ICC profile）、`gray16.png`（16 位灰度）、`palette_trns.png`（64 色透明调色板）、`anim.gif`（3 帧）/`anim.png`（2 帧 APNG）/`anim.webp`（2 帧无损动画）、`truncated.jpg` 与 `empty.png`（负面语料） |
| 容器实现 | 图像由本库编码器写出（64×48 梯度语料）；方向块与 ICC 由 TestKit 的 `MetadataSamples`/`IccSample` 字节构造后插入，不依赖外部工具是否写元数据 |
| 校验 | 生成时内嵌读回自检：三类容器的方向读回等于写入值、ICC 读回非空、`BitsPerChannel == 16`、`HasAlpha == true`、三种动画帧数 3/2/2、两个负面语料 `TryReadInfo` 必须失败；任一项不符即非零退出 |
| 输出 | 每个文件的标准输出为 `文件名<TAB>字节数<TAB>SHA-256`，供按需登记 |
| 入库 | 不入库（可再生产物）；确定性已实测（两次运行 15 个哈希全同）。消费者侧测试可用同一命令生成后消费 |

## 二、外部语料（按需下载，不随仓库分发；本地路径 `tests/testdata/<格式>/<来源>/`）

> 2026-12-06 发布前审计裁决：全部外部语料移出仓库与 git 历史。理由是公开再分发第三方图片、人物照片与含个人信息的真实截图存在肖像权、隐私权与许可冲突风险。获取脚本 `tools/fetch-corpus.sh`，下载目录在 `.gitignore` 内；未下载时相关测试自动跳过。

| 名称 | 来源 URL | 版本或日期 | 校验 | 许可 | 用途 |
|---|---|---|---|---|---|
| PngSuite | `http://www.schaik.com/pngsuite/PngSuite-2017jul19.zip` | 2017-07-19 版 | 脚本生成 `manifest.txt`（176 个 PNG） | van Schaik 许可：任意目的使用、复制、修改、分发且免费用 | PNG 正确性与边界覆盖 |
| GB82（25 张 576×576 真实照片） | `https://github.com/imazen/codec-corpus`（稀疏 checkout，仅图片目录） | 获取日期见 manifest | 脚本生成 `manifest.json` | CC0-1.0 Universal（数据集标注；肖像权未在 CC0 覆盖范围） | 正确性对拍（`ExternalCorpusTests`）+ 性能观察 |
| GB82-SC（10 张真实截图） | 同上 | 同上 | 脚本生成 `manifest.json` | CC0-1.0 Universal（数据集标注；截图中的第三方通信、个人信息与 CC BY-SA 内容不在 CC0 覆盖范围） | 同上 |

登记规则：

1. 外部语料默认不入库；确需入库的必须许可明确、许可链可验证且不含个人信息，逐文件登记。
2. 只取需要的文件，不整包引入。
3. 每个文件单独一行，便于发布前逐项核对；成套数据集（同源同许可的规范测试套件）可整 suite 登一行，逐文件哈希由下载脚本生成的 manifest 承载（`docs/compliance.md` 第 6 节）。
4. 数据集目录以来源命名（gb82、pngsuite 等），格式层在上一层（png/）；许可文件与 manifest 随下载目录。

净室边界：`fetch-corpus.sh` 对 codec-corpus 只稀疏 checkout `gb82`、`gb82-sc` 图片目录，不取任何源码目录（NR-01/CR-02）。该仓库其余子集（QOI pngimg 为 CC BY-NC 禁商用、HEIC Nokia 一致性文件无明确许可）不引入。

## 三、按需下载的语料

外部语料统一通过 `dotnet tools/scripts/fetch-corpus.cs` 下载到 `tests/testdata/`（`.gitignore` 内），不入库。脚本记录 URL、许可与逐文件哈希，manifest 在下载目录内。当前登记项见第二节。
