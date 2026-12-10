# VrMocapBox.Osc

OSC 1.0 编解码、bundle 拆分打包、UDP 收发。**与 Core 无关的纯协议/传输层**，只处理字节和 OSC 值，不知道类型、帧、源、输出。

项目关系：`Osc`（本项目，纯编解码和 UDP）← `OscTransport`（把它接到 Core 的 `IReceiver`/`ITransmitter` 上，通用收发器）← `Adapters.Vmc` / `Adapters.Vmb`（协议内容）。`Osc` 仍然不知道 Core，也不知道上层。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| OSC 消息/bundle 的数据类型（`OscMessage`、`OscBundle`、`OscArg`、`OscNil`、`OscTimeTag`） | VMC / VMT 等具体地址的含义——在 `Adapters.Vmc`、`Adapters.Vmt` |
| 解码（`OscParser`）与编码（`OscWriter`） | 类型、路由、坐标系 |
| 按最大数据报大小打包成 bundle（`OscBundleBuilder`，默认 1400 字节） | 发送频率、调度——由输出所在的 `Core.Engine` 线程决定 |
| UDP 接收循环（`UdpOscReceiver`）、UDP 发送（`UdpOscSender`）、端口占用探测 | 设置 JSON、profile |

## 依赖 / 禁止依赖

- 依赖：无（仅 BCL）。
- **禁止**引用 `Core`、任何 `Adapters.*`、`Runtime`、`App`、`Cli`。保持它是只依赖 BCL 的叶子项目，任何适配器或测试都能单独复用。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 支持新的 OSC 参数类型标签 | `OscTypes.cs`（`OscArg`）、`OscParser.cs`（解码）、`OscWriter.cs`（`GetSize` 与 `Write` 两处都要改） |
| 解码的容错、bundle 嵌套深度上限（`MaxBundleDepth`=16）、畸形包处理 | `OscParser.cs` |
| 数据报大小限制、bundle 内消息顺序、超大单条消息的处理 | `OscBundleBuilder.cs`（顺序跨数据报保持；单条过大时单独作为裸消息发出） |
| UDP 接收：绑定、`SocketException` 退避、Windows 的 `WSAECONNRESET` | `UdpOscReceiver.cs`、`OscSocketHelpers.cs` |
| UDP 发送：主机解析、`SetTarget`、发送错误计数 | `UdpOscSender.cs` |
| “端口是否被占用”检查（UI 校验用） | `UdpOscReceiver.IsPortAvailable` |

## 对外接口 / 约定

- 解码：`OscParser.Parse(packet, onMessage)`（bundle 逐条展开回调）、`TryParse`。
- 编码：`OscWriter.Write/TryWrite/ToBytes`；先 `GetSize` 再写入 `Span<byte>`，热路径无分配。
- 打包：`OscBundleBuilder`：`Add`/`AddMessage` → `Flush()`（返回的数据报在下次 `Add`/`Reset` 之前有效）；**非线程安全**，稳态无分配（内部 arena 只增长一次）。
- 接收：`new UdpOscReceiver(port, loopbackOnly)`，`Start()` 绑定失败抛 `OscBindException`；收包在专用后台线程（`OscReceiver:<端口>`）上，`MessageReceived` 事件在该线程触发，处理器异常被吞并计入 `HandlerErrors`；另有按包的事件 `PacketStarted`（包到达、其消息之前）和 `PacketCompleted(bool wellFormed)`（其全部消息之后），供 `OscTransport` 做"每包一次 EndPacket"；连续 `SocketException` 超过 3 次后每次休眠 10 ms；`LocalPort` 为实际端口（`port=0` 时为临时端口）；`Stop()`/`Dispose()` 会等待线程结束（最多 2 秒）。统计：`PacketsReceived`/`MessagesReceived`/`MalformedPackets`/`BytesReceived`。
- 发送：`new UdpOscSender(host, port)`，`Send(datagram)` 返回是否成功，统计 `PacketsSent`/`BytesSent`/`SendErrors`/`LastError`。
- 测试：`tests/VrMocapBox.Osc.Tests`（`OscCodecTests`、`OscBundleBuilderTests`、`UdpTests`）。
- 基于 OSC 的 VMB 协议见 [docs/vmb-protocol.md](../../docs/vmb-protocol.md)。
