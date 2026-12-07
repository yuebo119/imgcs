#!/usr/bin/env dotnet
// 批有效性核对入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/CompareBatches.cs

Tool.EnterRepo();
return CompareBatches.Run(args);
