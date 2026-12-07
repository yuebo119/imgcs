#!/usr/bin/env dotnet
// 架构不变量门禁入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/ArchInvariants.cs

Tool.EnterRepo();
return ArchInvariants.Run(args);
