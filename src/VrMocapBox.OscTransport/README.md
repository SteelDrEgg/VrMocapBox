# VrMocapBox.OscTransport

基于 OSC/UDP 的多类型协议（VMC、VMB）的**通用收发器**：一个监听套接字服务多个输入，一个发送目标服务多个输出。协议自己的内容（地址、编码、帧头帧尾）由各适配器提供，这里不知道任何具体协议。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| `OscReceiver`（`IReceiver`）：绑定 UDP、把每个包分发给所有挂上的 `IOscInput`、未知消息统计、包速率 | 具体地址的含义、解码成条目——在 `Adapters.Vmc` / `Adapters.Vmb` 的输入里 |
| `OscTransmitter`（`ITransmitter`）：每拍让所有 `IOscOutput` 编码进同一个 bundle，framer 收尾，然后发送；条目冲突检测 | 编码成什么消息、帧头帧尾（`/VMC/Ext/OK` 等）——在输出和 `IOscFramer` 里 |
| 接口：`IOscInput`、`IOscOutput`、`IOscSink`、`IOscFramer`；`OscProtocol`（`IProtocol` 的 OSC 实现，供适配器注册） | 收发器的增删、端口选择、设置校验——在 `Runtime`（`TransceiverService`） |
| `CollectingOscSink`：把消息收集成列表的 `IOscSink`（测试、诊断用） | 调度（发射器多久调用一次 `Transmit`）——由 `Core.Engine` 决定 |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Osc`。
- **禁止**依赖任何 `Adapters.*`、`Runtime`、`App`、`Cli`。适配器反过来依赖本项目（`Adapters.Vmc`、`Adapters.Vmb`）。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 接收器：绑定、仅本机、分发顺序、未知消息规则、速率 | `OscReceiver.cs`（底层收包在 `Osc.UdpOscReceiver`，它提供按包的 `PacketStarted` / `PacketCompleted` 事件） |
| 发射器：编码流程、framer 调用时机、冲突检测、错误统计 | `OscTransmitter.cs`（内部类 `TickSink`） |
| 新协议要接入 | 适配器里 `registry.RegisterProtocol(new OscProtocol(id, label, 默认接收端口, 默认发送端口, framer 工厂, 控制地址))`，输入实现 `ISource` + `IOscInput`，输出实现 `IOutput` + `IOscOutput` |
| 状态文字 | `Locales/zh-CN.json`、`Locales/en-US.json`（key 前缀 `osctransport.`） |

## 行为约定

接收器：
- `Start()` 不抛异常：绑定失败时 `Status.State = Error`，消息含端口和原因。可重复 Start/Stop；`LocalPort` 是实际端口（设置端口为 0 时是临时端口，测试用）；`Dispose` 幂等。
- `LoopbackOnly` 绑 127.0.0.1，否则 0.0.0.0。
- 每个包取一次 `Stopwatch.GetTimestamp()` 作为 `nowTicks`，按顺序把每条消息交给**所有**输入（`HandleMessage`，各自 try/catch，异常计入 `InputErrorCount`）；包处理完后对每个输入调用一次 `EndPacket`（畸形包和没有输入认识任何消息的包也一样）。输入在 `EndPacket` 里发布帧。
- 一条消息**没有任何输入返回 true、且不是协议的控制地址**时计为未知：`UnknownMessageCount` 加一，地址记入 `UnknownAddresses`（最多 32 个不同地址，排序后返回）。畸形包计入未知消息数（不记地址）。
- `Attach` 的源不是 `IOscInput` 时抛 `ArgumentException`；`Attach`/`Detach` 线程安全，随时可调（写时复制数组）。
- `Status.PacketsPerSecond` 在读取 `Status` 时按不少于 1 秒的窗口计算。

发射器：
- `Start()` 创建 `UdpOscSender`，主机无法解析时**照样抛出**（Engine 会报 Faulted）。
- `Transmit(frames, now)`：`frames` 为空什么都不发。否则每个输出（必须是 `IOscOutput`，否则计错误）依次 `Encode` 进同一个 `OscBundleBuilder`（各自 try/catch，一个输出抛异常不影响其他输出），然后 `IOscFramer.EndFrame` 只调用一次且在最后，最后 Flush 并发送所有数据报（超过 `maxDatagramSize` 自动拆分）。
- `IOscSink.HasSent(address)`：本拍任何输出（含前面的 framer 之前的输出）发过该地址即为 true。
- 冲突检测：本拍至少有两个输出时，对首个参数是字符串的消息，按 `(地址, 首个字符串参数)` 记录发送者；另一个输出再发同一个键时产生 `EntryConflict("地址|参数", 先发的输出 id, 后发的输出 id)`。`Status.Conflicts` 返回最近 2 秒内出现过的冲突（去重）。同一个输出重复发送、framer 发的消息都不算冲突。
- `EncodeToDatagrams(frames, nowTicks)`：测试缝，不需要 `Start`，走和 `Transmit` 相同的编码路径但不发送，返回数据报副本。

## 对外接口

- `IOscInput`：`HandleMessage(message, nowTicks)`、`EndPacket(nowTicks)`（在接收线程上调用）。
- `IOscOutput`：`Encode(frame, sink)`（在发射器的调度线程上调用）。
- `IOscSink`：`NowTicks`、`Add(address, args)`（无分配）、`Add(OscMessage)`、`HasSent(address)`。
- `IOscFramer`：`EndFrame(sink)`；每个发射器一个实例，可以有状态。
- `OscProtocol`、`OscReceiver`、`OscTransmitter`、`CollectingOscSink`。
- 测试：`tests/VrMocapBox.OscTransport.Tests`。
