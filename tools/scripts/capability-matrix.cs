#!/usr/bin/env dotnet
// 能力矩阵生成与校验入口（ADR-022）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/CapabilityMatrix.cs

Tool.EnterRepo();
return CapabilityMatrix.Run(args);
