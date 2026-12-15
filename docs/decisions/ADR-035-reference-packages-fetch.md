# ADR-035：对照实现包按需下载与动态注入

- 状态：已采纳（2026-12-16）
- 决策人：项目负责人
- 关联：`docs/decisions/ADR-004-measurement.md`、`docs/compliance.md` CR-07

## 背景

对照实现包（基准对照与测试对拍使用的两个黑盒库）此前以 `PackageReference` 与中央包版本管理（CPM）的形式写在工程文件与 `Directory.Packages.props` 中，包名与版本随源码上传。项目要求这两个包不随源码上传包引用与版本，改为构建前从 NuGet 临时下载。

## 决策

1. 从 `bench/ImgCs.Benchmarks`、`bench/ImgCs.RefProbe`、`tests/ImgCs.Tests` 三个工程移除两包的 `PackageReference`，从 `bench/Directory.Packages.props`、`tests/Directory.Packages.props` 移除两包的 `PackageVersion`。
2. 新增 `tools/scripts/fetch-refs.cs`（下载脚本，版本锁定在脚本常量）与 `tools/scripts/Checks/FetchRefs.cs`：构建前从 `api.nuget.org` 下载 nupkg 到 `.refs/nupkgs/`（`.gitignore` 内，不入库），生成 `.refs/manifest.json`（包 ID、版本、SHA-256）与 `.refs/refs.props`（注入清单）。
3. 新增根 `Directory.Build.targets`：还原前导入 `.refs/refs.props`，仅对 `ReferenceGroup` 非空的工程（bench 树与 `tests/ImgCs.Tests`，由根 `Directory.Build.props` 按路径判定）注入 `PackageVersion` 与 `PackageReference`，`Source` 指向 `.refs/nupkgs`。清单缺失时报错并提示运行下载脚本。
4. `tools/scripts/Checks/Verify.cs` 在构建步骤前运行下载脚本；`.github/workflows/verify.yml` 与 `release.yml` 在各自 `dotnet restore` 前增加下载步骤。

## 理由

1. 包引用与版本不再随源码上传，源码树只保留下载与注入机制。
2. 保留 NuGet 的依赖解析、传递依赖与版本锁定能力，避免裸 dll 引用的依赖管理负担。
3. 版本锁定集中在下载脚本，与 ADR-004「对照实现版本可追溯」的要求一致。
4. 黑盒边界不变：仍只调用公开 API，包不进产品包。

## 放弃的选项

| 选项 | 放弃理由 |
|---|---|
| 本地裸 dll 引用（解压 nupkg 后直接 `<Reference>`） | 需自行处理传递依赖与运行时复制，偏离 NuGet 还原机制 |
| 保留静态 `PackageReference` 与 CPM 声明 | 包名与版本随源码上传，不符合要求 |
| 构建时用 `dotnet nuget` 命令下载并改 `RestoreSources` | 仍需在工程或配置中声明包，未消除源码中的引用 |

## 后果

- 构建、测试、基准与 CI 在还原前必须先运行 `dotnet tools/scripts/fetch-refs.cs`；离线环境需预置 `.refs/`。
- `.refs/` 被 `.gitignore` 忽略，不入库。
- 对照包版本升级只改 `tools/scripts/Checks/FetchRefs.cs` 常量，需按 ADR-004 同批重测相关基准键。
- 名称扫描白名单补充 `tools/scripts/Checks/FetchRefs.cs` 与根 `Directory.Build.targets`（CR-07 允许位置）。

## 检查方式

- `dotnet tools/scripts/fetch-refs.cs` 后 `dotnet build ImgCs.slnx -c Release` 与 `dotnet list ImgCs.slnx package` 确认两包由动态注入解析到锁定版本。
- `dotnet tools/scripts/verify.cs` 的「对照包下载（fetch-refs）」步骤与后续构建、测试、bench 自检全绿。
