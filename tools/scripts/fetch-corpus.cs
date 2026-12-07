#!/usr/bin/env dotnet
// 外部语料获取入口（corpus-registry 第二节）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/FetchCorpus.cs

Tool.EnterRepo();
return FetchCorpus.Run(args);
