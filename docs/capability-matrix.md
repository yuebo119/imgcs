# 能力矩阵（生成产物）

> 由 `dotnet tools/scripts/capability-matrix.cs --write` 从 `src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs` 生成。
> 请勿手改；能力变化改代码表后重新生成。`--check` 在 CI 与验证入口中校验一致性。

| 格式 | 解码能力 | 编码能力 | 选项效果 |
|---|---|---|---|
| Jpeg | Info, Rgba8, Metadata, Orientation, Scale | Rgba8, Metadata | ApplyOrientation、ScaleDenom、元数据写回 |
| Png | Info, Rgba8, Window, Frames, Metadata, Orientation | Rgba8, Frames, Metadata | ApplyOrientation、元数据写回、帧序列 |
| Gif | Info, Rgba8, Frames | Rgba8, Frames | 帧序列 |
| Bmp | Info, Rgba8 | Rgba8 | — |
| Tiff | Info, Rgba8, Pages, Float32, Metadata, Orientation | Rgba8, Float32, Tiles | ApplyOrientation |
| Webp | Info, Rgba8, Frames, Metadata, Orientation | Rgba8, Lossy, Frames, Metadata | ApplyOrientation、元数据写回、Quality、帧序列 |
| Qoi | Info, Rgba8 | Rgba8 | — |
| Tga | Info, Rgba8 | Rgba8 | — |
| Pbm | Info, Rgba8 | Rgba8 | — |
| Ico | Info, Rgba8 | Rgba8, Frames | 帧序列 |
| Cur | Info, Rgba8 | Rgba8, Frames | 帧序列 |
| Ani | Info, Rgba8 | None | — |
| Exr | Info, Float32 | Float32 | — |

## 能力位含义

| 能力位 | 含义 |
|---|---|
| Info | 读头信息 |
| Rgba8 | 整图 8 位解码（含 16 位布局的兼容升位路径） |
| Window | 行窗口区域快路径 |
| Depth16 | 直写 16 位（保留位，本轮无格式声明） |
| Float32 | 浮点输出域 |
| Frames | 帧枚举 |
| Pages | 多页读取 |
| Metadata | 元数据块 |
| Orientation | `ApplyOrientation` 生效 |
| Scale | `ScaleDenom` 生效 |
| Rgba8（编码） | 从 RGBA8 编码 |
| Float32（编码） | 从 RGBA float 编码 |
| Frames（编码） | 多尺寸图标编码 |
| Tiles（编码） | 平铺编码 |
| Lossy（编码） | 有损编码 |
