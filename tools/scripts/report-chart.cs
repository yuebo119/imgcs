#!/usr/bin/env dotnet
// 性能对比报告生成入口（三柱 + 三尺寸 + 观察矩阵 + CSV/Markdown 导出）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/ReportChart.cs

Tool.EnterRepo();
return ReportChart.Run(args);
