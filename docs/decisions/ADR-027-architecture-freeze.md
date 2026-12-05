# ADR-027：v1 架构终态、公开面冻结与 struct 演进规则

- 状态：已接受（2026-12-06）
- 决策人：项目负责人（五项裁决 2026-12-05 定稿，2026-12-06 执行完成）
- 关联：ADR-001（分层）、ADR-011（统一标准 API）、ADR-017/018/019/021/024/025、ADR-022（架构 v3）
- 执行记录：`docs/api-architecture-plan-2026-12-05.md` 第 8 节（逐批 commit 与验收输出）
- 审计来源：`docs/api-architecture-audit-2026-12-05.md`

## 背景

仓库无 git tag、三个包无版本号、无发布记录，`PublicAPI.Shipped.txt` 是分析器纪律下的自我冻结而非发布承诺。这是修改公开面的唯一零成本窗口。2026-12-05 的两轮 API 审计给出 34 条任务与五项待裁决议题，全部按最优方案定稿并在 2026-12-06 执行完毕（批 -1 至批 3）。

本 ADR 记录终态与冻结契约，此后公开面变更按第 4 节的版本规则处理。

## 1. 架构终态

四层单向依赖，不再新增层：

```
ImgCs → Codecs.* → Core → Abstractions
ImgCs.Imaging → Abstractions
```

- `ImgCs.Abstractions` 是依赖叶子，同时承载公开契约与最小原语（缓冲池、布局推导、颜色量化、方向重排、EXIF 读取），原语类型保持 `internal`，命名空间 `ImgCs.Primitives.*`，经 `InternalsVisibleTo` 对协作程序集开放。
- 单独的 `ImgCs.Primitives` 程序集已删除：它不单独成包，多一层程序集边界只制造「两个入口包各带一份同名 dll」的结构性问题。
- `ImgCs.Core` 只放入口级共享原语（能力表、守卫、请求/结果、SIMD 探测、压缩封装、诊断门）。
- 依赖方向由 `DependencyDirectionTests` 与 `tools/arch-invariants.mjs` 双重机械强制。

## 2. 五项裁决

| # | 议题 | 裁决 |
|---|---|---|
| 1 | Primitives 交付形态 | 合并进 Abstractions，保持 internal，删除第 5 个程序集；`PixelFormatExtensions.GetBytesPerPixel` 是唯一公开增量 |
| 2 | 编码入口源布局 | 十二个 RGBA8 编码入口追加 `PixelFormat sourceFormat = Rgba32`：Rgba32 直通，Bgra32 入口转一次（产物与同像素 RGBA 输入逐字节相等），其余布局返回 `InvalidArgument`。Icon 多帧入口固定 `IconFrame` 契约，不加参数 |
| 3 | `ResizeToMode(Crop)` | 改为「按目标比例居中裁剪，再缩放到目标」：四个 mode 都返回并写满目标尺寸。只裁不缩的能力由 `ImageOps.Crop` 覆盖 |
| 4 | 公开 struct 演进 | 布局基线化：字段增删必须显式更新基线并升**主**版本；不加字段的扩展（新枚举值、新重载、新方法）按**次**版本 |
| 5 | 执行时机 | 发布前现在执行，按批提交、每批独立回滚 |

### 2.1 其他一并收口的语义

- 选项校验三层规则（写入 `docs/architecture.md` §12）：单字段值域与枚举未定义值在 `init` 抛；跨字段或依赖尺寸的约束在入口返回错误；已定义但当前不支持的组合（如浮点域 + LZW）走入口。
- 错误码判据：长度不足 `Truncated`（含空输入），魔数不符 `InvalidSignature`，头部可读但图像块缺失 `Incomplete`。
- 上界入口 `GetMaxEncodedSize*`：非法尺寸抛 `ArgumentOutOfRangeException`；格式无编码方向返回 0。
- 两段式回填值统一为实际所需长度（TGA 用同形游程扫描测量，WebP 无损回填容器总长）。
- `TryReadInfo` 在 `ApplyOrientation` 下返回输出坐标系尺寸；新增 `TryReadPageInfo` 支持异尺寸多页逐页读头。
- `Overlay`/`Mask` 第二图统一收 `ImageView`，布局由 `Format` 声明，接受与源相同的 5 种 8 位布局（2026-12-06 形态收口 A-5；原 `OverlayFormat`/`MaskFormat` 两个 nullable 字段已删除）。
- `ImageView.Deconstruct` 只公开带 `Format` 的重载，四元组解构收为 internal（2026-12-06 形态收口 A-4）；`QuantizeResult` 构造器收回 internal。

## 3. struct 布局基线

`tests/ImgCs.Tests/Api/PublicStructLayoutTests.cs` 用反射枚举三个公开程序集的 public struct 实例字段与字段类型，与 `tools/public-struct-baseline.json` 比较。字段增删即红；基线更新必须单独提交，提交信息带 `api-baseline:` 前缀。

覆盖面：`DecodeOptions`、各 EncodeOptions 与 Imaging 选项、`ImageInfo`、`ImageMetadata`、`AnimationFrame`、`IconFrame`、`PixelRegion`、`QuantizeResult`。

不给选项类型加「预留字段」：YAGNI，且预留字段本身进基线。

## 4. 版本规则

| 变更 | 版本 | 载体 |
|---|---|---|
| 公开 struct 字段增删/改名/改类型 | 主版本 | 更新 `public-struct-baseline.json`，提交信息带 `api-baseline:` |
| 新增公开类型、方法、重载、枚举值（不改布局） | 次版本 | `PublicAPI.Unshipped.txt` + `tools/api-surface-baseline.json` |
| 修改现有签名（加可选参数也算） | 主版本 | 同上两个基线 |
| 内部实现、性能、文档 | 补丁 | 无基线变更 |

## 5. 长期不做清单

| 方向 | 依据 | 复活条件 |
|---|---|---|
| 动态或通用编码入口 | ADR-011 | 出现无法用 12 分支 switch 表达的消费者场景 |
| `IsDecodeSupported` / `IsEncodeSupported` | ADR-011，上界查询承担能力查询 | 需要在不分配缓冲的前提下查能力 |
| 接口、DI、插件式格式注册 | ADR-007、ADR-009 | 需要运行时加载第三方格式 |
| Primitives 独立公开包 | 本 ADR §1 | 合并后出现独立版本诉求 |
| Imaging 双形态模板化 | BL-138 | AOT 重测或 JIT 常量传播改进 |
| 流式编码入口 | ADR-011、ADR-021、T-O03 | .NET 提供 Span 直写 Stream |
| TIFF 单页入口解第 0 页 | 测试锁定 | 多页静默取首帧比拒绝更坏 |
| 三套错误枚举合并为一个 | ADR-024 | 无 |
| 再调整分层 | 本 ADR §1 | 出现循环依赖或第二个 `ImgCs.X` 包 |

## 6. 冻结门禁

五条不变量入 `tools/arch-invariants.mjs` 基线（缺一即红）：

1. 依赖方向：`ImgCs → Codecs.* → Core → Abstractions`，`Imaging → Abstractions`。
2. 解码入口签名统一：`TryDecode(in DecodeRequest, out DecodeResult)`。
3. 编码入口与上界入口成对：每个 `TryEncode<Format>` 都有对应 `GetMaxEncodedSize`（浮点格式走 `GetMaxEncodedSizeFloat`）。
4. 门面公开方法集合入基线：增删方法必须显式更新基线。
5. 请求结构字段只增不改：`DecodeRequest` 与 `EncodeRequest` 的字段名与类型入基线。

另有 `tools/api-surface.mjs` 的三程序集整表哈希、`tools/freeze-check.mjs` 的关键文件哈希清单（发布时启用）。

## 7. 后果

- 公开面从「可选参数不破坏源码」的形态出发：现有调用源码不变，新调用可显式声明源布局。
- 编码入口的九个参数（含 `sourceFormat`）成为既定形态，门面参数上限相应定为 9；参数再增必须走主版本。
- struct 字段变更不再是「编译通过就没事」：基线门禁会拦下，并要求主版本与迁移说明。
