# bench/results 数据说明

本目录是性能采集的过程数据（判定基准另见 `bench/baselines/`，ADR-008）。每个 JSON 记录一批（同机同轮）的键级耗时与比值。

## 入库范围（2026-12-06 起）

| 类别 | 入库 | 理由 |
|---|---|---|
| 被 `perf-thresholds.md` 或文档引用的判定批 | 是 | 判定依据的证据链 |
| 每类最新两批（matrix、matrix3、各尺寸、external） | 是 | `compare-batches` 取相邻批 |
| 非矩阵命名的专项验证批（unified-api、extreme-redesign、webp-lossy、zlib-overhead、simd-width、crc-fold、baseline-raw） | 是 | 命名即结论，被 ADR 或交付记录引用 |
| 其余日常迭代批与 quick 批 | 否（`.gitignore` 覆盖，文件可重跑） | 公开仓库只保留证据批 |

新判定批需要入库时显式加：`git add -f bench/results/<文件名>`。

## 字段

| 字段 | 含义 |
|---|---|
| `width` / `height` | 采集分辨率；小尺寸批另有文件名段 |
| `keys[].key` | `格式-变体@分辨率`，与 `perf-thresholds.md` 的行对应 |
| `keys[].op` | `dec` 或 `enc` |
| `keys[].oursMs` | 本库耗时 |
| `keys[].refMs` | 对照侧耗时 |
| `keys[].ratio` | `oursMs / refMs` |
| `keys[].reference` | 本条对照侧标识（bench 树黑盒引用，见 `THIRD-PARTY-NOTICES.md`） |
| `keys[].sdcbMs` | 三侧批中第三方对照侧耗时，仅矩阵三侧批出现 |

## 对照版本口径

JSON 本身不记录包版本。每次采集的对照版本以当次提交的 `bench/Directory.Packages.props` 为准：

| 时间窗口 | ImageSharp | Sdcb.SimdCodecs |
|---|---|---|
| 2026-11-19 至 2026-12-02 | 3.1.12 | 2.0.0 |
| 2026-12-03 起 | 3.1.12 | 2.1.0 |

（版本切换点按 `bench/Directory.Packages.props` 的提交历史：2.0.0 于 2026-11-19 随 CPM 下沉引入，2.1.0 于 2026-12-03 升级。）

Sdcb 2.1 相对 2.0 只增加流式 I/O，不增加格式，键集不变。跨版本比较前先确认两条记录落在同一窗口，或重跑同批。

## 使用限制

1. 单批比值只对同批有效。跨批漂移可达数倍（见 `docs/performance-plan.md` 与 `.ai` 本地台账的噪声记录），不要拿不同批的绝对值相减。
2. `*-quick-*.json` 是快速迭代批，不入库。
3. 文件名时间戳是采集时刻；判定结论以 `perf-thresholds.md` 与 `bench/baselines/` 为准，不是本目录的原始值。
