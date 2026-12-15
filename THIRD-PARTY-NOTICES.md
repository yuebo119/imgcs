# 第三方声明

> 本库本体只依赖 BCL。本文件记录对照黑盒基础设施（bench 树基准工程、tests 对拍、AOT 探针脚本）引用的对照实现与外部测试数据的许可。
> 每项在接入时核对官方许可原文后填写，未核对前标「待核对」不得发布。

## 一、对照实现（对照黑盒基础设施引用）

| 包或库 | 用途 | 许可 | 核对状态 |
|---|---|---|---|
| SixLabors.ImageSharp 3.1.12 | 基准对照与测试对拍（bench 树工程与 `tests/ImgCs.Tests` 使用；由 `tools/scripts/fetch-refs.cs` 构建前按需下载，不随源码上传包引用与版本） | Six Labors Split License 1.0（2022-06）：满足任一条件（开源/Source Available 项目使用；年收入 <100 万美元实体；非营利组织）时按 Apache 2.0 授予，本仓库当前满足；随包 `LICENSE` 原文 | 已核对：包内 LICENSE 文件；仅黑盒调用公开 API，不随库分发；商业化收入过阈值前需复核授予分支 |
| Sdcb.SimdCodecs 2.1.0 | 基准对照与测试对拍（bench 树工程与 `tests/ImgCs.Tests` 使用；由 `tools/scripts/fetch-refs.cs` 构建前按需下载，不随源码上传包引用与版本） | MIT；其 README 声明源自 SharpAstro/Codecs（Unlicense） | 已核对：`sdcb.simdcodecs.nuspec` 的 `license type="expression"` 与 README（2.1.0 包内原文，2026-12-06 复核） |
| TinyEXR.NET 1.3.0 | 测试侧 EXR 黑盒对拍（`tests/ImgCs.Tests` 引用；产/解 EXR 流作互操作 oracle） | MIT（原始托管代码）；随包 `THIRD-PARTY-NOTICES` 含 V3 codec 移植的 BSD-3-Clause/BSD-2-Clause | 已核对：包内 `LICENSE` 与 README「License」节；仅测试引用，不随库分发 |
| libjpeg-turbo | 首版未使用（对照统一走托管实现） | — | 不适用；若后续接入需重新核对 |
| Pillow 13.0.0（内置 libwebp 1.6.0） | **开发期真值工具，非构建或运行时依赖**：把同一份源 RGBA 编码成 WebP 有损流、把 WebP 流解码成原始像素作为 PSNR 真值，供 `bench/ImgCs.Benchmarks` 的取证内核读取 | Pillow：MIT-CMU；libwebp：BSD-3-Clause | 已核对：wheel 内 `dist-info/METADATA` 的 `License-Expression: MIT-CMU`、`dist-info/licenses/LICENSE`，以及 `dist-info/sboms/pillow-13.0.0.cdx.json` 列出 `PIL._webp` 13.0.0（MIT-CMU）与 `libwebp` 1.6.0（BSD-3-Clause）；版本由 `PIL.__version__` 与 `PIL.features.version('webp')` 实测 |

对照实现只通过公开 API 调用，不链接其源码，不复制其代码。

Pillow 的取证产物（`tmp/grad-pillow.webp`、`tmp/grad-complex-libwebp.webp`、`tmp/grad-pillow-ref.raw` 等）**不入库**：`tmp/` 被忽略，仓库只保留读取它们的诊断内核。这些内核因此无法在干净检出上独立复现，属本地取证手段，结论以写入 `docs/`、`perf-thresholds.md` 与 ADR 的数字为准。

## 二、外部测试数据

| 数据 | 来源 | 许可 | 核对状态 |
|---|---|---|---|
| 合成语料（五种 profile） | 本库 `TestKit` 确定性生成器 | 自有，无第三方权利 | 已核对；哈希见 `docs/corpus-registry.md` |
| PngSuite（176 个 PNG） | schaik.com 2017-07-19 版，按需下载（`dotnet tools/scripts/fetch-corpus.cs`），不随库分发 | van Schaik 许可：任意目的使用、复制、修改、分发且免费用 | 已核对：官网 `PngSuite.LICENSE` 原文；下载后随附 |
| GB82（25 张照片）+ GB82-SC（10 张截图） | codec-corpus 仓库 CC0 子集，按需下载（`dotnet tools/scripts/fetch-corpus.cs`），不随库分发 | CC0-1.0 Universal（数据集标注；含人物照片与真实截图，肖像权、隐私权与截图内 CC BY-SA 内容不在 CC0 覆盖范围） | 已核对：随数据集 LICENSE 原文；2026-12-06 发布前审计确认存在第三方个人信息与许可冲突，已移出仓库与 git 历史 |
| libjpeg-turbo 测试图集 | 首版未引入 | — | 不适用 |
| libtiff 测试图集 | 首版未引入 | — | 不适用 |
| libwebp 测试图集 | 首版未引入 | — | 不适用 |

## 三、本库自身

| 项 | 状态 |
|---|---|
| 本库许可 | MIT（2026-11-20 项目负责人定案，D-10 关闭；许可证全文见仓库根 `LICENSE`，版权行 SuperLee） |

## 四、发布前检查

1. 第一条每项许可已核对并附链接。
2. 第二条每项在 `docs/corpus-registry.md` 有对应登记行。
3. 本文件随每次新增对照实现或语料同步更新。
