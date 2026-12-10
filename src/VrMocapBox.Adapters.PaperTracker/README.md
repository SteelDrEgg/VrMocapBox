# VrMocapBox.Adapters.PaperTracker

PaperTracker（面捕 / 眼追软件）的**输入**，Kind 是 `papertracker`，类型是面捕（`FaceType`）。接收 PaperTracker "输出扩展"功能发出的 OSC。单一类型，**自带 UDP 接收**，不挂收发器。PaperTracker 只发送，所以没有输出。

PaperTracker 没有协议文档，下面的格式来自对 8.0.0.1543 的抓包和界面；完整的探索记录（参数库、匹配规则、每次核对的数值、怎么再抓一次）见 [PaperTracker.md](PaperTracker.md)。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| `PtSource`：监听 UDP 端口，解码 OSC（单条消息或 bundle），每批数据报收完（套接字队列为空）发布一帧 | 向 PaperTracker 发送任何东西（它不需要握手） |
| `PtMapping`：按地址最后一段识别参数名，PaperTracker 的原始参数 → Unified Expressions | PaperTracker 派生的 VRCFT v2 / legacy 参数、瞳孔、头部；VRChat OSC 本身（另一个适配器） |
| `vmb_papertracker.json`：在 PaperTracker 里选的参数 JSON，构建时复制到程序目录 | |

## 依赖 / 禁止依赖

- 依赖 `Core` 和 `Osc`（只用 `OscParser` 解码）。**禁止**引用其他适配器、`OscTransport`、`Runtime`、`App`、`Cli`（`ArchitectureTests` 检查）。
- `InternalsVisibleTo`：`VrMocapBox.Adapters.PaperTracker.Tests`。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 认识的参数名和对应的 UE 条目 | `PtMapping.cs`（`Build`）；PaperTracker 新增参数时同时改 `vmb_papertracker.json` |
| 接收、发布时机、速率和状态文字 | `PtSource.cs` |
| 设置字段 | `PtAdapterFactory.cs`（文字在 `Locales/*.json` 的 `pt.*`） |

## PaperTracker 这一侧（抓包结果）

- "输出扩展"里每个"输出配置"有 Host、端口（默认 9100）、OSC 前缀（默认 `/papertracker`）、发送频率、模式（普通 / 同步）、参数 JSON，以及参数映射表（源参数 → 输出参数名，也就是 OSC 地址）。配置存在 `%APPDATA%\PaperTracker\PaperTracker\config.ini` 的 `[OutputExtension]`，每个配置分 `__face` 和 `__eye` 两部分。
- 参数库共 216 个源参数，ID 是 `face|eye.basic|v2|legacy.<名字>`：原始参数（`basic`，模型的直接输出）、`v2`（VRCFT v2 参数，按 VRCFT 公式从原始参数算出：平均、正负合并、加权，例如 `SmileSadLeft`、`JawX`、`EyeLid = 睁眼 × 0.75 + 瞪眼 × 0.25`）和 legacy（VRCFT v1 格式）。v2 和 legacy 没有原始参数以外的信息，反而丢了一部分（左右平均、正负抵消），所以**只接原始参数**。
- 参数 JSON 用 VRChat Avatar OSC JSON 格式。导入时按地址匹配：地址含 `/v2/` 的匹配 v2 参数，否则按最后一段匹配原始参数。`vmb_papertracker.json` 列出全部 51 个原始参数，地址是 `/avatar/parameters/PT/<名字>`：面捕 35 个（模型的 33 个输出通道 + `noseSneerLeft/Right`），眼追 16 个。程序的说明表里还有 `mouthDimple*`、`mouthStretch*`、`PupilDilation` 和 6 个舌头形状（`tongueBendDown` 等），8.0 导入时显示"未支持"（模型不输出），所以 JSON 里没有；`PtMapping` 仍然认识除 `PupilDilation` 外的这些名字，以后支持了只要加回 JSON。
- **普通模式**：每个参数一个 UDP 数据报，一条 OSC 消息、一个 float（`,f`）。地址就是映射表里的输出参数名，**不加前缀**。面捕和眼追用两个不同的源端口发送，各自一批。
- **同步模式**：每帧是 OSC bundle（时间标签 1 = 立即），第一条是元数据消息 `/pt/meta/face/sync` 或 `/pt/meta/eye/sync`，参数全是 int64（`,h…`）：序号（面捕和眼追共用一个递增计数）、分块序号、分块总数、时间戳（Unix 微秒）、相机帧号；面捕的第 6 个是 0，眼追是 8 个（左眼帧号和时间、右眼帧号和时间）。后面是和普通模式一样的参数消息。一帧放不进一个数据报时分成几个 bundle（42 个参数时面捕分 2 块、眼追 1 块）。
- **原始参数的取值**（真机核对）：都是 0..1，视线 ±1（向右看为正；`EyeLeftY` 和 `EyeRightY` 总是相同）。`EyeLid*` 是睁眼程度（闭眼 0、睁眼 1，没有 VRCFT 的 0.75）；闭眼时 `EyeSquint*` 约 0.18。`EyeWide*` 要在 PaperTracker 里打开瞪眼输出，打开后接近 0/1 两值。眉毛 6 个参数在两次核对中一直是 0（PaperTracker 里眉毛是 beta 功能），未核对。舌头的 `tongueUp/Down/Left/Right/Roll` 都会动，舌头平伸时 `tongueDown` 也有 0.8 左右。
- **左右**：`Left` 是用户自己的左边，不是镜像（和 iFacialMocap 不同）：闭左眼时 `EyeLidLeft` 为 0，下巴向左是 `jawLeft`，舌头向左是 `tongueLeft`。
- 没有追踪（或刚启动）时速率约 5 Hz，不是设置的频率；追踪时是设置的频率（60 Hz）。

## 对外接口 / 约定

- 注册：`PtAdapters.Register(registry)`（`Runtime` 的 `RuntimeAdapters.CreateRegistry`）。工厂实现 `IUdpPortClaim`（端口冲突检查、防火墙提示）。
- **设置**：`{ "port": 9100 }`。在 PaperTracker 里把 Host 填成运行 VMB 的电脑、端口填成这个值，面捕和眼追的参数 JSON 都选程序目录下的 `vmb_papertracker.json`。
- **参数名**：只看地址最后一段，前缀和中间路径随意，大小写敏感。浮点以外的参数和不认识的名字（包括 VRCFT v2 参数）忽略，不认识的名字显示在状态里。
- **映射**：每个 UE 条目只由一个参数写入，没有收到的参数不写（缺失不等于 0）。
  - 面捕（ARKit 风格名）：同名的直接对应（`jawOpen` → `JawOpen`、`mouthPressLeft` → `MouthPressLeft`、`tongueRoll` → `TongueRoll` 等）；`mouthFunnel`/`mouthPucker` → 四个 `LipFunnel*`/`LipPucker*`；`mouthRollUpper/Lower` → `LipSuckUpper/Lower*`；`mouthShrugUpper/Lower` → `MouthRaiserUpper/Lower`；`mouthLeft/Right` → `MouthUpper*` + `MouthLower*`；`mouthClose` → `MouthClosed`；`mouthSmile*` → `MouthCornerPull*` + `MouthCornerSlant*`。
  - 眼睛和眉毛（UE 名）：`EyeLid*` → `EyeClosed* = 1 − 值`；视线、`EyeWide*`、`EyeSquint*`、`BrowLowerer*`、`BrowInnerUp*`、`BrowOuterUp*` 直接写入。视线按 VRCFT 的 Gaze（角度的正切）原样使用、不换算：这些参数用的是 UE / VRCFT 的名字，本来就是给 VRCFT 的；±1 实际对应多少度没有核对。
- **帧**：每个参数保留最后收到的值和时间戳；一批数据报收完（套接字队列为空）才转换并发布，所以普通模式下一批参数是一帧。同步模式按元数据等到最后一块才发布（最多等 50 ms，丢块时照常发布）；元数据本身不当作参数。速率 = 参数更新次数 ÷ 参数个数，即 PaperTracker 的实际帧率。
- 测试：`tests/VrMocapBox.Adapters.PaperTracker.Tests`（参数 JSON 和映射一致、普通/同步模式的数据报、分块等待、名字识别、映射、bundle、设置容错、本机回环接收）。
