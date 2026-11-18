# imgcs

一个从零实现的 C# 图像编解码库，首版支持 9 种格式，目标是在同机同语料下不慢于公开的最快托管实现。

## 项目定位

| 项 | 内容 |
|---|---|
| 语言与运行时 | C# / .NET 11（`net11.0`） |
| 首版格式 | JPEG、PNG、GIF、BMP、TIFF、WebP、QOI、TGA、PBM |
| 性能目标 | 每个格式每个操作都有明确的对照实现与验收线 |
| 实现方式 | 净室：只读公开规范，不打开任何参考实现源码 |
| 验收方式 | 无损格式逐字节对拍；有损格式按重建精度判据；性能同轮多实现对比 |
| 当前状态 | 9 格式解码与 8 格式编码功能完成；231 项测试全绿；**性能与体积验收线尚未达成**，见 [bench/reports/m5-exit-2026-11-19.md](bench/reports/m5-exit-2026-11-19.md) |

## 文档阅读顺序

| # | 文档 | 回答什么 |
|---|---|---|
| 1 | [docs/requirements.md](docs/requirements.md) | 要做什么、做到什么程度算完成 |
| 2 | [docs/format-scope.md](docs/format-scope.md) | 9 个格式各自支持到什么能力边界 |
| 3 | [docs/architecture.md](docs/architecture.md) | 代码怎么分层、数据怎么流、内存怎么管 |
| 4 | [docs/performance-plan.md](docs/performance-plan.md) | 性能怎么测、怎么比、什么时候停 |
| 5 | [docs/compliance.md](docs/compliance.md) | 哪些不能看、哪些不能实现、语料怎么来的 |
| 6 | [docs/decisions/](docs/decisions/) | 每个架构选择当时的理由与放弃的选项 |
| 7 | [docs/task-plan.md](docs/task-plan.md) | 执行入口：59 项任务、依赖、验收命令与裁决记录 |
| 8 | [AGENTS.md](AGENTS.md) | 在本仓库工作时每次会话必须遵守的规则 |

## 目录约定

```
imgcs/
├── src/                      # 库代码（分层见 docs/architecture.md）
├── tests/                    # 单元与行为测试
├── bench/                    # 基准工程与语料
│   ├── ImgCs.Benchmarks/     # 基准用例
│   ├── results/              # 数据真源（入库）
│   ├── reports/              # 结论报告（不入库）
│   └── logs/                 # 过程日志（不入库）
├── docs/                     # 方案与需求文档
├── .ai/                      # 项目状态与性能台账
└── tools/                    # 语料生成、报告渲染等脚本
```

## 起步状态

当前仓库处于立项完成、待开工状态：需求、范围、架构、性能与合规五份文档已定稿，任务清单已拆到可执行粒度，代码尚未开始。开工第一步是按 `docs/task-plan.md` 执行 M0（T-M0-01 起），不是写业务代码。
