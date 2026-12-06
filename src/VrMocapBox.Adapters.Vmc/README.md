# VrMocapBox.Adapters.Vmc

VMC 协议（OSC over UDP）的源与输出，以及我们的 `/VMB/*` 扩展消息（速度、设备信息）。Kind 均为 `vmc`。也是最小、最完整的适配器样例，写新适配器时可对照它。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| `VmcSource`：接收 VMC，解码为 `Root`、`Body/*`、`Face/*`、`Device/*` 通道 | OSC 字节编解码、UDP 收发、bundle 拆分——用 `VrMocapBox.Osc` |
| `VmcOutput`：把 `OutputFrame` 编码成 VMC bundle 发送 | 调度、路由、缓存最新值——`Core.Engine`/`ChannelStore` |
| 设置解析（容错）与字段描述符（`VmcAdapterFactory`） | 端口冲突校验、设置编解码——`Runtime`（通过 `IUdpPortClaim` 取得端口） |
| `/VMB/Tra/Vel`、`/VMB/Dev/Info` 扩展的收发 | 表情名映射（目前原样透传） |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Osc`。
- **禁止**引用 `Runtime`、`App`、`Cli`（适配器不能反向依赖应用层）。适配器之间尽量互不引用（唯一例外：`Adapters.Vmt` 复用 `Adapters.SteamVR` 的 OpenVR 连接）。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 新增/修改接收到的 VMC 地址如何变成通道 | `VmcSource.cs` 的 `Decode(OscMessage)`；地址常量在 `VmcAddresses.cs` |
| 输出每帧的消息内容与顺序 | `VmcOutput.cs` 的 `Send` / `EncodeToDatagrams` |
| 速度扩展 `/VMB/Tra/Vel`（100 ms 时效、补写姿态） | 源：`VmcSource`（`TryPatchPoseVelocity`）；输出：`VmcOutput`；协议说明 `docs/design.md` 10.1、`docs/osc-api.md` |
| 设备信息 `/VMB/Dev/Info` | 源：`VmcSource`（`ChannelStore.UpdateMetadata`）；输出：`VmcOutput`（首次立即，之后约 1 秒一次） |
| 设置项、默认值、取值范围 | `VmcSettings.cs`（`VmcSourceSettings`、`VmcOutputSettings`）；界面字段 `VmcAdapterFactory.SourceFields/OutputFields`（标签是 locale key，文字在 `Locales/*.json` 的 `vmc.field.*`） |
| 设备消息类型选择（`Hmd`/`Con`/`Tra`） | `VmcOutput.cs`（按 `metadata.DeviceClass`，`Unknown`/`TrackingReference` 走 `Tra`） |
| 端口冲突声明 | `VmcAdapterFactory` 的 `IUdpPortClaim` 实现 |
| 注册 | `VmcAdapterFactory.cs` 的 `VmcAdapters.Register`（注册源、输出两个工厂） |

## 对外接口 / 约定

**注册**：`VmcAdapters.Register(registry)`，注册两个 `VmcAdapterFactory`（`IsSource` 分别为 true/false；调用错误的 `Create*` 抛 `NotSupportedException`）；由 `Runtime` 的 `RuntimeAdapters.CreateRegistry` 调用。

**源设置**（JSON）`{ "port": 39540, "loopbackOnly": false }`
- 绑定失败 → `Status.State=Error` 且带消息，`Start()` 不抛异常；释放端口后可再次 `Start`。
- 解码：`Root/Pos` → `Root`（TrackedPose）；`Bone/Pos` → `Body/<name>`（BoneLocal）；`Blend/Val` → `Face/<name>`（Scalar，名称原样）；`Hmd|Con|Tra/Pos` → `Device/<serial>`（TrackedPose；元数据 DeviceClass 为 Hmd/Controller/Tracker，Serial=DisplayName=serial）。`OK`/`T`/`Blend/Apply` 不产生通道。
- 以 `/Local` 结尾的 `/VMC/Ext/...` 视为已知但忽略；其余未知地址计入 `UnknownAddressCount`（畸形的已知地址也计入）；`UnknownAddresses` 至多保留 32 个不同地址供界面诊断。
- 速度扩展：按序列号保存最近一次速度；写 Pose 时若速度在 100 ms 内则带上；Vel 晚于 Pos 到达时，若最新 Pose 也在 100 ms 内则补写（`TryPatchPoseVelocity`，保留姿态原时间戳）。单独的 Vel 不创建通道。
- 设备信息 `/VMB/Dev/Info`：元数据先记入 `_devInfo`（早于位姿到达时，创建通道即带正确元数据）；通道已存在且元数据不同则 `ChannelStore.UpdateMetadata`（位置不变，仅真正变化时触发 `ChannelsChanged`），所以输出会立刻看到新显示名。
- 每个源至多 2048 个不同通道（`MaxChannels`，超出丢弃并计入 `DroppedChannelCount`）。
- `RatePerSecond`（单位为包）来自接收器包计数在 0.5 s 定时器上的差分（约 0.5 s 延迟）。`Stop()` 不清空 Store。
- `Decode(OscMessage)` 与 `LocalPort`（`port=0` 时为临时端口）为 public，便于测试。
- **线程**：`Decode` 与 `Store` 写入在 `UdpOscReceiver` 的接收线程；状态/速率由 0.5 s `Timer` 线程更新。

**输出设置** `{ "host": "127.0.0.1", "port": 39539, "rateHz": 60, "maxDatagramSize": 1400, "sendVelocity": true }`（非法值回退默认；`rateHz` 上限 1000，`maxDatagramSize` 夹在 128–65000；界面只暴露 host/port/rateHz/sendVelocity）。
- 每帧顺序：`Root/Pos`、`Bone/Pos`…、`Hmd/Con/Tra Pos`、`/VMB/Tra/Vel`（仅 `sendVelocity` 且姿态带速度）、`/VMB/Dev/Info`（`State==Ok` 的 `Device/*`，首次立即，之后约 1 秒一次，`Start()` 时清空）、`Blend/Val`…、`Blend/Apply`（仅发送过 Blend 时）、`/VMC/Ext/T`（自 Start 起的秒数）、`/VMC/Ext/OK i:1`。只发送 `State==Ok` 的姿态；设备序列号 = `metadata.Serial ?? 路径后缀`。
- 顺序由 `OscBundleBuilder` 保证（跨数据报也保持）。
- `Start()` 在主机解析失败时设 Error 状态并**抛出**，让 `Engine` 报 `OutputFaulted` 且不启动调度线程。`Send` 在 `Core.Engine` 的输出调度线程上调用，帧只在调用期间有效。
- `EncodeToDatagrams(frame)` 是测试辅助（public）。

**新增适配器的步骤**见 [Core README](../VrMocapBox.Core/README.md#如何添加新的源输出完整步骤)。测试：`tests/VrMocapBox.Adapters.Vmc.Tests/VmcTests.cs`。
