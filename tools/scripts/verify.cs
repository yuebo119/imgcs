#!/usr/bin/env dotnet
// 验证入口（T-M0-14）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/AotEnvironment.cs
#:include Checks/Verify.cs

Tool.EnterRepo();
return Verify.Run(args);
