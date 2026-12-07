#!/usr/bin/env dotnet
// 诊断代码门禁入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/DiagnosticGuard.cs

Tool.EnterRepo();
return DiagnosticGuard.Run(args);
