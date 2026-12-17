# 2026-12-16 复核用例与 NativeAOT 实验

配套[全库复核与极致性能方案](optimization-plan-2026-12-16.md)。以提交 `15c1f62` 的工作树为准。下面的程序只依赖本库和 .NET，微型 PNG、TIFF、BMP 与 APNG 来自本轮构造的样本。渐进 JPEG 读取本地项目语料，缺少该文件会明确跳过。

## 1. 执行方式

在 Windows x64、PowerShell 7、.NET 11 环境下，从仓库根执行下列命令。NativeAOT 另需本机编译工具链。先阅读第 2 节脚本，它把工程和程序写入新的系统临时目录。实验只调整临时副本。运行时打印工作目录，保留该目录便于复查。

```powershell
$doc = Get-Content -Encoding utf8 -Raw docs/review-probes-2026-12-16.md
$script = [regex]::Match($doc, '(?ms)^```powershell-runner\r?\n(.*?)^```\s*$').Groups[1].Value
$path = Join-Path ([IO.Path]::GetTempPath()) ("imgcs-" + [guid]::NewGuid().ToString('N') + '.ps1')
Set-Content -LiteralPath $path -Encoding utf8 -Value $script
& $path
& $path -Native
& $path -Experiment
```

第一条运行功能观察，第二条运行两批原库单线程观测，第三条运行两批 PNG 区域实验。独立看第 3 节也可直接用其 C# 创建控制台项目，第一个参数为仓库根路径。计时受当前机器和负载影响，复核应先检查源数据和输出哈希。

## 2. 临时工程与实验分支

```powershell-runner
param([switch]$Native, [switch]$Experiment)
$ErrorActionPreference = 'Stop'
$root = (Get-Location).Path
$md = Get-Content -Raw -Encoding utf8 docs/review-probes-2026-12-16.md
$blocks = [regex]::Matches($md, '(?ms)^```csharp\r?\n(.*?)^```\s*$')
if ($blocks.Count -ne 2) { throw '应有两个 C# 代码块' }
$lab = Join-Path ([IO.Path]::GetTempPath()) ("imgcs-" + [guid]::NewGuid().ToString("N"))
$runner = Join-Path $lab 'runner'
New-Item -ItemType Directory -Path $runner | Out-Null
Write-Output $lab
$base = $root
if ($Experiment) {
    $base = Join-Path $lab 'snapshot'
    foreach ($rel in (git ls-files -- src Directory.Build.props Directory.Packages.props global.json NuGet.config .editorconfig)) {
        $dst = Join-Path $base $rel
        New-Item -ItemType Directory -Path (Split-Path $dst) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $root $rel) -Destination $dst
    }
    $target = Join-Path $base 'src/ImgCs.Codecs.Png/PngDecoder.cs'
    $text = Get-Content -Raw -Encoding utf8 -LiteralPath $target
    $start = 'var previousDirect = Span<byte>.Empty;'
    $test = 'if (directToDestination)'
    if (($text.Split($start, [StringSplitOptions]::None).Length -ne 2) -or
        ($text.Split($test, [StringSplitOptions]::None).Length -ne 2)) { throw '请复核 PNG 行循环位置' }
    $text = $text.Replace($start, $start + ' var dropSuffix = !fullImage && file.Interlace == 0 && AppContext.TryGetSwitch("LocalStudy.FilterPrefix", out var experimental) && experimental;')
    $text = $text.Replace($test, 'if (dropSuffix && row >= rowEnd) continue; ' + $test)
    Set-Content -LiteralPath $target -Encoding utf8 -Value $text
}
$project = Join-Path $runner 'Study.csproj'
$baseXml = [Security.SecurityElement]::Escape($base)
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$baseXml/src/ImgCs/ImgCs.csproj" />
    <ProjectReference Include="$baseXml/src/ImgCs.Imaging/ImgCs.Imaging.csproj" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $project -Encoding utf8
$blocks[[int]$Experiment.IsPresent].Groups[1].Value | Set-Content -LiteralPath (Join-Path $runner 'Program.cs') -Encoding utf8
if ($Native -or $Experiment) {
    $out = Join-Path $lab 'native'
    dotnet publish $project -c Release -r win-x64 -p:PublishAot=true -p:UseSharedCompilation=false -o $out
    if ($LASTEXITCODE -ne 0) { throw 'NativeAOT 发布失败' }
    foreach ($i in 1,2) {
        & (Join-Path $out 'Study.exe') $root timing
        if ($LASTEXITCODE -ne 0) { throw "第 $i 次执行失败" }
    }
} else {
    dotnet run --project $project -c Release -- $root
    if ($LASTEXITCODE -ne 0) { throw '运行失败' }
}
```

## 3. 原库功能和分配观察

该程序打印实际值，便于修复前后比对。功能部分退出码仅反映执行是否完成，正确性判据见主文第 2 节。预算行只打印与预期不一致的组合。`padOK` 检查逻辑行末至步长之间的字节。`repeat` 比较清零与填入 `55` 两种目标的已写前缀。`precise` 单独统计 8 次进程总托管分配的均值。计时输出包括中位数、排序后第 6 与第 19 个样本、线程分配中位数和 SHA-256。本文代码增加了夹具加载与输出提示，复测请按像素哈希核对。

```csharp

using ImgCs;
using ImgCs.Imaging;
using System.Diagnostics;
using System.Security.Cryptography;
using static ImgCs.ImageCodec;
static string Hex(byte[] b) => Convert.ToHexString(b);
static byte[] Fixture(string n)
{
    if (n == "palette16")
    {
        var data = new byte[136 + 3 * 65536 * 2];
        Convert.FromBase64String("SUkqAAgAAAAKAAABBAABAAAAAQAAAAEBBAABAAAAAQAAAAIBAwABAAAAEAAAAAMBAwABAAAAAQAAAAYBAwABAAAAAwAAABEBBAABAAAAhgAGABUBAwABAAAAAQAAABYBBAABAAAAAQAAABcBBAABAAAAAgAAAEABAwAAAAMAhgAAAAAAAAA=").CopyTo(data, 0);
        data[134 + 600] = data[134 + 601] = 255;
        data[134 + 131072 + 2] = data[134 + 131072 + 3] = 255;
        data[^2] = 0x2C;
        data[^1] = 1;
        return data;
    }
    return Convert.FromBase64String(n switch
    {
        "ct0" => "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABEAAAAACB2fwVAAAAAnRSTlMSNC/TSV4AAAANSURBVHicYxAyETIFAAFCAI47CDOaAAAAAElFTkSuQmCC",
        "ct2" => "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABEAIAAAAr0DSeAAAABnRSTlMSNEVnias+DpaPAAAAEklEQVR4nGMQMnFN71wNJtcAABfeBE70rrPkAAAAAElFTkSuQmCC",
        "tif" => "SUkqAAgAAAAJAAABBAABAAAAAgAAAAEBBAABAAAAAQAAAAIBAwABAAAAEAAAAAMBAwABAAAAAQAAAAYBAwABAAAAAQAAABEBBAABAAAAegAAABUBAwABAAAAAQAAABYBBAABAAAAAQAAABcBBAABAAAABAAAAAAAAAA0EjUS",
        "bmp" => "Qk1CAAAAAAAAAD4AAAAoAAAAAgAAAAEAAAABAAgAAAAAAAQAAAAAAAAAAAAAAAIAAAAAAAAAAAAAAP///wAAAQAA",
        "ct4" => "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABEAQAAAAOu2tCAAAAEUlEQVR4nGMQMll9NqyiczUADoUDwe4VWwQAAAAASUVORK5CYII=",
        "ct6" => "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAEUlEQVR4nGMQVDJ2CU0r7wAACAECZbUL808AAAAASUVORK5CYII=",
        "assoc" => "SUkqAAgAAAAKAAABBAABAAAAAQAAAAEBBAABAAAAAQAAAAIBAwACAAAACAAIAAMBAwABAAAAAQAAAAYBAwABAAAAAQAAABEBBAABAAAAhgAAABUBAwABAAAAAgAAABYBBAABAAAAAQAAABcBBAABAAAAAgAAAFIBAwABAAAAAQAAAAAAAABAgA==",
        "over" => "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAABAAAAAQAAAAAAAAAAAAEACgAAWn8w0AAAAA1JREFUeJxjSElJYQQAA4oBLkbn/QgAAAAaZmNUTAAAAAEAAAABAAAAAQAAAAAAAAAAAAEACgABtgvqkgAAABFmZEFUAAAAAnicY0hJSWEEAAOKAS5V61NxAAAAAElFTkSuQmCC",
        _ => throw new ArgumentException(n)
    });
}

var dst = new byte[1024 * 1024];
var formats = new[] { PixelFormat.Rgba32, PixelFormat.Gray8, PixelFormat.Rgb24, PixelFormat.Bgr24, PixelFormat.Rgba64, PixelFormat.Gray16 };
// PNG 与 TIFF 位深，灰度源信息
foreach (var n in new[] { "ct0", "ct2", "tif", "bmp" })
{
    var data = Fixture(n);
    TryReadInfo(data, out var header, out var e);
    Console.WriteLine($"{n} {e} {header.Width}x{header.Height} bpc={header.BitsPerChannel} isGray={header.IsGrayscale} alpha={header.HasAlpha}");
    foreach (var pf in new[] { PixelFormat.Rgba32, PixelFormat.Rgba64 })
    {
        var opt = new DecodeOptions { PixelFormat = pf };
        var ok = TryDecode(data, out var pixels, out _, out e, opt);
        Console.WriteLine($" {pf} {ok} {e} {Hex(pixels)}");
        if (n == "tif")
        {
            var page = new byte[pf.GetBytesPerPixel() * 2];
            var po = TryDecodePage(data, 0, page, page.Length, out _, out e, opt);
            Console.WriteLine($" page0 {po} {e} {Hex(page)}");
        }
    }
}

// 三种解码入口的输出预算
byte[] p = [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255];
TryEncodePng(p, 4, 1, 16, new PngEncodeOptions { ColorType = PngColorType.Rgb }, dst, out int len, out var err);
var png = dst[..len];
TryEncodeJpeg(p, 4, 1, 16, default, dst, out len, out err);
var jpeg = dst[..len];
TryEncodeTiff(p, 4, 1, 16, default, dst, out len, out err);
var tiff = dst[..len];
foreach (var (n, bytes) in new[] { ("Png", png), ("Jpeg", jpeg), ("Tiff", tiff) })
{
    foreach (var pf in formats)
    {
        var stride = 4 * pf.GetBytesPerPixel();
        foreach (var cap in new[] { stride - 1, stride })
        {
            var opt = new DecodeOptions { PixelFormat = pf, MaxWorkingSetBytes = cap };
            TryDecode(bytes, out var pix, out _, out var e1, opt);
            TryDecodeInto(bytes, dst, stride, out _, out var e2, opt);
            TryReadInfo(bytes, out _, out var e3, opt);
            if (e1 != (cap < stride ? DecodeError.DimensionTooLarge : DecodeError.None) || e2 != e1 || e3 != e1)
                Console.WriteLine($"budget {n} {pf} {cap}/{stride}: alloc={e1} into={e2} info={e3} len={pix.Length}");
        }
        var cancel = new DecodeOptions { PixelFormat = pf, CancellationToken = new CancellationToken(true) };
        TryDecodeInto(bytes, dst, stride, out _, out var ce, cancel);
        if (ce != DecodeError.Cancelled)
            Console.WriteLine($"cancel {n} {pf} into={ce}");
    }
}
TryDecodePage(tiff, 0, dst, 16, out _, out var cp, new DecodeOptions { CancellationToken = new CancellationToken(true) });
Console.WriteLine("cancel TIFF-page=" + cp);

// 三帧局部更新与重编码
var f1 = p.ToArray();
f1[0] = 0;
f1[1] = 255;
var f2 = f1.ToArray();
f2[15] = 0;
f2[12] = f2[13] = f2[14] = 0;
AnimationFrame[] fs = [new(p, 50, 0, 0, 4, 1), new(f1, 60, 0, 0, 4, 1), new(f2, 70, 0, 0, 4, 1)];
foreach (var n in new[] { "gif", "apng", "webp" })
{
    bool Encode(AnimationFrame[] frames, out int l, out EncodeError re) => n switch
    {
        "gif" => TryEncodeGifFrames(frames, 4, 1, default, dst, out l, out re),
        "apng" => TryEncodePngFrames(frames, 4, 1, default, dst, out l, out re),
        _ => TryEncodeWebpFrames(frames, 4, 1, new WebpAnimationEncodeOptions { Lossless = true }, dst, out l, out re)
    };
    if (!Encode(fs, out var count, out var enc))
    {
        Console.WriteLine(n + " " + enc);
        continue;
    }
    var data = dst[..count];
    TryReadInfo(data, out var hi, out var he);
    TryDecode(data, out _, out var di, out var de);
    TryReadAnimationInfo(data, out var ai, out var ae);
    var frames = new List<AnimationFrame>();
    TryEnumerateFrames(data, frames, out var ci, out var ce);
    Console.WriteLine($"{n}: head={hi.FrameCount}/{he} decode={di.FrameCount}/{de} anim={ai.FrameCount}/{ae} enum={ci.FrameCount}/{ce} lossless={hi.IsLossless} sizes={string.Join(",", frames.Select(f => f.Width))} pixels={string.Join("/", frames.Select(f => Hex(f.Pixels.ToArray())))}");
    Encode(frames.ToArray(), out _, out var replay);
    Console.WriteLine($" replay={replay}");
    TryEnumerateFrames(data, new List<AnimationFrame>(), out _, out var ca, new DecodeOptions { CancellationToken = new CancellationToken(true) });
    Console.WriteLine($" cancel={ca}");
}

// 透明底色与相同颜色合成
foreach (var mode in new[] { BlendMode.Normal, BlendMode.Multiply, BlendMode.Overlay, BlendMode.Screen })
{
    foreach (var level in new byte[] { 0, 255 })
    {
        byte[] back = [level, level, level, 0], top = [160, 80, 40, 255], outp = new byte[4];
        ImageOps.Overlay(new ImageView(back, 1, 1, 4), new ImageView(top, 1, 1, 4), outp, 4, new OverlayOptions { Mode = mode }, out var be);
        Console.WriteLine($"blend {mode} {level}={Hex(outp)} {be}");
    }
}
byte[] one = [100, 100, 100, 1], two = [100, 100, 100, 1], blend = new byte[4];
ImageOps.Overlay(new ImageView(one, 1, 1, 4), new ImageView(two, 1, 1, 4), blend, 4, default, out _);
Console.WriteLine("blend both 100,a1=" + Hex(blend));
float[] fp = [0.375f, 0.5f, 0.125f, 1f];
TryEncodeFloat(fp, 1, 1, 4, default(TiffFloatEncodeOptions), dst, out len, out err);
var ft = dst[..len];
TryReadInfo(ft, out var fi, out _);
TryDecodeFloat(ft, out _, out var fo, out var fe);
Console.WriteLine($"TIFF float header={fi.IsLossless} decode={fo.IsLossless} {fe} equals={fi.Equals(fo)}");


foreach (var rs in new[] { ResamplerKind.Nearest, ResamplerKind.Bilinear, ResamplerKind.Lanczos3 })
{
    byte[] pixel = [100, 80, 160, 1];
    ImageOps.Resize(new ImageView(pixel, 1, 1, 4), dst, 2, 2, 8, new ResizeOptions { PremultiplyAlpha = true, Resampler = rs }, out var r);
    Console.WriteLine($"resize {rs} {r} {Hex(dst[..4])}");
}
var xml = System.Text.Encoding.UTF8.GetBytes("<x>" + new string('x', 66000) + "</x>");
TryEncodeJpeg(p, 4, 1, 16, new JpegEncodeOptions { Metadata = new ImageMetadata(default, default, xml, 1) }, dst, out len, out err);
Console.WriteLine($"JPEG {err} warnings={LastEncodeWarnings}");
TryEncodeFloat(fp, 1, 1, 4, default(TiffFloatEncodeOptions), dst, out len, out err);
Console.WriteLine($"Float {err} warnings={LastEncodeWarnings}");
TryEncodeQoi(p, 4, 1, 16, dst, out len, out err, PixelFormat.Gray16);
Console.WriteLine($"Qoi {err} warnings={LastEncodeWarnings}");
TryEncodePng(p, 4, 1, 16, new PngEncodeOptions { BitDepth = 16 }, dst, out len, out err);
Console.WriteLine($"PNG {err} warnings={LastEncodeWarnings}");
TryEncodePng(p, 4, 1, 16, default, dst, out len, out err);
Console.WriteLine($"PNG {err} warnings={LastEncodeWarnings}");


// 紧凑步长和带填充步长
foreach (var file in new[] { "ct4", "ct6" })
{
    var b = Fixture(file);
    foreach (var fmt in new[] { PixelFormat.Rgba32, PixelFormat.Rgba64, PixelFormat.Gray8 })
    {
        var opts = new DecodeOptions { PixelFormat = fmt };
        int tight = fmt.GetBytesPerPixel() * 2;
        TryDecode(b, out var alloc, out _, out var e, opts);
        byte[] padded = Enumerable.Repeat((byte)0xDD, 20).ToArray();
        TryDecodeInto(b, padded, 20, out _, out var e2, opts);
        Console.WriteLine($"{file}/{fmt} {e} {Hex(alloc)} padded {e2} {Hex(padded[..tight])} padOK={padded[tight..].All(x => x == 0xDD)}");
    }
}

// 两种预填充内容下的编码结果
foreach (string fmt in new[] { "Png", "Jpeg", "Tiff", "Bmp", "Tga", "Pbm", "Qoi", "Gif", "Ico", "Cur", "Webp", "WebpLossy" })
{
    bool Enc(byte[] b, out int n) => fmt switch
    {
        "Png" => TryEncodePng(p, 3, 1, 12, default, b, out n, out _),
        "Jpeg" => TryEncodeJpeg(p, 3, 1, 12, default, b, out n, out _),
        "Tiff" => TryEncodeTiff(p, 3, 1, 12, default, b, out n, out _),
        "Bmp" => TryEncodeBmp(p, 3, 1, 12, default, b, out n, out _),
        "Tga" => TryEncodeTga(p, 3, 1, 12, default, b, out n, out _),
        "Pbm" => TryEncodePbm(p, 3, 1, 12, default, b, out n, out _),
        "Qoi" => TryEncodeQoi(p, 3, 1, 12, b, out n, out _),
        "Gif" => TryEncodeGif(p, 3, 1, 12, default, b, out n, out _),
        "Ico" => TryEncodeIco(p, 3, 1, 12, b, out n, out _),
        "Cur" => TryEncodeCur(p, 3, 1, 12, default, b, out n, out _),
        "Webp" => TryEncodeWebp(p, 3, 1, 12, b, out n, out _),
        _ => TryEncodeWebpLossy(p, 3, 1, 12, default, b, out n, out _)
    };
    var a1 = new byte[dst.Length];
    Array.Fill(dst, (byte)0x55);
    if (Enc(a1, out var len1) && Enc(dst, out var len2))
    {
        var same = len1 == len2 && a1.AsSpan(0, len1).SequenceEqual(dst.AsSpan(0, len2));
        TryDecode(a1[..len1], out _, out _, out var e1);
        TryDecode(dst[..len2], out _, out _, out var e2);
        Console.WriteLine($"repeat {fmt} same={same} {len1}/{len2} {e1}/{e2} diffs={string.Join(",", Enumerable.Range(0, Math.Min(len1, len2)).Where(z => a1[z] != dst[z]).Take(28))}");
    }
    else
        Console.WriteLine($"repeat {fmt} unsupported");
}


foreach (var n in new[] { "assoc", "palette16", "over" })
{
    var b = Fixture(n);
    TryDecode(b, out var output, out var head, out var e);
    Console.WriteLine(n + " " + e + " " + Hex(output) + " gray=" + head.IsGrayscale);
    if (n == "over")
    {
        var frames = new List<AnimationFrame>();
        TryEnumerateFrames(b, frames, out _, out var error);
        Console.WriteLine("apng over=" + error + " " + string.Join("/", frames.Select(f => Hex(f.Pixels.ToArray()))));
    }
}
byte[] g = [100], red = [255, 0, 0, 255], blue = [0, 0, 255, 255];
foreach (var top in new[] { red, blue })
{
    ImageOps.Overlay(new ImageView(g, 1, 1, 1, PixelFormat.Gray8), new ImageView(top, 1, 1, 4), dst, 1, default, out var er);
    Console.WriteLine($"gray+{Hex(top)}={dst[0]} {er}");
}
var jpegPath = Path.Combine(args[0], "bench/corpus/streams/JPEG/JPEG-progressive-Gradient-64x64.bin");
if (File.Exists(jpegPath))
{
    var progJpeg = File.ReadAllBytes(jpegPath);
    foreach (var s in new[] { 1, 2, 4, 8 })
    {
        var opt = new DecodeOptions { ScaleDenom = s };
        TryReadInfo(progJpeg, out var header, out var e1, opt);
        TryDecode(progJpeg, out var pixels, out _, out var e, opt);
        Console.WriteLine($"JPEG progressive /{s} info={header.Width}x{header.Height}/{e1} decode={e}/{pixels.Length}");
    }

}
else
    Console.WriteLine("Skipped optional JPEG fixture");
if (args.Length < 2) return;

// 单线程观测，使用本次生成的编码输入
const int w = 1920, h = 1080;
var pix4 = new byte[4 * w * h];
var outimg = new byte[4 * w * h];
for (int y = 0; y < h; y++)
for (int x = 0; x < w; x++)
{
    var i = 4 * (y * w + x);
    pix4[i] = (byte)x;
    pix4[i + 1] = (byte)y;
    pix4[i + 2] = (byte)(x ^ y);
    pix4[i + 3] = 255;
}
var work = new byte[GetMaxEncodedSize(w, h, ImageFormat.Png)];
if (!TryEncodePng(pix4, w, h, w * 4, new PngEncodeOptions { ColorType = PngColorType.Rgb }, work, out len, out _)) throw new Exception();
var pb = work[..len];
if (!TryEncodeJpeg(pix4, w, h, w * 4, default, work, out len, out _)) throw new Exception();
var jb = work[..len];
if (!TryEncodeQoi(pix4, w, h, w * 4, work, out len, out _)) throw new Exception();
var qb = work[..len];
if (!TryEncodeBmp(pix4, w, h, w * 4, default, work, out len, out _)) throw new Exception();
var bad = work[..len];
TryDecode(bad, out _, out _, out var reuseErr);
Console.WriteLine("Qoi->Bmp: " + reuseErr);
Array.Clear(work);
if (!TryEncodeBmp(pix4, w, h, w * 4, default, work, out len, out _)) throw new Exception();
var bb = work[..len];
Console.WriteLine("Runtime=" + System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription + " dynamic=" + System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported);
static string Sha(ReadOnlySpan<byte> b) => Convert.ToHexStringLower(SHA256.HashData(b));
Console.WriteLine($"png={Sha(pb)} jpeg={Sha(jb)} qoi={Sha(qb)} bmp={Sha(bb)}");
var rng = new PixelRegion(16, 16, 128, 128);
var bw = new PixelRegion(0, 0, w, 128);
var rgb = new DecodeOptions { PixelFormat = PixelFormat.Rgb24 };
var flags = new DecodeOptions { ApplyOrientation = true };
var bgra = new DecodeOptions { PixelFormat = PixelFormat.Bgra32 };
var scale = new DecodeOptions { ScaleDenom = 2 };

bool BandToRgb()
{
    var scratch = System.Buffers.ArrayPool<byte>.Shared.Rent(w * 128 * 4);
    try
    {
        if (!TryDecodeRegion(pb, new PixelRegion(0, 16, w, 128), scratch, 4 * w, out _, out _))
            return false;
        for (int y = 0; y < 128; y++)
        {
            ReadOnlySpan<byte> row = scratch.AsSpan((y * w + 16) * 4, 512);
            var dest = outimg.AsSpan(y * 384, 384);
            for (int x = 0; x < 128; x++)
            {
                dest[3 * x] = row[4 * x];
                dest[3 * x + 1] = row[4 * x + 1];
                dest[3 * x + 2] = row[4 * x + 2];
            }
        }
        return true;
    }
    finally { System.Buffers.ArrayPool<byte>.Shared.Return(scratch); }
}
bool BandToRgba()
{
    var scratch = System.Buffers.ArrayPool<byte>.Shared.Rent(w * 128 * 4);
    try
    {
        if (!TryDecodeRegion(pb, new PixelRegion(0, 16, w, 128), scratch, 4 * w, out _, out _))
            return false;
        for (int y = 0; y < 128; y++)
            scratch.AsSpan((y * w + 16) * 4, 512).CopyTo(outimg.AsSpan(y * 512, 512));
        return true;
    }
    finally { System.Buffers.ArrayPool<byte>.Shared.Return(scratch); }
}

var tests = new (string name, int bytes, Func<bool> fn)[]{
 ("Png",4*w*h,()=>TryDecodeInto(pb,outimg,w*4,out _,out _)),
 ("Png.O1",4*w*h,()=>TryDecodeInto(pb,outimg,w*4,out _,out _,flags)),
 ("Jpeg",4*w*h,()=>TryDecodeInto(jb,outimg,w*4,out _,out _)),
 ("Jpeg.O1",4*w*h,()=>TryDecodeInto(jb,outimg,w*4,out _,out _,flags)),
 ("Jpeg.Scale2",w*h,()=>TryDecodeInto(jb,outimg,w*2,out _,out _,scale)),
 ("Png.Rgb24",3*w*h,()=>TryDecodeInto(pb,outimg,w*3,out _,out _,rgb)),
 ("Png.roi.rgb",128*128*3,()=>TryDecodeRegion(pb,rng,outimg,128*3,out _,out _,rgb)),
 ("Band.rgb",128*128*3,BandToRgb), ("Band.rgba",128*128*4,BandToRgba), ("Png.roi",128*128*4,()=>TryDecodeRegion(pb,rng,outimg,128*4,out _,out _)),
 ("Png.band",w*128*4,()=>TryDecodeRegion(pb,bw,outimg,w*4,out _,out _)),
 ("Qoi",4*w*h,()=>TryDecodeInto(qb,outimg,w*4,out _,out _)),
 ("Bmp",4*w*h,()=>TryDecodeInto(bb,outimg,w*4,out _,out _)),
 ("Bmp.bgra",4*w*h,()=>TryDecodeInto(bb,outimg,w*4,out _,out _,bgra)),
 ("Bmp.roi",128*128*4,()=>TryDecodeRegion(bb,rng,outimg,128*4,out _,out _)),
 ("Bmp.roi.rgb",128*128*3,()=>TryDecodeRegion(bb,rng,outimg,128*3,out _,out _,rgb)),
 ("Resize.hot",320*180*4,()=>ImageOps.Resize(new ImageView(pix4,w,h,w*4),outimg,320,180,320*4,default,out _))
};
var samples = tests.Select(_ => new double[24]).ToArray();
var allocs = tests.Select(_ => new long[24]).ToArray();
var hashes = tests.Select(_ => "").ToArray();
foreach (var (label, _, fn) in tests) for (int j = 0; j < 5; j++) if (!fn()) throw new Exception(label);
for (int t = 0; t < 24; t++)
for (int k = 0; k < tests.Length; k++)
{
    int i = t % 2 == 0 ? k : tests.Length - 1 - k;
    var (name, bytes, fn) = tests[i];
    var a = GC.GetAllocatedBytesForCurrentThread();
    var stamp = Stopwatch.GetTimestamp();
    if (!fn())
        throw new Exception(name);
    samples[i][t] = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
    allocs[i][t] = GC.GetAllocatedBytesForCurrentThread() - a;
    if (t == 0)
        hashes[i] = Sha(outimg.AsSpan(0, bytes));
    if (t == 23 && hashes[i] != Sha(outimg.AsSpan(0, bytes)))
        throw new Exception("hash " + name);
}
for (int i = 0; i < tests.Length; i++)
{
    var a = samples[i];
    Array.Sort(a);
    Array.Sort(allocs[i]);
    Console.WriteLine($"{tests[i].name} {(a[11] + a[12]) / 2:F4} {a[5]:F4}-{a[18]:F4} {allocs[i][12]} {hashes[i]}");
}





foreach (var (name, bytes, fn) in tests)
{
    var start = GC.GetTotalAllocatedBytes(precise: true);
    for (int j = 0; j < 8; j++)
    if (!fn())
        throw new Exception(name);
    var perCall = (GC.GetTotalAllocatedBytes(precise: true) - start) / 8;
    Console.WriteLine($"precise {name} {perCall}");
}

```

## 4. PNG 区域 A/B/C

三条路径共用同一 NativeAOT 产物。0 为现有区域入口，1 为整宽行带加局部转 RGB，2 在 1 的基础上跳过目标末行之后的反滤波。开关切换、填充目标与逐字节比对均在计时区外。每处位置包含 6 轮预热与 30 轮记录，每六轮轮换全部六种顺序。任一次像素不等即报错退出。结果依次给出路径编号、耗时中位数、排序后第 8 与第 23 个样本、相对 0 的同批中位数比、线程托管分配中位数。只测本轮定义的 RGB8 非交错样本，无产品配置开关。

```csharp

using ImgCs;
using System.Diagnostics;
using System.Security.Cryptography;
using static ImgCs.ImageCodec;
const int w = 1920, h = 1080, r = 128;
var p = new byte[w * h * 4];
var img = new byte[GetMaxEncodedSize(w, h, ImageFormat.Png)];
for (int y = 0; y < h; y++)
for (int x = 0; x < w; x++)
{
    var i = 4 * (y * w + x);
    p[i] = (byte)x;
    p[i + 1] = (byte)y;
    p[i + 2] = (byte)(x ^ y);
    p[i + 3] = 255;
}
if (!TryEncodePng(p, w, h, w * 4, new PngEncodeOptions { ColorType = PngColorType.Rgb }, img, out var size, out _)) throw new Exception();
var png = img[..size];
var dst = new byte[r * r * 3];
Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(png)));
foreach (var oy in new[] { 16, 476, 952 })
{
    var reg = new PixelRegion(16, oy, r, r);
    var rows = new PixelRegion(0, oy, w, r);
    var rgb = new DecodeOptions { PixelFormat = PixelFormat.Rgb24 };
    bool Run(int variant)
    {
        if (variant == 0)
            return TryDecodeRegion(png, reg, dst, 3 * r, out _, out _, rgb);
        var scratch = System.Buffers.ArrayPool<byte>.Shared.Rent(w * r * 4);
        try
        {
            if (!TryDecodeRegion(png, rows, scratch, w * 4, out _, out _))
                return false;
            for (int y = 0; y < r; y++)
            {
                var a = scratch.AsSpan((y * w + 16) * 4, r * 4);
                var b = dst.AsSpan(y * r * 3, r * 3);
                for (int x = 0; x < r; x++)
                {
                    b[3 * x] = a[4 * x];
                    b[3 * x + 1] = a[4 * x + 1];
                    b[3 * x + 2] = a[4 * x + 2];
                }
            }
            return true;
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(scratch); }
    }
    var expected = new byte[r * r * 3];
    for (int y = 0; y < r; y++)
    for (int x = 0; x < r; x++)
        p.AsSpan(((oy + y) * w + 16 + x) * 4, 3).CopyTo(expected.AsSpan((y * r + x) * 3, 3));
    Console.WriteLine($"y={oy} hash={Convert.ToHexStringLower(SHA256.HashData(expected))}");
    double[][] t = [new double[30], new double[30], new double[30]];
    long[][] alloc = [new long[30], new long[30], new long[30]];
    int[][] orders = [[0, 1, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0], [1, 0, 2], [0, 2, 1]];
    for (int i = 0; i < 36; i++)
    foreach (var k in orders[i % 6])
    {
        AppContext.SetSwitch("LocalStudy.FilterPrefix", k == 2);
        dst.AsSpan().Fill(0x55);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        var ok = Run(k);
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var mem = GC.GetAllocatedBytesForCurrentThread() - before;
        if (!ok || !expected.AsSpan().SequenceEqual(dst))
            throw new Exception($"Mismatch {k}/{oy}");
        if (i >= 6)
        {
            t[k][i - 6] = ms;
            alloc[k][i - 6] = mem;
        }
    }
    for (int k = 0; k < 3; k++)
    {
        Array.Sort(t[k]);
        Array.Sort(alloc[k]);
        Console.WriteLine($"{k} {(t[k][14] + t[k][15]) / 2:F4}ms {t[k][7]:F4}-{t[k][22]:F4} {(t[k][14] + t[k][15]) / (t[0][14] + t[0][15]):F4} {alloc[k][15]} B");
    }
}
```
