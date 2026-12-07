#!/usr/bin/env dotnet
// 冻结清单校验入口（ADR-027 §6）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/FreezeCheck.cs

Tool.EnterRepo();
return FreezeCheck.Run(args);
