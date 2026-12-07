#!/usr/bin/env dotnet
// 命名与职责门禁入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/NamingCheck.cs

Tool.EnterRepo();
return NamingCheck.Run(args);
