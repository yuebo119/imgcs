#!/usr/bin/env dotnet
// README 性能概览图入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/ReadmePerfChart.cs

Tool.EnterRepo();
return ReadmePerfChart.Run(args);
