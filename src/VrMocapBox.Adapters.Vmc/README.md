# VrMocapBox.Adapters.Vmc

VMC 协议（OSC over UDP，只按[官方规范](https://protocol.vmc.info/specification)，没有任何自定义消息）的输入和输出。协议名 `vmc`：收发由 `OscTransport` 的接收器（默认端口 39540）和发射器（默认端口 39539）负责，本项目只负责"消息 ↔ 类型帧"的编解码。

## 端点种类

| kind | 类型 | 输入读什么 | 输出写什么 |
|---|---|---|---|
| `vmc-pose` | 姿态 | `Root/Pos` → `Root`；`Bone/Pos` → 骨骼（不认识的骨骼名丢弃并计数） | `Root/Pos`（名字 `root`）、每根存在的骨骼一条 `Bone/Pos` |
| `vmc-tracker` | 追踪器 | `Hmd/Pos`、`Con/Pos`、`Tra/Pos` → 追踪器（类别 Hmd/Controller/Tracker，序列号 = 第一个参数）；`…/Local` 变体识别但忽略 | 只发 `State == Ok` 的追踪器，按类别选 `Hmd/Con/Tra Pos`；不发速度 |
| `vmc` | VMC（原始，类型 `vmc-raw`） | 所有非控制消息，按"地址\|首个字符串参数"存最新一条（最多 2048 个键） | 原样转发每条存在的消息 |

三种输入、三种输出都没有设置（`GetSettings()` 是 `{}`，`Fields` 为空），端口和主机属于接收器/发射器。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| 三种输入（`ISource` + `IOscInput`）、三种输出（`IOutput` + `IOscOutput`） | UDP 收发、bundle 拆分/合并、未知消息统计、冲突检测——`OscTransport` |
| `VmcRawType`/`VmcRawFrame`（原始类型） | 路由、调度、合并帧——`Core` |
| `VmcFramer`：每帧末尾的 `Blend/Apply`、`T`、`OK` | 表情（VRM 面捕）——VMC 端点不做，面捕用单独的面捕端点 |
| `VmcAddresses`（含控制消息集合 `Control`） | 端口冲突校验——`Runtime` 根据收发器设置检查 |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Osc`、`OscTransport`。
- **禁止**引用 `Runtime`、`App`、`Cli`，适配器之间尽量互不引用。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 某种输入如何解码 | `VmcInputs.cs`：`VmcPoseInput`、`VmcTrackerInput`、`VmcRawInput` 的 `Handle`；公共的参数解析在 `VmcCodec.TryPose` |
| 输出每帧的消息 | `VmcOutputs.cs`：各输出的 `EncodeEntries` |
| 每帧末尾的消息 | `VmcFramer.cs` |
| 原始类型的键、分组、标签、上限 | `VmcRawType.cs` |
| 地址常量、控制消息集合 | `VmcAddresses.cs` |
| 界面名称、状态文字 | `Locales/zh-CN.json`、`Locales/en-US.json`（key 前缀 `vmc.`，两个文件 key 一致） |
| 注册（协议 + 6 个工厂） | `VmcAdapterFactory.cs` 的 `VmcAdapters.Register` |

## 对外接口 / 约定

- **注册**：`VmcAdapters.Register(registry)`：`OscProtocol("vmc", …, 39540, 39539, () => new VmcFramer(), VmcAddresses.Control)` + 6 个 `VmcAdapterFactory`（每个 kind 输入、输出各一个；调用错误的 `Create*` 抛 `NotSupportedException`）。所有端点 `ProtocolId == "vmc"`。
- **输入**：`HandleMessage` 只在本输入认识这个地址时返回 true；参数不对（畸形，含非有限数字）也返回 true，计入 `MalformedCount`。控制消息（`OK`、`T`、`Blend/Apply`）任何输入都不存。工作帧有改动时在 `EndPacket` 里 `Publish()` 一次。`Status`：Start 后 Running；`RatePerSecond` = 每秒"本输入至少处理了一条消息"的包数；有畸形消息、丢弃的骨骼名、超限的追踪器/键时状态消息里说明。`Stop` 不清空帧。
- **输出**：`Encode` 在发射器线程上调用，每个输出自带一个复用的参数数组（一个输出只会被一个线程调用）。`Status.EntryCount` = 上一拍发出的条目数，`FramesPerSecond` = 每秒 `Encode` 次数；`Start/Stop` 只改状态。
- **键一致**：姿态输出发的消息，与原始输入存下的键相同（`/VMC/Ext/Bone/Pos|Hips`、`/VMC/Ext/Root/Pos|root`），所以姿态输出和原始输出挂在同一个发射器上发了同一根骨骼时，发射器能报冲突。
- **原始类型**：条目名 = 地址 + `|` + 首个字符串参数（首参数不是字符串时只有地址）；分组 = 地址去掉 `/VMC/Ext/` 前缀；标签 = 首个字符串参数（没有就用地址）。

测试：`tests/VrMocapBox.Adapters.Vmc.Tests/VmcTests.cs`（直接调用 `HandleMessage`/`EndPacket`，输出和 framer 用 `CollectingOscSink`）。新增适配器的步骤见 [Core README](../VrMocapBox.Core/README.md)。
