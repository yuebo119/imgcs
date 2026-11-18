# 第三方声明

> 本库本体只依赖 BCL。本文件记录基准工程引用的对照实现与外部测试数据的许可。
> 每项在接入时核对官方许可原文后填写，未核对前标「待核对」不得发布。

## 一、对照实现（仅基准工程引用）

| 包或库 | 用途 | 许可 | 核对状态 |
|---|---|---|---|
| SixLabors.ImageSharp 3.1.12 | 基准对照（仅基准工程引用） | Six Labors Split License 1.0（2022-06）；随包 `LICENSE` 原文 | 已核对：包内 LICENSE 文件；仅用于基准工程，不随库分发 |
| Sdcb.SimdCodecs 2.0.0 | 基准对照（仅基准工程引用） | MIT；其 README 声明源自 SharpAstro/Codecs（Unlicense） | 已核对：`sdcb.simdcodecs.nuspec` 的 `license type="expression"` 与 README |
| libjpeg-turbo | 首版未使用（对照统一走托管实现） | — | 不适用；若后续接入需重新核对 |

对照实现只通过公开 API 调用，不链接其源码，不复制其代码。

## 二、外部测试数据

| 数据 | 来源 | 许可 | 核对状态 |
|---|---|---|---|
| 合成语料（五种 profile） | 本库 `TestKit` 确定性生成器 | 自有，无第三方权利 | 已核对；哈希见 `docs/corpus-registry.md` |
| PNG 官方测试集 | 首版未引入 | — | 不适用 |
| libjpeg-turbo 测试图集 | 首版未引入 | — | 不适用 |
| libtiff 测试图集 | 首版未引入 | — | 不适用 |
| libwebp 测试图集 | 首版未引入 | — | 不适用 |

## 三、本库自身

| 项 | 状态 |
|---|---|
| 本库许可 | 【待定：项目完成后由项目负责人确定；未定不发布（`docs/task-plan.md` D-10）】 |

## 四、发布前检查

1. 第一条每项许可已核对并附链接。
2. 第二条每项在 `docs/corpus-registry.md` 有对应登记行。
3. 本文件随每次新增对照实现或语料同步更新。
