#!/usr/bin/env dotnet
// NR-06 名称扫描入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/NameScan.cs

Tool.EnterRepo();
return NameScan.Run(args);
