#!/usr/bin/env dotnet
// 内核登记表生成与校验入口（ADR-009 验证体系 V5）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/KernelIndex.cs

Tool.EnterRepo();
return KernelIndex.Run(args);
