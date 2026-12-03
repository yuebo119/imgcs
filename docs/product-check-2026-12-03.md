# 基准产物校验观察批（2026-12-03，T-V01a 出口）

> 批次：`bench/results/matrix-256x256-20261203-234725.json`（256×256，六语料，fromStreams=true）。
> 口径：解码键比较本库与对照实现的像素；编码键记录 SHA-256 并用独立实现读回。
> 观察期不阻塞判定（T-V01a），转阻塞后的判据见第 4 节。

## 1. 解码产物

| 类别 | 键 | 结果 |
|---|---|---|
| 无损（逐字节） | PNG 2、GIF、BMP、TIFF 5、TGA 2、PBM 2、QOI、WebP 无损 | 全部 exact（15/15） |
| 有损（PSNR/最大误差） | JPEG-baseline 420 | PSNR 30.9 / maxErr 57 |
| 有损 | JPEG-progressive 420 | PSNR 30.9 / maxErr 57 |
| 有损 | JPEG-baseline 444 | PSNR 58.2 / maxErr 2 |
| 有损 | WebP 有损 | PSNR 57.4 / maxErr 3 |

JPEG 420 两键的 30.9 dB 来自色度上采样相位差异（对照实现的 420 相位与本库不同，两实现互差约 27 dB），不是本库缺陷；444 路径无相位差，58.2 dB。有损解码的产物判据不能用单一 PSNR 阈值，见第 4 节。

## 2. 编码产物

12 个编码键全部满足：SHA-256 已记录、独立实现读回成功且尺寸一致。

| 格式 | 产物字节（体积语料） | 读回 |
|---|---|---|
| JPEG-baseline / 444 | 20,256 / 33,823（PhotoLike） | 成功 |
| PNG | 1,655（Gradient） | 成功 |
| GIF | 24,311（Gradient） | 成功 |
| WebP 无损 | 360（TextLike） | 成功（修复后） |
| BMP / TIFF-none / TIFF-deflate | 262,198 / 196,748 / 196,789（WhiteNoise） | 成功 |
| TGA / TGA-type2 | 262,674 / 262,162（WhiteNoise） | 成功 |
| PBM | 196,623（WhiteNoise） | 成功 |
| QOI | 29,719（TextLike） | 成功 |

## 3. 本批发现并修复

| 缺陷 | 形态 | 处置 |
|---|---|---|
| WebP 无损调色板子图 distance 码表写空表 | 40 个零码长，本库解码器容忍，外部真值解码器报 `Huffman table size is zero`；所有走调色板路径的无损产物均不可互操作 | 编码器改合法单符号表；新增两独立实现读回并逐像素比对的锁定用例 |
| APNG 子图 PNG 重建 CRC 起点错位 | 每个块的 CRC 从数据段而非类型段起算，重建流整体错位 4 字节，APNG 帧解码从未真正跑通 | 修正四处 CRC 起点 |
| APNG/WebP 动画 OVER 合成把 alpha 当第四通道插值 | dstA=0 时 outA=srcA²/255、颜色被乘 srcA；dstA=255 时 outA=192 | 改为直通 alpha 公式（outA 单算、颜色按 outA 还原）；APNG 与动画 WebP 各一对畸形/合法边界用例 |
| 子图重建缓冲按池长度解码 | 池档位填充的残留字节被当作 PNG/RIFF 块解析 | 重建器返回实际长度，调用方按长度切片 |

## 4. T-V01b 判据建议

| 键类 | 判据 | 依据 |
|---|---|---|
| 无损解码 | 逐字节 exact 必须 true | 本批 15/15 exact |
| JPEG 420 解码 | 与外部真值解码器（同相位实现）比 PSNR ≥38 且 maxErr ≤3；对照实现相位不同，不能作判据 | 本批 30.9 dB 为相位差 |
| JPEG 444 / WebP 有损解码 | 与对照实现比 PSNR ≥38 且 maxErr ≤8（跨实现口径） | 本批 58.2/2、57.4/3 |
| 编码 | SHA-256 必须存在；独立实现读回必须成功且尺寸一致 | 本批 12/12 |

判定批转阻塞（V01b）前需要一次 1920 判定批，确认无损 exact 与编码读回在全语料规模下仍成立。

## 5. 未覆盖

- GIF 合成逐像素：现有用例覆盖帧数与尺寸；disposal=2 的背景色语义属 P1 待取证（规范边界），未在本批建立判据。
- AOT 逐键 A/B（T-A01）：门槛「AOT 为第一性能形态」尚未裁决，未启动。

## 6. 2026-12-04 续（M-B 正确性批）

| 项 | 结果 |
|---|---|
| WebP 环路滤波接入（P0-B04） | 对照编码流 `FilterStats.Active > 0` 断言锁定；1920×1080 判定批 `20261204-011731` 31 键产物门禁全过；WebP-lossy dec 比值 1.448（滤波前同机器批 1.359）、产物 PSNR 57.2 / maxErr 6（跨实现口径） |
| VP8 IDCT 反量化钳位（P0-C09） | cat6 系数（±2047）+ quantizer 127 样本两次解码逐字节一致 |
| VP8 编码 token 预算（P0-C08） | 256→768 B/宏块，RangeEncoder 写满保护 |
| UnsharpMask 垂直趟（P0-C06）与 Crop 边界（P0-C07） | 纵向梯度图与「GaussianBlur + 手工锐化」参考逐字节一致；Crop x/y 近 int.MaxValue 返回 InvalidArgument |

判定批口径不变：无损 exact、有损跨实现、编码读回；本批 0 失败。

