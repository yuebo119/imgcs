// 诊断开关的线程隔离（任务 O-09）：Timing 是 ThreadStatic，一个线程开启不影响其他线程。
// 没有本测试时，把 Timing 改回普通静态字段不会有任何测试变红。
using ImgCs.Core;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
public class DiagnosticsTimingTests
{
    [Fact]
    public void Timing_IsThreadLocal()
    {
        var mainThreadBefore = Diagnostics.Timing;
        try
        {
            Diagnostics.Timing = true;

            bool? observedOnOtherThread = null;
            var worker = new Thread(() => observedOnOtherThread = Diagnostics.Timing);
            worker.Start();
            Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "工作线程未在 10 秒内结束");

            Assert.False(observedOnOtherThread, "Timing 是 ThreadStatic，其他线程应观察到默认值 false");
            Assert.True(Diagnostics.Timing, "当前线程的设置不受其他线程影响");
        }
        finally
        {
            Diagnostics.Timing = mainThreadBefore;
        }
    }
}
