#!/usr/bin/env dotnet
// 发布打包入口（release-process 4.2）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/Release.cs

Tool.EnterRepo();
return Release.Run(args);
