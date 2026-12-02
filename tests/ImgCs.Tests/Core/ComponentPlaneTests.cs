// ComponentPlane 的池归还纪律（任务 O-10）：重复 Dispose 不抛，且池计数只减一次。
// DEBUG 构建下 BufferPool.Return 对同一数组二次归还会抛「检测到同一缓冲被重复归还」，
// 所以第二条断言在 Release 下靠计数、在 Debug 下靠异常共同锁定。
using ImgCs.Codecs.Jpeg;
using ImgCs.Primitives.Memory;
using Xunit;

namespace ImgCs.Tests;

[Collection("BufferPool")]
[Trait("Category", "ResourceBalance")]
public class ComponentPlaneTests
{
    [Fact]
    public void Dispose_Twice_ReturnsBuffersOnce()
    {
        var component = new JpegComponent { HorizontalSampling = 1, VerticalSampling = 1 };
        var before = BufferPool.OutstandingRentals;

        var plane = new ComponentPlane(component, blocksWide: 4, stripHeight: 8);
        Assert.Equal(before + 3, BufferPool.OutstandingRentals);

        plane.Dispose();
        Assert.Equal(before, BufferPool.OutstandingRentals);

        plane.Dispose();
        Assert.Equal(before, BufferPool.OutstandingRentals);
    }
}
