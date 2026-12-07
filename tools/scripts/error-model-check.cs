#!/usr/bin/env dotnet
// 错误模型一致性门禁入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/ErrorModelCheck.cs

Tool.EnterRepo();
return ErrorModelCheck.Run(args);
