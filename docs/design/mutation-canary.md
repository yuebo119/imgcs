# 门禁反向验证记录（M-05）

> 日期：2026-12-01
> 范围：分配、limits、池所有权、并行路径四类门禁。
> 方法：每次只注入一个坏实现，运行对应验收命令确认变红，然后立即恢复并复跑绿态。

## 结果

| 门禁 | 注入的坏实现 | 验收命令 | 观察结果 | 恢复后 |
|---|---|---|---|---|
| limits | `ImageLimits.IsValid` 改为恒返 `true` | `dotnet test --project tests/ImgCs.Tests/ImgCs.Tests.csproj -c Release --filter-class "*SanityTests*"` | 3 项失败：负数、超边长、超像素均被错误接受 | Release 全量 435 项通过 |
| 进程总分配 | `ImageCodec.TryDecodeInto` 每次新增 16 KB 分配 | `dotnet test --project tests/ImgCs.Tests/ImgCs.Tests.csproj -c Release --filter-class "*ProcessAllocationTests*"` | 子进程失败：16,912 B/次，超过 12,000 B 门限 | Release 全量 435 项通过 |
| DEBUG 池所有权 | 重复归还判断改为 `false && ...` | `dotnet test --project tests/ImgCs.Tests/ImgCs.Tests.csproj -c Debug --filter-class "*BufferPoolTests*"` | 重复归还与并发重复归还未报错，并引发后续重复租借失败 | DEBUG 池测试通过 |
| DEBUG 外来数组 | 未登记外来数组首次归还不写状态表 | `dotnet test --project tests/ImgCs.Tests/ImgCs.Tests.csproj -c Debug --filter-class "*BufferPoolTests*"` | `Return_ForeignArrayTwice_Throws` 失败：第二次归还未抛异常 | 登记 ForeignReturned 状态后顺序与并发重复归还测试均通过 |
| 并行路径 | `Parallel.For` 退化为普通 `for` | `dotnet run --project bench/ImgCs.Benchmarks/ImgCs.Benchmarks.csproj -c Release -- --selfcheck parallel` | 自检失败：2/4/8 度数均只观察到 1 个线程 | 并行自检通过，2/4/8 度数均观察到多线程 |
| 严格 limits | `DecodeContext.IsValid` 改为恒返 `true` | `dotnet test --project tests/ImgCs.Tests/ImgCs.Tests.csproj -c Release --filter-class "*DecodeOptionsFacadeTests*"` | 18 项失败：9 格式读头与解码均未拒绝严格尺寸上限 | 恢复后契约测试 42 项通过 |

> ADR-011 后 `DecodeContext` 已并入 `DecodeOptions`，严格限界由 `DecodeRequest.TryPrepare` 统一执行；本表保留注入当时的实体名称与观测计数。

## 结论

上述门禁都能检测对应的坏实现，不存在“测试永远通过”的空门禁。所有注入均已恢复，恢复后的 Release 全量测试、DEBUG 池测试、并行自检与严格 limits 契约测试均通过。
