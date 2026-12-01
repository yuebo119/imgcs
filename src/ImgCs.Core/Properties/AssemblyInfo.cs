using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ImgCs.Tests")]
[assembly: InternalsVisibleTo("ImgCs.TestKit")]
[assembly: InternalsVisibleTo("ImgCs.Benchmarks")]
// 门面引用 Core 只为流入口的缓冲租借（ADR-009 决策 3：薄适配，非零拷贝）。
[assembly: InternalsVisibleTo("ImgCs")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Jpeg")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Png")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Gif")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Bmp")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Tiff")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Webp")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Qoi")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Tga")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Pbm")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Icon")]
[assembly: InternalsVisibleTo("ImgCs.Codecs.Exr")]
[assembly: InternalsVisibleTo("ImgCs.Imaging")]