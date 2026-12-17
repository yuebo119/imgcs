#!/usr/bin/env dotnet
// 对照实现包按需下载入口（CR-07：对照黑盒基础设施）。
// 两个对照包不写在工程文件与 CPM 中，由本脚本从 api.nuget.org 下载到 .refs/nupkgs/（.gitignore 内），
// 并生成 .refs/refs.props 供根 Directory.Build.targets 在还原阶段动态注入 PackageReference。
// 用法：dotnet tools/scripts/fetch-refs.cs
#:property PublishAot=false
// tools/Directory.Build.props 将工具工程固定为 x64；本脚本在五平台 CI 的还原阶段运行，
// ARM64 runner 无法加载 x64 程序集，故显式覆盖为 AnyCPU。
#:property PlatformTarget=AnyCPU
#:include Shared/*.cs
#:include Checks/FetchRefs.cs

Tool.EnterRepo();
return FetchRefs.Run(args);
