#!/usr/bin/env dotnet
// 阈值表判定分布核对入口。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/ThresholdTally.cs

Tool.EnterRepo();
return ThresholdTally.Run(args);
