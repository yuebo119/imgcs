# imgcs

A fully managed C# image codec and image processing library. Targets .NET 11, is Native AOT compatible across the library, supports 13 formats, decodes into caller-provided buffers without allocation, and has no third-party runtime dependencies.

[![NuGet](https://img.shields.io/nuget/v/ImgCs)](https://www.nuget.org/packages/ImgCs)
[![CI](https://github.com/yuebo119/imgcs/actions/workflows/ci.yml/badge.svg)](https://github.com/yuebo119/imgcs/actions/workflows/ci.yml)
[![.NET](https://img.shields.io/badge/.NET-net11.0-512BD4)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

English | [简体中文](README.md)

## Features

- 13 formats: JPEG, PNG, GIF, BMP, TIFF, WebP, QOI, TGA, PBM, ICO, CUR, ANI, EXR. Eleven formats encode from RGBA8; EXR uses the floating-point entry point; ANI decodes the first frame only.
- 8 decode output layouts: Rgba32, Bgra32, Rgb24, Bgr24, Gray8, Rgba64, Rgb48, Gray16. JPEG and PNG write Gray8 and Rgb24 directly; 16-bit PNG and TIFF sources decode directly into 16-bit layouts.
- Encode source layouts: RGBA8 passes through; BGRA8, RGB24, BGR24, and Gray8 are converted once at the entry point; PNG also accepts Rgba64, Rgb48, and Gray16.
- Metadata: reads ICC, EXIF, and XMP blocks plus EXIF orientation (PNG, JPEG, TIFF, WebP); writes metadata to JPEG, PNG (including APNG), and WebP (lossy, lossless, animation); `MetadataPolicy` offers keep-all, strip-location, and strip-all modes.
- Orientation: JPEG, PNG, TIFF, and WebP honor EXIF orientation; values 5 through 8 swap width and height. TIFF decodes in its stored orientation by default and reports it.
- Animation: frame enumeration, animation info, and encoding for GIF, APNG, and animated WebP; encoding uses change rectangles for frame differencing and supports a configurable loop count.
- Image processing: 5 resamplers, 9 geometry and quantization operations, and 17 filters and compositing operations; resizing can premultiply alpha.
- Engineering: two-step encoding with exact size measurement, decode cancellation, region decode with a PNG row window, multi-page TIFF, JPEG DCT scaling, stream decode, and explicit opt-in for very large images.
- `net11.0` only, MIT licensed.

## Format support

| Format | Decode | Encode |
|---|---|---|
| JPEG | Baseline, extended, progressive; YCbCr 4:4:4/4:2:2/4:2:0; grayscale; CMYK/YCCK | Baseline; 4:4:4/4:2:0; grayscale; standard or optimized Huffman tables |
| PNG | 1/2/4/8/16-bit; 5 filters; Adam7; APNG | 8/16-bit direct color; 1/2/4/8-bit palette; lossy palette with transparency; APNG |
| GIF | Single frame and full frame enumeration; 4 disposal methods | Single frame and animation; 2 to 256 colors; optional dithering; frame differencing |
| BMP | 1/4/8/16/24/32-bit; uncompressed, RLE4, RLE8, bitfields | 24/32-bit uncompressed |
| TIFF | LZW, Deflate, PackBits; strips and tiles; Predictor 1/2; orientation 2 to 8; multi-page; BigTIFF; 32-bit float | Single page; None, Deflate, LZW; strips and tiles; float strips with None or Deflate |
| WebP | VP8 lossy; VP8L lossless; ANMF frames | VP8L lossless (Fast, Default, High); VP8 lossy; animation |
| QOI | All opcodes | All opcodes |
| TGA | Types 1/2/3/9/10/11; RLE | Types 2 and 10; 24/32-bit |
| PBM | P1 to P6; ASCII and binary | P2/P3/P5/P6 |
| ICO | PNG and DIB entries; largest area for multi-size files | PNG entries; single or multi-size |
| CUR | Same as ICO; hotspots | PNG entries; configurable hotspot |
| ANI | First frame | Not supported |
| EXR | HALF, FLOAT, UINT; NONE, RLE, ZIPS, ZIP; scanline and single-level tiled | HALF, FLOAT; scanline; four compression methods |

Supported combinations and explicit exclusions are listed in [format-scope.md](https://github.com/yuebo119/imgcs/blob/main/docs/format-scope.md).

## API overview

| Task | Entry points |
|---|---|
| Detect and read header | `DetectFormat`, `TryReadInfo`, `TryReadInfoStream`: returns dimensions, bit depth, orientation, ICC presence, grayscale, lossless, and frame count in one call; the stream entry reads only the needed prefix |
| Decode | `TryDecode`, `TryDecodeInto`: allocate a new buffer or write into a caller-provided buffer |
| First frame | `TryDecodeFirstFrame`, `TryDecodeFirstFrameInto`: decode the first frame of any image; page 0 for multi-page TIFF, the first frame for animated WebP, GIF, and APNG |
| Region and stream | `TryDecodeRegion`, `TryDecodeStream`: PNG uses a full-width row window; other formats decode the full image and crop; the stream entry point reads the input first |
| Multi-page and float | `TryReadPageCount`, `TryReadPageInfo`, `TryDecodePage`, `TryDecodeFloat`, `TryDecodeFloatInto`: multi-page and BigTIFF, EXR, and floating-point TIFF |
| Encode | `TryEncodeJpeg`, `TryEncodePng`, `TryEncodeGif`, `TryEncodeBmp`, `TryEncodeTiff`, `TryEncodeTga`, `TryEncodePbm`, `TryEncodeQoi`, `TryEncodeWebp`, `TryEncodeIco`, `TryEncodeCur` |
| Specialized encode | `TryEncodeWebpLossy`, `TryEncodeWebpLossless`, `TryEncodeFloat` |
| Size and measurement | `GetMaxEncodedSize`, `GetMaxEncodedSizeFloat`, `TryMeasureEncodedSize` |
| Animation | `TryEnumerateFrames`, `TryReadAnimationInfo`, `TryEncodeGifFrames`, `TryEncodePngFrames`, `TryEncodeWebpFrames` |
| Metadata | `TryReadMetadata`, `ReadIccProfileInfo`; `Metadata` and `MetadataPolicy` on encode options |
| Layout and orientation | `ConvertLayout`, `ConvertAllocate`, `ApplyOrientation`, `ApplyOrientationInto`, `CropRegion` |
| Image processing | `ImageOps`: `Resize`, `Crop`, `Pad`, `Transform`, `Thumbnail`, `ResizeToMode`, `Rotate`, `Affine`, `Quantize`, plus 17 filters and compositing operations |

Full parameters, defaults, and error semantics are documented in the [usage guide](https://github.com/yuebo119/imgcs/blob/main/docs/usage.md).

## Quick start

Decode into a caller-provided buffer:

```csharp
using ImgCs;

byte[] image = File.ReadAllBytes("photo.jpg");
var format = ImageCodec.DetectFormat(image);
ImageCodec.TryReadInfo(image, out var info, out _);

var pixels = new byte[info.Width * info.Height * 4];
if (ImageCodec.TryDecodeInto(image, pixels, info.Width * 4, out var decoded, out var error))
{
    // decoded.Width × decoded.Height, tightly packed RGBA8.
}
```

Encode:

```csharp
var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
var output = new byte[bound];
if (ImageCodec.TryEncodePng(pixels, width, height, width * 4, PngEncodeOptions.Default,
        output, out var written, out var error))
{
    File.WriteAllBytes("out.png", output.AsSpan(0, written).ToArray());
}
```

Image processing:

```csharp
using ImgCs.Imaging;

var scaled = new byte[newWidth * newHeight * 4];
if (ImageOps.Resize(new ImageView(pixels, width, height, width * 4), scaled,
        newWidth, newHeight, newWidth * 4, ResizeOptions.Default, out var resizeError))
{
    // scaled contains RGBA8 pixels.
}
```

## Performance

Single 1920×1080 image, milliseconds; lower is faster. A ratio below 1 means imgcs is faster than Project B.

| Format | Operation | imgcs | Project A | Project B | imgcs / Project B |
|---|---|---:|---:|---:|---:|
| JPEG | Decode | 9.10 | 7.17 | 12.3 | 0.74× |
| PNG | Decode | 9.77 | 12.9 | 11.0 | 0.89× |
| GIF | Decode | 19.2 | 15.7 | 19.0 | 1.01× |
| WebP lossless | Decode | 9.17 | 4.60 | 9.15 | 1.00× |
| WebP lossy | Decode | 126.3 | 73.6 | 92.5 | 1.37× |
| TIFF Deflate | Decode | 5.99 | 9.08 | 6.76 | 0.89× |
| JPEG | Encode | 13.8 | 4.98 | 13.0 | 1.06× |
| PNG | Encode | 19.2 | 42.3 | 29.3 | 0.65× |
| GIF | Encode | 12.9 | 28.6 | 28.1 | 0.46× |
| WebP lossless | Encode | 60.2 | 513.5 | 166.8 | 0.36× |

<!-- name-scan: allowed start -->
Project A = Sdcb.SimdCodecs 2.1.0; Project B = ImageSharp 3.1.12. Both are compared as black boxes through their public APIs.
<!-- name-scan: allowed end -->

![Single-image timing for key formats](docs/assets/perf-overview.svg)

Method: the latest complete three-way verdict batch (`bench/results/matrix3-1920x1080-20261203-174258.json`), interleaved within one batch, median of the batch, JIT runtime. AOT results are verified separately by the aot-probe under `bench/reports/`. Ratios are imgcs time divided by Project B time from the same batch; below 1 means imgcs is faster. The chart shows each group relative to the fastest of the three, where 1.00× is fastest. Verdict thresholds per format are in [perf-thresholds.md](https://github.com/yuebo119/imgcs/blob/main/perf-thresholds.md).

## Installation

```bash
dotnet add package ImgCs             # codecs
dotnet add package ImgCs.Imaging     # resampling, filters, geometry
```

Three packages: `ImgCs` (entry point), `ImgCs.Abstractions` (public contracts), and `ImgCs.Imaging` (image processing). Internal implementation assemblies ship inside the entry package and are not published separately. Requires .NET 11.

## Platform and constraints

| Item | Details |
|---|---|
| Runtime | `net11.0` only; additional targets require re-running AOT and performance verification |
| Publishing | Native AOT first, with zero AOT, trimming, and single-file analyzer warnings; managed publishing is also supported |
| Threading | The library creates no threads and can be called from any thread; internal diagnostic state is not exposed |
| Dependencies | No third-party runtime packages; BCL only |
| Safety limits | `DecodeOptions` constrains input bytes, edge length, and total pixels, and can only tighten the defaults; `AllowAboveDefaultPixels` and `MaxWorkingSetBytes` explicitly lift the default 100-megapixel cap |
| Cancellation | Decoding accepts a `CancellationToken` and checks it at block boundaries; cancellation returns `DecodeError.Cancelled` without producing partial output |
| Implementation | Clean room: public specifications only, no reference implementation source |

## Known limitations

- WebP lossy encoding is public: at q75 it is 1.12× the size of the same-parameter reference in the median case, 1.35× at worst, with a worst PSNR delta of -0.46 dB (ADR-026). Trellis quantization is not implemented.
- The WebP lossless `High` effort level produces byte-identical output to `Default` on the measured corpus and only costs more time.
- Metadata is not included in `GetMaxEncodedSize`. For large ICC profiles, allocate a second buffer using the size reported for `EncodeError.DestinationTooSmall`, or add the metadata length up front.
- 16-bit output layouts are written directly only for 16-bit PNG sources. Other formats return `UnsupportedFeature` when a 16-bit source is requested with a 16-bit layout; no lossy conversion is performed.
- AVIF, JPEG 2000, BigTIFF encoding, EXR tiled encoding and PIZ/DWA, JPEG 12-bit and arithmetic coding, cross-format animation conversion, and multi-threaded processing are not supported and fail explicitly.
- ARM64 unit tests and AOT probes run in CI; performance commitments cover x64 only.
- Confirm VP8L patent licensing before commercial or binary distribution (ADR-028).

## Documentation

| Document | Contents |
|---|---|
| [Usage guide](https://github.com/yuebo119/imgcs/blob/main/docs/usage.md) | All entry points, parameters, and error semantics |
| [Format scope](https://github.com/yuebo119/imgcs/blob/main/docs/format-scope.md) | Capability matrix per format and exclusions |
| [Architecture](https://github.com/yuebo119/imgcs/blob/main/docs/architecture.md) | Layers, data flow, and memory management |
| [Performance plan](https://github.com/yuebo119/imgcs/blob/main/docs/performance-plan.md) | Measurement method, comparison baseline, and acceptance lines |
| [Compliance](https://github.com/yuebo119/imgcs/blob/main/docs/compliance.md) | Clean-room boundaries and corpus sources |
| [Decision records](https://github.com/yuebo119/imgcs/tree/main/docs/decisions) | Rationale for each architectural choice and rejected alternatives |

## Build and verification

Requires the .NET 11 SDK and Git Bash. The verification entry point runs the build, tests, AOT probes, API gates, and performance reconciliation:

```bash
git clone https://github.com/yuebo119/imgcs.git
cd imgcs
dotnet build -c Release
dotnet test -c Release
dotnet tools/scripts/verify.cs
```

Install the commit hooks after the first clone (clean-room name checks and commit-level gates):

```bash
git config core.hooksPath tools/githooks
```

Release steps and gate criteria are documented in [docs/release-process.md](https://github.com/yuebo119/imgcs/blob/main/docs/release-process.md).

## License and patents

This project is released under the MIT License; see [LICENSE](LICENSE). MIT grants copyright rights only. It grants no patent license and provides no express or implied warranty of patent rights; the same applies to binaries distributed through NuGet. Users are responsible for evaluating and obtaining any patent licenses required to implement this project. The maintainers provide no patent license, indemnity, or guarantee of patentability. Third-party license notices are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
