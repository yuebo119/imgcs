// 4 通道像素装载原语（P3-2/P3-12，2026-12-14）：一处实现，重采样与卷积共用。
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace ImgCs.Imaging;

internal static class PixelLoad
{
    /// <summary>
    /// 4 个像素字节一次装入 Vector128&lt;int&gt;：单次 4 字节读加两级零扩展。
    /// 旧写法用 4 个标量实参构造，x86 上展开为多次插 lane。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> Load4(ReadOnlySpan<byte> source, int offset)
    {
        var packed = Vector128.CreateScalar(BinaryPrimitives.ReadUInt32LittleEndian(source[offset..])).AsByte();
        return Vector128.WidenLower(Vector128.WidenLower(packed)).AsInt32();
    }
}
