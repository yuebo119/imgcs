#!/usr/bin/env dotnet
// 发布产物校验入口（release-process 4.2）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/PackageVerify.cs

Tool.EnterRepo();
return PackageVerify.Run(args);
