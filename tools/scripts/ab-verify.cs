#!/usr/bin/env dotnet
// 优化验证一条命令入口（ADR-009 决策 5）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/AbVerify.cs

Tool.EnterRepo();
return AbVerify.Run(args);
