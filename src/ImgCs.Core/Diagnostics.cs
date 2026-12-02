namespace ImgCs.Core;

/// <summary>
/// 诊断段计时的统一总开关（默认关闭）。
///
/// 生产路径零分配、零计时：段归因用到的 <see cref="System.Diagnostics.Stopwatch"/> 仅在
/// <see cref="Timing"/> 为 true 时才创建（否则为 null，`?.Stop()` 为空操作），
/// 相关诊断字段（各格式的 `LastPhaseMs`、`FilterHistogram` 等）也只在开启时写入。
///
/// 约定见 `docs/architecture.md`「诊断代码规范」：生产代码不得无条件启动计时器；
/// 基准工程的段归因命令在执行前置 true、结束后复位。关闭态下每次解码/编码不再分配
/// Stopwatch 对象（原先 Png 解码 2 个、Png 编码 3 个），符合 FR-D-02 的零分配目标。
/// </summary>
internal static class Diagnostics
{
    /// <summary>
    /// 段归因计时开关（默认 false，生产路径保持 false）。
    /// 线程静态：诊断开关属于调用线程，测试并行与多线程基准互不污染。
    /// </summary>
    [ThreadStatic]
    internal static bool Timing;
}
