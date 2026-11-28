// CPU intrinsic 支持面检测（2026-11-28 第八十四轮）。
//
// 目的：用户指示评估 AVX-512 部署目标（BL-1/82/84/87 复活条件指向新平台能力）。
// 本机为 Ryzen 9 8945HX（Zen 4，Family 25 Model 97），硬件支持 AVX-512（双 256 位
// 泵实现）。本探针输出 .NET 侧各 intrinsic 族的 IsSupported，判定哪些复活条件可在
// 本机验证。
//
// 用法：--kernel cpuinfo
namespace ImgCs.Benchmarks;

internal static class CpuInfoProbe
{
    public static int Run()
    {
        void Line(string name, bool supported) => Console.WriteLine($"  {name,-24} {(supported ? "是" : "否")}");

        Console.WriteLine("CPU intrinsic 支持面：");
        Line("Sse", System.Runtime.Intrinsics.X86.Sse.IsSupported);
        Line("Sse2", System.Runtime.Intrinsics.X86.Sse2.IsSupported);
        Line("Ssse3", System.Runtime.Intrinsics.X86.Ssse3.IsSupported);
        Line("Sse41", System.Runtime.Intrinsics.X86.Sse41.IsSupported);
        Line("Avx", System.Runtime.Intrinsics.X86.Avx.IsSupported);
        Line("Avx2", System.Runtime.Intrinsics.X86.Avx2.IsSupported);
        Line("Avx512F", System.Runtime.Intrinsics.X86.Avx512F.IsSupported);
        Line("Avx512BW", System.Runtime.Intrinsics.X86.Avx512BW.IsSupported);
        Line("Avx512CD", System.Runtime.Intrinsics.X86.Avx512CD.IsSupported);
        Line("Avx512DQ", System.Runtime.Intrinsics.X86.Avx512DQ.IsSupported);
        Line("Avx512Vbmi", System.Runtime.Intrinsics.X86.Avx512Vbmi.IsSupported);
        Line("Avx512Vbmi2", System.Runtime.Intrinsics.X86.Avx512Vbmi2.IsSupported);
        Line("Avx512F.ByteW", System.Runtime.Intrinsics.X86.Avx512BW.IsSupported && true);
        Line("ArmBase", System.Runtime.Intrinsics.Arm.ArmBase.IsSupported);
        Line("Vector512.IsHardwareAccelerated", System.Runtime.Intrinsics.Vector512.IsHardwareAccelerated);
        Line("Vector256.IsHardwareAccelerated", System.Runtime.Intrinsics.Vector256.IsHardwareAccelerated);
        return 0;
    }
}
