# 发布流程

> 适用范围：`ImgCs`、`ImgCs.Abstractions`、`ImgCs.Imaging` 三个 NuGet 包的版本发布。
> 版本号单一事实源是 [Directory.Build.props](../Directory.Build.props)；本文件只规定动作与判据，不重复版本值。

## 1. 原则

| 原则 | 落地方式 |
|---|---|
| 发布提交可追溯 | 包内 nuspec 的 `RepositoryCommit` 必须等于发布提交；打包在提交之后执行 |
| 门禁先于产物 | `tools/scripts/verify.cs` 全量通过后才允许打包；任一 FAIL 停止发布 |
| 外发需显式授权 | tag 推送、NuGet 上传、Release 发布都单独确认，不因「继续」等泛化指令自动执行 |
| 产物可校验 | 每个版本目录附 `SHA256SUMS`；上传后按哈希复核 |
| 历史不重写 | tag 与已发布包只增不改；撤回走 unlist，不删包、不删 tag、不 force push |

## 2. 版本号

SemVer 2.0，当前处于 `0.x`：

| 变更类型 | 版本位 | 例子 |
|---|---|---|
| 不兼容的公开 API 或行为变更 | `0.MINOR.0` | 0.1.0 → 0.2.0 |
| 向后兼容的新功能 | `0.MINOR.0` | 0.2.0 → 0.3.0 |
| 向后兼容的缺陷修复 | `0.MINOR.PATCH` | 0.3.0 → 0.3.1 |
| 预发布 | 后缀 | `0.4.0-rc.1` |

只改 `Directory.Build.props` 的 `Version`、`AssemblyVersion`、`FileVersion` 三处，三者保持同源。程序集绑定版本在 1.0 之前保持 `0.x.0.0`，补丁版不改 `AssemblyVersion`。

## 3. 发布前检查

按顺序执行，任一项不满足即停止：

1. 工作树干净，`git status` 无未提交改动；当前分支为 `main`。
2. `CHANGELOG.md` 的「未发布」节已改写为目标版本标题与日期；条目按使用者可感知的变化表述。
3. 公开 API 变更已更新 `PublicAPI.*.txt` 与 `tools/api-surface-baseline.json`；`dotnet build -c Release` 零警告。
4. `dotnet tools/scripts/verify.cs` 全量通过。允许 SKIP 的只有环境依赖项（如缺 MSVC 的 AOT 链接），记录在发布说明中。
5. `dotnet tools/scripts/freeze-check.cs --check` 通过。改过冻结文件（README、架构、格式矩阵、门禁基线）时先 `--write` 重生成清单并单独提交。
6. `dotnet tools/scripts/name-scan.cs` 零命中。
7. 消费者探针可在仓库外安装上一版本并完成一次解码（发布后对新版本复跑，见第 7 节）。

## 4. 发布步骤

以下命令在仓库根目录执行，`$V` 为目标版本，如 `0.2.0`。

### 4.1 提交版本与日志

```bash
# 1) 改版本号（三处同源）
# 2) CHANGELOG：「未发布」→「## v$V（YYYY-MM-DD）」，并新开空的「未发布」
git add Directory.Build.props CHANGELOG.md README.md
git commit -m "chore：发布 v$V"
```

发布提交必须是普通提交，不 amend、不 rebase。提交后记下完整哈希，包内 `RepositoryCommit` 由该提交生成。

### 4.2 打包与校验

```bash
dotnet tools/scripts/release.cs --version $V
```

脚本依次完成：干净检查 → Release 构建 → 测试 → `verify` → `freeze-check` → `pack-check` → `dotnet pack` 到 `artifacts/v$V/` → 生成 `SHA256SUMS`。脚本不提交、不打 tag、不上传。

产物必须恰好三个：

```
artifacts/v$V/ImgCs.$V.nupkg
artifacts/v$V/ImgCs.Abstractions.$V.nupkg
artifacts/v$V/ImgCs.Imaging.$V.nupkg
artifacts/v$V/SHA256SUMS
```

### 4.3 打 tag

```bash
git tag -a v$V -m "v$V"
```

annotated tag，指向 4.1 的发布提交。核对 `git rev-list -n1 v$V` 等于该提交。

### 4.4 外发（逐项授权）

| 动作 | 命令 | 授权 |
|---|---|---|
| 推送提交与 tag | `git push origin main --follow-tags` | 单独确认 |
| 上传契约包 | `dotnet nuget push artifacts/v$V/ImgCs.Abstractions.$V.nupkg --api-key … --source https://api.nuget.org/v3/index.json` | 单独确认 |
| 上传处理包 | 同上，`ImgCs.Imaging` | 单独确认 |
| 上传入口包 | 同上，`ImgCs` | 单独确认 |
| 创建 Release | `gh release create v$V --notes-file docs/releases/v$V.md artifacts/v$V/*` | 单独确认 |

上传顺序固定为 `Abstractions` → `Imaging` → `ImgCs`，保证消费者 restore 时依赖已存在。API key 只从环境变量读取，不写入命令历史、不写入仓库。

### 4.5 上传后核对

1. NuGet 页面三个包的版本、README、许可与依赖关系正确。
2. `SHA256SUMS` 与下载产物一致。
3. 仓库外新建探针工程，使用隔离包目录安装刚上传的版本，跑一次解码与一次编码：

```bash
NUGET_PACKAGES=/tmp/imgcs-probe dotnet add package ImgCs --version $V
```

### 4.6 GitHub Actions 自动发布（可选路径）

推送 `v*` tag 或手动触发 `Release` 工作流后，4.2 至 4.4 的验证、打包、上传由 CI 执行：

| 环节 | 工作流 | 说明 |
|---|---|---|
| 验证 | `.github/workflows/verify.yml` | 与 PR 同一套：构建、五个目标（linux-x64/arm64、win-x64、osx-x64/arm64）在 .NET 11 官方最低支持系统上的全量测试、五平台 Native AOT 探针（Ubuntu 22.04、Windows Server 2022、macOS 15，各自原生 runner）、全部仓库门禁、arm64 交叉构建。跳过 `eps-perf-check`（依赖本机私有脚本） |
| 审批 | `environment: production` | 发布前在 GitHub Actions 页面等待 `yuebo119` 批准；未批准不执行 |
| 版本校验 | `release.yml` | tag 名（或 dispatch 输入）必须等于 `Directory.Build.props` 的 `<Version>` |
| 打包 | `release.yml` | 三个入口包；`package-verify.cs` 校验版本、README/LICENSE 投递与 nuspec 的 `RepositoryCommit` 等于发布提交 |
| NuGet 上传 | `release.yml` | 优先 Trusted Publishing（`production` environment secret `NUGET_USER`，OIDC 换短效密钥）；否则回退 `NUGET_API_KEY`；两者都无则跳过并留 notice |
| GitHub Release | `release.yml` | `tools/scripts/release-notes.cs` 从 CHANGELOG 提取版本节作为正文，附三个 nupkg |

前置配置（仓库外，仅一次）：

1. `Settings → Environments → production` 已配置 required reviewer `yuebo119`（API 已创建）。
2. NuGet 凭据二选一：`production` environment secret `NUGET_USER`（nuget.org 用户名，配合 nuget.org 的 Trusted Publishing policy：owner `yuebo119`、repo `imgcs`、workflow `release.yml`、environment `production`），或 `NUGET_API_KEY`。
3. 若用 Trusted Publishing，`release.yml` 的 `id-token: write` 权限已就位，无需额外配置。

自动路径不替代 4.1 的发布提交与 tag：tag 仍由人工创建并推送，推送时按 4.4 单独授权。自动路径执行后按 4.5 核对。

## 5. 发布说明

每个版本一份，路径 `docs/releases/v$V.md`，随发布提交入库。正文只写本版独有的内容，结构固定：

1. 一句话定位本版本。
2. 变化摘要，按「新功能」「优化」「问题修复」三节，条目写使用者可见的变化。
3. 升级注意事项与迁移对照（有不兼容项时）。

各版本相同的说明不在发布说明中重复：

| 内容 | 维护位置 |
|---|---|
| 安装命令、格式支持、已知限制 | `README.md`、`docs/format-scope.md` |
| 验证方式 | `tools/scripts/verify.cs`、`.github/workflows/verify.yml` |
| 许可与专利声明 | `LICENSE`、`docs/compliance.md` |
| 产物校验和 | Release 附件 `SHA256SUMS` |

本版特有的新增限制（跨版本不成立的）才写入发布说明。`CHANGELOG.md` 是长期累积的简版；`docs/releases/v$V.md` 面向本次发布，可多出迁移表与升级注意事项。

## 6. 撤回与修复

| 情形 | 动作 |
|---|---|
| 包已上传但发现缺陷 | 在 NuGet 上 unlist 该版本；发布补丁版；不删除已上传包 |
| tag 打错（未推送） | 本地删除 tag 后重打；已推送的 tag 不移动 |
| 发布提交含缺陷 | 新增修复提交与补丁版本；不 amend、不 force push |
| 产物哈希不符 | 停止发布，重新打包并在发布说明记录原因 |

## 7. 禁止事项

- 不在脏工作树上打包，不用 `--no-build` 打包未经本轮构建的产物。
- 不以 `--no-verify` 绕过提交门禁发版。
- 不把 `.nupkg`、API key、`artifacts/` 提交进仓库（`.gitignore` 已覆盖）。
- 不在发布说明或包元数据中写对照实现名称（NR-06）。
- 不自行合并 PR、不自行推送 tag、不自行调用 NuGet 上传；三项都需用户对具体动作授权。
