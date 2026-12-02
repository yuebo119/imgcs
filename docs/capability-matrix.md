# 能力矩阵（生成产物）

> 由 `node tools/capability-matrix.mjs --write` 从 `src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs` 生成。
> 请勿手改；能力变化改代码表后重新生成。`--check` 在 CI 与 `verify.sh` 中校验一致性。

| 格式 | 解码能力 | 编码能力 | 源位深上限 |
|---|---|---|---:|
| Jpeg | Info, Rgba8, Metadata, Orientation, Scale | Rgba8 | 8 |
| Png | Info, Rgba8, Window, Frames, Metadata | Rgba8 | 16 |
| Gif | Info, Rgba8, Frames | Rgba8 | 8 |
| Bmp | Info, Rgba8 | Rgba8 | 8 |
| Tiff | Info, Rgba8, Pages, Float32, Metadata | Rgba8, Float32, Tiles | 16 |
| Webp | Info, Rgba8, Frames, Metadata | Rgba8, Lossy | 8 |
| Qoi | Info, Rgba8 | Rgba8 | 8 |
| Tga | Info, Rgba8 | Rgba8 | 8 |
| Pbm | Info, Rgba8 | Rgba8 | 16 |
| Ico | Info, Rgba8 | Rgba8, Frames | 8 |
| Cur | Info, Rgba8 | Rgba8, Frames | 8 |
| Ani | Info, Rgba8 | None | 8 |
| Exr | Info, Float32 | Float32 | 32 |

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
