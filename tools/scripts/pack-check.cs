#!/usr/bin/env dotnet
// 包面门禁入口（O-23 / F-4）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/PackCheck.cs

Tool.EnterRepo();
return PackCheck.Run(args);
