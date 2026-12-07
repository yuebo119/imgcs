#!/usr/bin/env dotnet
// 发布说明提取入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/ReleaseNotes.cs

Tool.EnterRepo();
return ReleaseNotes.Run(args);
