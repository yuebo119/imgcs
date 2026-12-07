#!/usr/bin/env dotnet
// 文件规模门禁入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/FileSizeCheck.cs

Tool.EnterRepo();
return FileSizeCheck.Run(args);
