# VrMocapBox.Adapters.Vmc

VMC 协议（OSC over UDP，只按[官方规范](https://protocol.vmc.info/specification)，没有任何自定义消息）的输入和输出。协议名 `vmc`：收发由 `OscTransport` 的接收器（默认端口 39540）和发射器（默认端口 39539）负责，本项目只负责"消息 ↔ 类型帧"的编解码。

## 端点种类

| kind | 类型 | 输入读什么 | 输出写什么 |
|---|---|---|---|
| `vmc-pose` | 姿态 | `Root/Pos` → `Root`；`Bone/Pos` → 骨骼（不认识的骨骼名丢弃并计数） | `Root/Pos`（名字 `root`）、每根存在的骨骼一条 `Bone/Pos` |
| `vmc-tracker` | 追踪器 | `Hmd/Pos`、`Con/Pos`、`Tra/Pos` → 追踪器（类别 Hmd/Controller/Tracker，序列号 = 第一个参数）；`…/Local` 变体识别但忽略 | 只发 `State == Ok` 的追踪器，按类别选 `Hmd/Con/Tra Pos`；不发速度 |
| `vmc-face` | 面捕 | `Blend/Val` 中 ARKit 52 个名字（不区分大小写）→ 面捕，其他名字（VRM 预设、自定义剪辑）忽略；每个名字保留最新值，每包重建一次面捕 | 由面捕能推出的每个 ARKit 表情一条 `Blend/Val`，命名风格按设置；不接收 `Head`（`AcceptsEntry`），转发页里那一格不能勾 |
| `vmc` | VMC（原始，类型 `vmc-raw`） | 所有非控制消息，按"地址\|首个字符串参数"存最新一条（最多 2048 个键） | 原样转发每条存在的消息 |

只有 `vmc-face` 输出有设置：`naming` = `unity`（默认，`EyeBlinkLeft`）或 `apple`（`eyeBlinkLeft`），要和接收端模型的剪辑名一致。其他端点的 `GetSettings()` 是 `{}`、`Fields` 为空。端口和主机属于接收器/发射器。

### Perfect Sync（`vmc-face`）

- **规范**：VMC 规范只定义 `Blend/Val (string name)(float value)` 加一条 `Blend/Apply`，名字区分大小写，没有消息说明用的是哪套名字。Perfect Sync 是生态里的约定：模型（多为 HANA_Tool 制作）带 ARKit 52 个表情剪辑，发送端（Waidayo 等）直接按这些名字发。常见写法是 Unity 风格的 PascalCase，也有模型沿用苹果原名的 lowerCamelCase，所以输出提供两种风格，输入两种都收。
- **映射**：`PerfectSync.cs`，ARKit 52 ↔ Unified Expressions，对应关系采用 VRCFaceTracking 对 ARKit 来源的做法。输入时一个 ARKit 表情写入它的所有 UE 键；输出时取这些 UE 键中存在的那些的平均值，所以 ARKit → UE → ARKit 无损。`eyeBlink*` ↔ `EyeClosed*`；`eyeLook*` 按"一对相反方向的差"得到 −1..1 的轴，再换算成视线。
- **视线角度**：`EyeMaxDegrees = 30`，即 `eyeLook*` 为 1 时视为转了 30°。发送端都没有说明这个值，这是本适配器自己的假设。
- **不做的事**：VRM 0.x / 1.0 预设表情（情绪推不出来，口型只能启发式近似）；头部（属于姿态端点的 `Bone/Pos Head`）。
- **和 iFacialMocap 适配器的关系**：映射表是独立的一份，按各自协议分别维护和测试，不要求两边一致。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| 四种输入（`ISource` + `IOscInput`）、四种输出（`IOutput` + `IOscOutput`） | UDP 收发、bundle 拆分/合并、未知消息统计、冲突检测——`OscTransport` |
| `VmcRawType`/`VmcRawFrame`（原始类型） | 路由、调度、合并帧——`Core` |
| `VmcFramer`：每帧末尾的 `Blend/Apply`、`T`、`OK` | VRM 预设表情——不做，需要时用 VMC（原始）透传 |
| `VmcAddresses`（含控制消息集合 `Control`） | 端口冲突校验——`Runtime` 根据收发器设置检查 |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Osc`、`OscTransport`。
- **禁止**引用 `Runtime`、`App`、`Cli`，适配器之间尽量互不引用。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 某种输入如何解码 | `VmcInputs.cs`：`VmcPoseInput`、`VmcTrackerInput`、`VmcFaceInput`、`VmcRawInput` 的 `Handle`；公共的参数解析在 `VmcCodec.TryPose` |
| 输出每帧的消息 | `VmcOutputs.cs`：各输出的 `EncodeEntries` |
| 每帧末尾的消息 | `VmcFramer.cs` |
| ARKit ↔ UE 对应表、命名风格、视线角度 | `PerfectSync.cs` |
| 原始类型的键、分组、标签、上限 | `VmcRawType.cs` |
| 地址常量、控制消息集合 | `VmcAddresses.cs` |
| 界面名称、状态文字 | `Locales/zh-CN.json`、`Locales/en-US.json`（key 前缀 `vmc.`，两个文件 key 一致） |
| 注册（协议 + 8 个工厂） | `VmcAdapterFactory.cs` 的 `VmcAdapters.Register` |

## 对外接口 / 约定

- **注册**：`VmcAdapters.Register(registry)`：`OscProtocol("vmc", …, 39540, 39539, () => new VmcFramer(), VmcAddresses.Control)` + 8 个 `VmcAdapterFactory`（每个 kind 输入、输出各一个；调用错误的 `Create*` 抛 `NotSupportedException`）。所有端点 `ProtocolId == "vmc"`。
- **输入**：`HandleMessage` 只在本输入认识这个地址时返回 true；参数不对（畸形，含非有限数字）也返回 true，计入 `MalformedCount`。控制消息（`OK`、`T`、`Blend/Apply`）任何输入都不存。工作帧有改动时在 `EndPacket` 里 `Publish()` 一次。`Status`：Start 后 Running；`RatePerSecond` = 每秒"本输入至少处理了一条消息"的包数；有畸形消息、丢弃的骨骼名、超限的追踪器/键时状态消息里说明。`Stop` 不清空帧。
- **输出**：`Encode` 在发射器线程上调用，每个输出自带一个复用的参数数组（一个输出只会被一个线程调用）。`Status.EntryCount` = 上一拍发出的条目数，`FramesPerSecond` = 每秒 `Encode` 次数；`Start/Stop` 只改状态。
- **键一致**：姿态输出发的消息，与原始输入存下的键相同（`/VMC/Ext/Bone/Pos|Hips`、`/VMC/Ext/Root/Pos|root`），所以姿态输出和原始输出挂在同一个发射器上发了同一根骨骼时，发射器能报冲突。
- **原始类型**：条目名 = 地址 + `|` + 首个字符串参数（首参数不是字符串时只有地址）；分组 = 地址去掉 `/VMC/Ext/` 前缀；标签 = 首个字符串参数（没有就用地址）。

测试：`tests/VrMocapBox.Adapters.Vmc.Tests/VmcTests.cs`、`PerfectSyncTests.cs`（直接调用 `HandleMessage`/`EndPacket`，输出和 framer 用 `CollectingOscSink`）。新增适配器的步骤见 [Core README](../VrMocapBox.Core/README.md)。
