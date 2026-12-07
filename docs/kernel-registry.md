# 内核登记表

> 由 `dotnet tools/scripts/kernel-index.cs` 从 `src/**/Kernels/*.cs` 的文件头生成，勿手改。
> `falsified` 列是该内核已实测过的死路与下界编号，单一事实源是 `perf-falsified-index.json`；
> `dotnet tools/scripts/kernel-index.cs --check` 校验文件头、编号可查与生成结果一致（ADR-009 验证体系 V5）。

共 14 个内核，9 个带已证伪记录，引用 29 个不同的 BL 编号。

| kernel | 文件 | falsified |
|---|---|---|
| `jpeg.cmyk` | `src/ImgCs.Codecs.Jpeg/Kernels/ColorConvert.Cmyk.cs` | — |
| `jpeg.colortransform` | `src/ImgCs.Codecs.Jpeg/Kernels/ColorConvert.cs` | — |
| `jpeg.colortransform.load` | `src/ImgCs.Codecs.Jpeg/Kernels/ColorConvert.Legacy.cs` | — |
| `jpeg.entropy.category` | `src/ImgCs.Codecs.Jpeg/Kernels/EntropyCategory.cs` | — |
| `jpeg.fdct` | `src/ImgCs.Codecs.Jpeg/Kernels/ForwardDct.cs` | BL-21 BL-32 BL-37 BL-69 BL-97 BL-134 |
| `jpeg.idct.batch` | `src/ImgCs.Codecs.Jpeg/Kernels/Idct.cs` | BL-1 |
| `jpeg.idct.scalar` | `src/ImgCs.Codecs.Jpeg/Kernels/FastIdct.cs` | BL-1 |
| `jpeg.idct.vector` | `src/ImgCs.Codecs.Jpeg/Kernels/IdctVector.cs` | BL-1 BL-136 |
| `jpeg.sample.chroma` | `src/ImgCs.Codecs.Jpeg/Kernels/ChromaSample.cs` | BL-31 |
| `jpeg.sample.luma` | `src/ImgCs.Codecs.Jpeg/Kernels/LumaSample.cs` | BL-31 |
| `jpeg.upsample` | `src/ImgCs.Codecs.Jpeg/Kernels/Upsample.cs` | BL-136 |
| `png.expand16` | `src/ImgCs.Codecs.Png/Kernels/Expand16.cs` | BL-144 |
| `png.row-filter` | `src/ImgCs.Codecs.Png/Kernels/RowFilter.cs` | — |
| `png.unfilter` | `src/ImgCs.Codecs.Png/Kernels/Unfilter.cs` | BL-2 BL-3 BL-5 BL-6 BL-16 BL-17 BL-24 BL-25 BL-27 BL-30 BL-39 BL-43 BL-48 BL-49 BL-58 BL-84 BL-92 BL-102 BL-103 |
