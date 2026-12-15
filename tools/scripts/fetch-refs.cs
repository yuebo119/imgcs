#!/usr/bin/env dotnet
// 对照实现包按需下载入口（CR-07：对照黑盒基础设施）。
// 两个对照包不写在工程文件与 CPM 中，由本脚本从 api.nuget.org 下载到 .refs/nupkgs/（.gitignore 内），
// 并生成 .refs/refs.props 供根 Directory.Build.targets 在还原阶段动态注入 PackageReference。
// 用法：dotnet tools/scripts/fetch-refs.cs
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/FetchRefs.cs

Tool.EnterRepo();
return FetchRefs.Run(args);
