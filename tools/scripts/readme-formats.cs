#!/usr/bin/env dotnet
// README 格式清单一致性门禁：README 两处清单与 docs/capability-matrix.md 对照。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/ReadmeFormats.cs

Tool.EnterRepo();
return ReadmeFormats.Run(args);
