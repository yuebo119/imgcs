# ADR-029：EXR tiled 解码

- 状态：已接受（2026-12-06，项目负责人指令「审计后全部实现」）
- 决策人：项目负责人
- 关联：ADR-014（EXR 接入，原决策明确拒绝 tiled）、ADR-020（BigTIFF 先例：容器形态只做解码）、ADR-005（数值确定性）、`requirements.md` FR-X-01/FR-X-04、`format-scope.md` §2.1

## 背景

ADR-014 把 tiled 列入「明确拒绝」，理由是首版只做 scanline 的最小可用集。2026-12-02 的缺口分档把 EXR tiled 列为「建议做、风险最低」：结构改动集中在 IFD/块表，算法复用现有四种压缩，不引入新的数值路径。本轮用户指令「后续计划实现的全部实现」，补齐该项。

## 决策

### 1. 只做解码，不做编码

与 BigTIFF（ADR-020）同形态：编码侧没有对应需求，且 tiled 写出会扩大每个写出路径的类型面。`TryEncodeFloat` 仍只写 scanline。

### 2. 只做 ONE_LEVEL

OpenEXR 的多级 tiled（MIPMAP/RIPMAP）每级有独立的 tile 网格与偏移表，属独立结构；`tiles` 属性的 level mode 非 0 时返回 `UnsupportedFeature`。块头的 `levelX`/`levelY` 非 0 同样拒绝。

### 3. 复用现有块路径

- 块头：tile 块为 5 个 int32（tileX、tileY、levelX、levelY、dataSize，共 20 字节），scanline 块为 2 个 int32（y、dataSize，共 8 字节）。
- tile 内样本按扫描线顺序排列（行优先、每行逐通道、每通道逐像素），与 scanline 块一致；边缘 tile 按 dataWindow 裁剪。
- 压缩作用于整个 tile 块：NONE 直存、RLE 行程、ZIPS/ZIP 先做 even/odd 重排与差分再 zlib。ZIP 的 16 行分块只属于 scanline 路径，tiled 的块就是 tile 本身。
- 散射复用同一条 `ScatterRows`：scanline 传 `columnOffset = 0` 与整行宽，tiled 传 tile 起始列与裁剪后宽度。

### 4. 校验边界

- tiled 文件必须带 `tiles` 属性（tiledesc，9 字节），缺失属 `InvalidData`；非 tiled 文件带该属性忽略。
- 规范要求 tiled 图像的 `lineOrder` 为 INCREASING_Y，其它值返回 `UnsupportedFeature`。
- tile 坐标越界、裁剪后宽高非正、偏移指回表内均属 `InvalidData`；偏移超出已读数据属 `Truncated`。
- `multipart`/`deep` 继续拒绝；`PIZ`/`PXR24`/`B44`/`DWA`/子采样通道继续拒绝，与 ADR-014 一致。

### 5. 公开面

不新增公开 API。tiled 解码复用 `TryDecodeFloat` / `TryDecodeFloatInto` / `TryReadInfo`，能力位不变。

## 影响

- `docs/requirements.md`：FR-X-01 扩到 scanline 与单 level tiled；FR-X-04 的拒绝清单改为 deep/multipart/多级 tiled/PIZ/PXR24/B44/DWA/子采样。
- `docs/format-scope.md`：§2.1 EXR 行与 P5 批描述补 tiled 解码。
- `README.md`：格式表 EXR 行与已知限制。
- `docs/decisions/README.md` 与 `architecture.md` 第 13 节：ADR 索引。
- `src/ImgCs.Codecs.Exr`：`ExrTypes`（tile 字段）、`ExrParser`（标志、tiles 属性、块表）、`ExrDecoder`（tile 分支与参数化散射）。
- `tests/ImgCs.TestKit/TiledExrWriter.cs`：单 level tiled 流构造器（四种压缩）。
- `tests/ImgCs.Tests/Codecs/Exr/ExrTiledTests.cs`：四种压缩 × HALF/FLOAT、边缘 tile、无 alpha、读头、多级拒绝、坐标越界、截断、oracle 互操作。
- `perf-thresholds.md`：不新增判定键；tiled 与 scanline 共用 EXR 浮点路径，不单独进性能判定。

## 风险

| 风险 | 应对 |
|---|---|
| 块头或偏移表格式写错，只与本库自洽 | 手工构造的 tiled 流由独立 oracle（TinyEXR.NET）读取并逐值比对，已通过 |
| ZIP 重排/差分对 tile 的处理误按 16 行分块 | 四种压缩各自独立用例；ZIP 与 ZIPS 在边缘 tile 上单独覆盖 |
| 边缘 tile 裁剪错位 | 8×6 配 4×4 的纵向不满 tile 用例锁定；与 scanline 参考逐像素比较 |
| 多级 tiled 被静默当单级解 | level mode 与块头 level 坐标双处拒绝，测试锁定 |

## 未决

- EXR tiled 编码：无需求，与 BigTIFF 编码同处置。
- MIPMAP/RIPMAP 多级解码：需要按级重采样与级间一致性验收，另立需求。
- PIZ/PXR24/B44/DWA 压缩：无独立 oracle 的块级验收手段，维持拒绝（ADR-014）。

## 检查方式

1. `dotnet build -c Release` 0 警告。
2. `dotnet test -c Release --filter "Category=Exr"` 全绿（含四种压缩、边缘 tile、多级拒绝、截断与 oracle 互操作）。
3. `bash tools/verify.sh` 二十步全绿。
