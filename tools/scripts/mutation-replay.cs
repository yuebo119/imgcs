#!/usr/bin/env dotnet
// 变异回放入口（O-24 / T-V03）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/MutationReplay.cs

Tool.EnterRepo();
return MutationReplay.Run(args);
