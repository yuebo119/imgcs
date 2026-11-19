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

五个 profile 对应 `docs/performance-plan.md` 2.1 的五类语料。`bench` 每个基准键跑这五类，判定取最差语料。

### 一之二、跨项目分发测试集 v1（2026-11-19）

唯一性能基准（ADR-008）所用的可分发测试集，供基准项目侧采集基线，两侧同像素。

| 项 | 值 |
|---|---|
| 生成命令 | `dotnet run -c Release --project tools/ImgCs.CorpusGen -- --out bench/corpus-set/v1 --seed 0xBEEF --sizes 1920x1080,256x256,64x64 --png` |
| 种子 | `0xBEEF`（与基准矩阵 `MatrixRunner` 同种子同像素，区别于上表落盘批的 `0xC0FFEE`） |
| 尺寸 × 形态 | 1920×1080 / 256×256 / 64×64 各五形态，共 15 个 PNG（无损容器） |
| 校验 | manifest.json 含每文件像素 SHA-256 与 PNG 文件 SHA-256 双锚；生成时内嵌往返校验（本库编码 → 本库解码 → 与源逐字节比对）；确定性复跑双哈希一致（2026-11-19 验证） |
| 分发 | `bench/corpus-set/` 不入库（可再生产物），zip 交付；真源 = 本表生成参数 |

## 二、外部语料

| 名称 | 来源 URL | 版本或日期 | SHA-256 | 许可 | 用途 |
|---|---|---|---|---|---|
| （待登记） | | | | | |

登记规则：

1. 许可必须明确允许再分发；不明确的一律不入库。
2. 只取需要的文件，不整包引入。
3. 每个文件单独一行，便于发布前逐项核对。

## 三、不入库的大语料

超过仓库体积上限的语料通过脚本下载，脚本记录 URL、校验和与许可，下载目录在 `.gitignore` 内。
