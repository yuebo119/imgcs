#!/usr/bin/env dotnet
// 模糊测试入口（T-M1-11）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/Fuzz.cs

Tool.EnterRepo();
return Fuzz.Run(args);
