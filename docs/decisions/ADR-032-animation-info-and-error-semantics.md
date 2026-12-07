# ADR-032：动画信息查询入口与错误语义边界

- 状态：已接受（2026-12-07）
- 决策人：项目负责人（「按最优方案，完整实现」授权，来源 FR-02/FR-03/FR-10）
- 关联：ADR-019（帧枚举）、ADR-024（错误模型与查询降级）、ADR-027（公开面冻结）、ADR-031（动画编码）

## 背景

换库审计暴露两个互相牵连的问题：

1. 动画 WebP（RIFF + VP8X + ANMF）在 `TryReadInfo` 返回 `InvalidData`，而同一字节用 `TryEnumerateFrames` 能返回 2 帧、画布 20×10。同一输入两个入口结论矛盾，调用方无法区分「文件坏了」与「本库不支持静态首帧解码」。
2. GIF 动画重建需要循环次数，`TryEnumerateFrames` 只给帧与延迟，调用方只能自己扫 `NETSCAPE2.0` 扩展。循环次数是容器级元信息，不应由每个调用方重复解析。

两项都指向同一个缺口：缺少一个只读、轻量、不解码像素的动画信息入口。错误分类同时需要一条可执行的边界规则，否则每加一个格式都要重新争论。

## 决策

### 1. 新增 AnimationInfo 与查询入口

```csharp
public readonly struct AnimationInfo
{
    public ImageFormat Format { get; }
    public int Width { get; }
    public int Height { get; }
    public int FrameCount { get; }
    public int LoopCount { get; }   // 0 = 无限；静态或无循环声明为 0
}

public static bool TryReadAnimationInfo(
    ReadOnlySpan<byte> data,
    out AnimationInfo info,
    out DecodeError error,
    in DecodeOptions options = default);
```

入口只读头部与容器结构，不解 LZW/熵流、不分配像素缓冲。`options` 只消费输入长度上限（`MaxInputBytes`），其余字段不生效。

### 2. 各格式语义

| 格式 | Width/Height | FrameCount | LoopCount |
|---|---|---|---|
| GIF | Logical Screen Descriptor | 图像描述符个数（静态 = 1） | `NETSCAPE2.0` 循环子块；无扩展 = 0 |
| APNG | IHDR | 有 `acTL` 时取 `num_frames`；无 `acTL` = 1 | `acTL.num_plays`；无 `acTL` = 0 |
| 动画 WebP | VP8X 画布（+1 后的值） | `ANMF` 块个数；无 `ANMF` = 1 | `ANIM.loop_count`；无 `ANIM` = 0 |
| 其它已知格式 | `TryReadInfo` 的头信息 | 1 | 0 |
| 无法识别 | — | — | — → `InvalidSignature` |

查询类入口沿用 ADR-024 的降级规则：已知格式没有动画能力不是失败，返回 `FrameCount = 1`、`LoopCount = 0`。结构损坏仍返回错误，不静默给默认值。

### 3. 动画 WebP 的 TryReadInfo 修复

`TryReadInfo`（InfoOnly）在 WebP 的解析顺序改为：

1. `VP8X` 存在：返回画布宽高、`ImageFormat.Webp`，`HasAlpha` 取 VP8X alpha 标志；带 `ANMF` 时 `IsInterlaced = false`。
2. 无 `VP8X`：沿用静态 `VP8 `/`VP8L` 头部解析。

`TryDecode` / `TryDecodeInto` 对动画 WebP 的处置：
- 能解静态首帧时返回首帧（现有行为保留）；
- 解码器明确不覆盖的动画形态返回 `UnsupportedFeature`；
- 任何情况下不得把合法 ANMF 容器报成 `InvalidData`。

### 4. 错误语义边界（FR-10）

判据写成一条可执行规则，全格式适用：

| 情形 | 错误 |
|---|---|
| 魔数不匹配 / 无法识别 | `InvalidSignature` |
| 结构声明完成前输入结束 | `Truncated` |
| 头部可读、图像数据缺失或不足 | `Incomplete` |
| 结构完整但内容非法（越界索引、非法熵码、校验和不符） | `InvalidData` |
| 格式合法、本库明确未实现的能力（算术编码、12 位、动画静态首帧等） | `UnsupportedFeature` |
| 声明的尺寸超过上限 | `DimensionTooLarge` |

对照表进 `docs/format-scope.md` 新增的第 7 节，每条至少一个用例；ANMF 容器、CMYK、算术编码、12 位、多页 TIFF 单页入口逐项列出。

### 5. 公开面与基线

新增 `AnimationInfo`（struct）与 `TryReadAnimationInfo`（方法）按 ADR-027 的次版本规则处理：`PublicAPI.Unshipped.txt`、`tools/public-struct-baseline.json`、`tools/api-surface-baseline.json`、门面方法集合基线同批更新；`arch-invariants` 的门面参数上限不受影响（本入口 4 个参数）。

## 后果

- 调用方可以用一个入口拿到帧数、画布与循环次数，直接喂给 `GifAnimationEncodeOptions.LoopCount` 等编码选项。
- `TryReadInfo` 与 `TryEnumerateFrames` 对动画 WebP 不再互相矛盾。
- 错误码从「各格式各自解释」收敛为六条规则；新增格式时按表填，不再逐例争论。
- 入口不解码像素，动画元信息查询的成本与帧数无关（GIF/WebP 只扫块头，APNG 只读 acTL）。

## 验证

1. PIL 样本：2 帧动画 WebP 的 `TryReadInfo` 与 `TryReadAnimationInfo` 均成功，尺寸 20×10。
2. 截断/改坏 ANMF 长度返回 `InvalidData` 或 `Truncated`，不返回成功。
3. `loop=2` 的 3 帧 GIF 返回 `FrameCount=3`、`LoopCount=2`；`loop=0` 返回 0；无 NETSCAPE2.0 返回 0；静态 GIF 返回 `FrameCount=1`。
4. 静态 WebP/PNG/JPEG 的 `TryReadInfo` 结果与非动画版本逐字段一致。
5. 错误语义表每条有对应用例；`error-model-check` 通过；`capability-matrix --check` 通过。
