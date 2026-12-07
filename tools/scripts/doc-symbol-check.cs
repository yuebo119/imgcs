#!/usr/bin/env dotnet
// 文档符号存在性门禁入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/DocSymbolCheck.cs

Tool.EnterRepo();
return DocSymbolCheck.Run(args);
