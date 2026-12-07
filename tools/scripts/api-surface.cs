#!/usr/bin/env dotnet
// 公开 API 门禁入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/ApiSurface.cs

Tool.EnterRepo();
return ApiSurface.Run(args);
