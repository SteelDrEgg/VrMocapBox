# VrMocapBox.Adapters.Vmb

VMB 协议（VrMocapBox 自己的 OSC over UDP 协议，用于 VMB 之间通信，例如跨机器）的输入与输出：追踪器（`vmb-tracker`）、姿态（`vmb-pose`）和面捕（`vmb-face`）。协议 id `vmb`，接收和发送默认端口都是 39590。VMB 是多类型协议，所以输入挂在接收器上、输出挂在发射器上（见 `OscTransport`），本项目只负责协议和内部类型之间的转换。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| `VmbTrackerSource`、`VmbPoseSource`、`VmbFaceSource`：把 VMB 消息解码进追踪器 / 姿态 / 面捕帧；`End` 时发布；版本检查；畸形消息统计 | UDP 收发、端口绑定、未知地址统计、冲突检测——`OscTransport`（`OscReceiver`/`OscTransmitter`） |
| `VmbTrackerOutput`、`VmbPoseOutput`、`VmbFaceOutput`：把合并后的帧编码成 VMB 消息（每拍一帧，以 `End` 结尾） | 调度、路由、条目超时——`Core.Engine` |
| `VmbFramer`：每个发射器每拍的协议层打包（`/VMB/Hello`） | 端口、目标、频率设置——接收器 / 发射器的设置 |
| 注册协议和 6 个工厂（`VmbAdapters.Register`，每个 `VmbKind` 一个输入、一个输出） | 面捕的格式转换（面捕帧原样传，名字就是 `FaceKey`） |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Osc`、`OscTransport`，仅此。
- **禁止**引用 `Runtime`、`App`、`Cli`，也不引用其他适配器（`ArchitectureTests` 拦截）。VMB 和 VMC 各写各的映射，不共用代码。

## 要改什么 → 看哪里

| 想改的事 | 文件 |
|---|---|
| 新增 / 修改消息地址、协议版本、默认端口 | `VmbAddresses.cs`（版本号 `Version`）；同步改 [docs/vmb-protocol.md](../../docs/vmb-protocol.md) |
| 追踪器消息的解码 / 编码 | `VmbTrackerSource.cs` / `VmbTrackerOutput.cs`（`Info` 的发送间隔在输出里） |
| 姿态消息的解码 / 编码 | `VmbPoseSource.cs` / `VmbPoseOutput.cs` |
| 面捕消息的解码 / 编码 | `VmbFaceSource.cs` / `VmbFaceOutput.cs` |
| Hello 的发送间隔 | `VmbFramer.cs` |
| 版本检查、畸形计数、状态文字、速率、发布时机 | `VmbSourceBase.cs` |
| `End` 帧序号、输出状态 | `VmbOutputBase.cs` |
| 新增一种类型 | `VmbKind` 加一项，`VmbAdapterFactory` 的几个 switch 各加一支；加输入 / 输出类和 `vmb.*.<类型>` 文字 |
| 种类名、界面名称、注册 | `VmbAdapters.cs`；文字在 `Locales/*.json`（前缀 `vmb.`） |

## 协议

消息格式和约定见 [docs/vmb-protocol.md](../../docs/vmb-protocol.md)，那里是唯一的规范。改协议时按那里“修改协议”一节的步骤同时更新。

## 对外接口 / 约定

**注册**：`VmbAdapters.Register(registry)` 注册 `OscProtocol("vmb", …, 39590, 39590, () => new VmbFramer())` 和 6 个 `VmbAdapterFactory`（`vmb-tracker`、`vmb-pose`、`vmb-face` 各一个输入、一个输出；`Fields` 为空，设置恒为 `{}`；调用错误的 `Create*` 抛 `NotSupportedException`）。由 `Runtime` 的 `RuntimeAdapters.CreateRegistry` 调用。

**输入**（`ISource` + `IOscInput`，`ProtocolId = "vmb"`）：
- `HandleMessage` 只在认识这个地址（本类型的三个地址，或 `/VMB/Hello`）时返回 true；参数不对（畸形）也返回 true，但计入 `MalformedCount`，状态消息里会说明。其他类型的地址（例如姿态输入收到 `Tra/Pos` 或 `/VMB/Face/Val`）返回 false。
- **只在收到本类型的 `End` 时才 `Publish()`**，`EndPacket` 不做发布（只统计速率）。所以一帧被拆成多个包时仍一起生效；`End` 之前的数据在快照里看不到。条目时间戳是收到消息时的 `nowTicks`。
- **版本检查**：还没收到过 Hello 时照常解析。收到版本不一致的 Hello 后，`Status` 变为 Error（消息说明对方和本机的版本），并忽略数据消息（它们仍算"已识别"，不计畸形），直到收到一致的 Hello。`Start()` 会忘记之前的不一致。
- 追踪器：`Tra/Info` 先于 `Tra/Pos` 到达也能保留（设备信息存在帧里）；超过 `TrackerFrame.MaxDevices` 个设备的位姿被丢弃并计入 `DroppedCount`。只带速度、不带角速度的位姿，往返后角速度是零向量而不是 null。
- 姿态：不认识的骨骼名（包括 `Root`）丢弃并计入 `DroppedCount`（不算畸形，返回 true）。
- 面捕：不认识的条目名（包括 `Head`，头部只走 `Face/Head`）丢弃并计入 `DroppedCount`。一帧所有标量约 4 KB，发射器会拆成几个数据报，靠 `End` 一起生效（`LoopbackIntegrationTests` 覆盖）。
- 所有浮点参数必须是有限数，否则整条消息视为畸形。
- `Status`：`Start()` 后 Running；`RatePerSecond` = 每秒"本输入至少处理了一条消息"的包数；`Stop()` 后不再处理数据。
- **线程**：`HandleMessage` / `EndPacket` 在接收器线程；`Status`、各计数器可在任意线程读。

**输出**（`IOutput` + `IOscOutput`，`ProtocolId = "vmb"`）：
- `Encode(frame, sink)` 在发射器的调度线程上调用；先编码本帧所有存在的条目，至少发了一条时再发 `End`。帧类型不对抛 `ArgumentException`（发射器会计为错误）。追踪器输出发所有状态的设备（含 Lost / Invalid），先发 `Info`（如果到时间）再发 `Pos`。
- `Status`：`Start()` 后 Running；`FramesPerSecond` = 每秒 `Encode` 调用数；`EntryCount` = 最近一次发出的条目数。`Encode` 本身不看 Running 状态（发射器决定何时调用）。
- Hello 不是输出发的，是发射器每拍调用 `VmbFramer.EndFrame` 追加在最后。因此第一个包里数据比 Hello 先到，接收端在第一个 Hello 之前照常解析（见上）。

测试：`tests/VrMocapBox.Adapters.Vmb.Tests/VmbTests.cs`（直接调用 `HandleMessage`/`EndPacket` 和 `CollectingOscSink`，不开网络）。新增适配器的步骤见 [Core README](../VrMocapBox.Core/README.md)。
