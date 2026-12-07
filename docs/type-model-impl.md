# 类型模型改造：实施计划

> 配套设计稿：[type-model-plan.md](type-model-plan.md)（讲"为什么"和"是什么"）。本文讲"怎么做"：接口、文件归属、验收标准。
> 分支：`type-model`。所有任务都在这个分支上做，按 MVP 阶段的约定**不做兼容**：旧配置、旧字段、旧测试直接删掉或改写，不做迁移。

## 0. 现状：已经完成的骨架

下面这些已经写好、能编译、测试通过，是所有任务的共同基础。**除非任务明确写了可以改，否则不要改这些文件**；发现接口确实不合适，在任务报告里写明，不要自己绕开。

| 位置 | 内容 |
|---|---|
| `src/VrMocapBox.Core/DataTypes.cs` | `EntryKey`、`EntryInfo`、`EntryValue`、`DataType`、`Frame`、`Frame<TSelf>` |
| `src/VrMocapBox.Core/FrameStore.cs` | `FrameStore`（共享帧 + 条目列表）、`FrameStore<TFrame>`（`Working` + `Publish()`） |
| `src/VrMocapBox.Core/TrackerType.cs` | 追踪器类型：`TrackerType`、`TrackerFrame`（序列号 → 位姿 + 类别 + 显示名） |
| `src/VrMocapBox.Core/PoseType.cs` | 姿态类型：`HumanBone`（Unity HumanBodyBones 顺序）、`PoseType`、`PoseFrame`（骨骼 + `Root`） |
| `src/VrMocapBox.Core/FaceType.cs` | 面捕类型：`FaceKey`（88 个 UE + 10 个眼部值）、`FaceType`、`FaceFrame`（含 `Head`） |
| `src/VrMocapBox.Core/Values.cs` | `RigidTransform`、`TrackedPose`、`DeviceClass`、`TrackingState` |
| `src/VrMocapBox.Core/Endpoints.cs` | `ISource`、`IOutput`、`IScheduledOutput`、`SourceStatus`、`OutputStatus` |
| `src/VrMocapBox.Core/Transceivers.cs` | `IReceiver`、`ITransmitter`、`IProtocol`、`ReceiverSettings`、`TransmitterSettings`、各自的状态、`EntryConflict`、`OutputFrame` |
| `src/VrMocapBox.Core/RoutingTable.cs` | 按条目的路由表，`GetPlan` 给 Engine 每拍用 |
| `src/VrMocapBox.Core/Engine.cs` | 四种节点、连接关系、两种调度、`BuildFrame` |
| `src/VrMocapBox.Core/Profiles.cs` | `IAdapterFactory`（新增 `DataType`、`ProtocolId`）、`AdapterRegistry`（新增协议）、配置文件格式和 `ProfileSerializer` |
| `src/VrMocapBox.OscTransport/OscTransport.cs` | `IOscInput`、`IOscSink`、`IOscOutput`、`IOscFramer`、`OscProtocol`（完整） |
| `src/VrMocapBox.OscTransport/OscReceiver.cs`、`OscTransmitter.cs` | **桩**，由任务 A 实现 |
| `src/VrMocapBox.OscTransport/CollectingOscSink.cs` | 测试用的 `IOscSink`：把消息收集成列表 |
| `src/VrMocapBox.Adapters.SteamVR` | 已改成产出追踪器类型（参考写法：自带收发的输入） |
| `src/VrMocapBox.Adapters.Vmt` | 已改成接收追踪器类型、实现 `IScheduledOutput`（参考写法：自带收发的输出）。配置里的 `trackers[].path` 改名为 `serial` |
| `tests/VrMocapBox.Core.Tests` | 新模型的单元测试，含各种假对象（`TestDoubles.cs`） |

删除了：`ChannelPath`、`ChannelType`、`ChannelDescriptor`、`ChannelMetadata`、`ChannelStore`、`ChannelGrouping`、`HumanBones`、`ConverterRegistry`、`BoneLocal`（改为 `RigidTransform`）、`OutputFrame` 旧类（同名的新 `OutputFrame` 是"输出 + 合并帧"的结构体）、`Param/*`。

**目前不能编译的项目**：`Adapters.Vmc`、`Runtime`、`App`、`Cli` 及其测试。它们分别由下面的任务改造。

## 1. 所有任务共同遵守的约定

- **构建命令**（Git Bash）：`export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"`，然后 `dotnet build <项目>` / `dotnet test <测试项目>`。PATH 里的 `C:\Program Files\dotnet` 没有 SDK，必须用用户目录下的。整个解决方案在第 2 波之前编译不过，**只构建自己负责的项目和测试**。
- **只改自己负责的文件**（每个任务列了"文件归属"）。需要改别人的文件时，不要改，写进报告。
- 换行用 LF；C# 风格照抄周围代码（文件级 namespace、`sealed`、XML 注释写英文）。
- **界面和状态文字不写死**：放进项目的 `Locales/zh-CN.json` 和 `Locales/en-US.json`（两个文件 key 完全一致，key 以项目前缀开头）。现有约定见 `src/VrMocapBox.Core/README.md` "如何添加新的源/输出"第 3 步。
- 每个 `src/` 项目必须有 `README.md`（结构照抄现有 README：职责/不负责、依赖、要改什么看哪里、对外接口）。
- 时间戳一律是 `Stopwatch.GetTimestamp()` 的 tick；0 表示条目不存在。
- 坐标一律是 Unity 左手系、米。
- 测试用 xUnit，风格照抄现有测试。网络测试用回环地址和端口 0（临时端口）。
- 完成后在自己的 worktree 分支上**提交**（一个或几个 commit 都行，消息用英文，末尾加 `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`），不要 push，不要合并到 `type-model`。报告里写：做了什么、跑了哪些测试（结果）、偏离计划的地方、发现的问题。

## 2. 核心模型速览（细节以代码和 XML 注释为准）

**类型与帧。** `DataType` 是语义类型（引用相等）。`Frame` 是某个类型在某一时刻的数据：一组条目，每个条目有值和时间戳。固定集合的类型（姿态、面捕）用 `EntryKey.Index` 做数组下标；开放集合的类型（追踪器、VMC 原始）用名字。

**输入（`ISource`）。** 有一个 `FrameStore<TFrame>`：
```csharp
var w = _frames.Working;              // 只有本输入的线程能碰
w.SetBone(HumanBone.Hips, t, now);    // 写条目（带时间戳）
_frames.Publish();                    // 每个包 / 每次轮询结束时调用一次：锁内整帧拷贝到共享帧
```
`ISource.Frames.Entries` 是产生过的所有条目（`EntryInfo`：key、标签、分组），给界面和路由用；`EntriesChanged` 事件在条目增加或描述变化时触发。

**输出（`IOutput`）。** `InputType` 是接收的类型。两种：
- 自带收发：实现 `IScheduledOutput`（`RateHz` + `Send(Frame, long now)`），Engine 按频率调用。参考 `VmtOutput`。
- 挂在发射器上：`ProtocolId` 不为 null，实现协议相关的编码接口（OSC 协议是 `IOscOutput.Encode(Frame, IOscSink)`），由发射器每拍调用。

**接收器 / 发射器。** 只给多类型协议（VMC、VMB）用。`IProtocol` 由适配器注册（`AdapterRegistry.RegisterProtocol`），负责创建接收器和发射器。OSC 协议统一用 `OscProtocol`。Engine 记录"哪个输入挂在哪个接收器上""哪个输出挂在哪个发射器上"：
```csharp
engine.AddSource(source, receiverId);      engine.SetReceiver(sourceId, receiverId or null);
engine.AddOutput(output, transmitterId);   engine.SetTransmitter(outputId, transmitterId or null);
engine.ReceiverOf(sourceId); engine.SourcesOf(receiverId); engine.TransmitterOf(outputId); engine.OutputsOf(transmitterId);
engine.ReplaceSource(fresh) / ReplaceOutput / ReplaceReceiver / ReplaceTransmitter   // 同 id 换实例，保留路由和连接
```

**路由。** `RoutingTable` 记录"输出 + 条目名 ← 输入"。只能在类型相同的输入和输出之间建立（`engine.CanRoute`）；`RoutingTable` 本身不检查类型，由调用方（`RoutingService`、`ProfileSerializer`）保证。

**调度。** 每个 `IScheduledOutput` 一个线程；每个启动成功的发射器一个线程，每拍对挂在上面的每个输出 `BuildFrame`，然后一起交给 `ITransmitter.Transmit`。

## 3. 端点种类（kind）一览

| kind | 方向 | 类型 | 协议 | 设置字段 | 负责任务 |
|---|---|---|---|---|---|
| `steamvr` | 输入 | 追踪器 | 自带 | 同现在 | 已完成 |
| `vmt` | 输出 | 追踪器 | 自带 | 同现在（`trackers[].serial`） | 已完成 |
| `vmc` | 输入 / 输出 | VMC（原始），adapter 内定义的类型 `vmc-raw` | `vmc` | 无 | B |
| `vmc-tracker` | 输入 / 输出 | 追踪器 | `vmc` | 无 | B |
| `vmc-pose` | 输入 / 输出 | 姿态 | `vmc` | 无 | B |
| `vmb-tracker` | 输入 / 输出 | 追踪器 | `vmb` | 无 | C |
| `vmb-pose` | 输入 / 输出 | 姿态 | `vmb` | 无 | C |

这次**不做**：任何面捕的输入和输出（PaperTracker、VRCFT、iFacialMocap、VRM 面捕（VMC）、VMB 面捕）。面捕类型只在 Core 里定义好。

界面名称（中文；英文由任务自己翻译）：

| kind | 输入名 | 输出名 | 卡片徽标（ShortLabel） |
|---|---|---|---|
| `vmc` | VMC（原始） | VMC（原始） | VMC 原始 |
| `vmc-tracker` | VMC 追踪器 | VMC 追踪器 | VMC 追踪器 |
| `vmc-pose` | VMC 姿态 | VMC 姿态 | VMC 姿态 |
| `vmb-tracker` | VMB 追踪器 | VMB 追踪器 | VMB 追踪器 |
| `vmb-pose` | VMB 姿态 | VMB 姿态 | VMB 姿态 |

协议默认端口：`vmc` 接收 39540、发送 39539；`vmb` 接收和发送都是 39590（39580/39581 已被 VMB 驱动占用）。

## 4. 配置文件格式

```json
{
  "receivers": [
    { "id": "vmc-rx-1", "protocol": "vmc", "alias": "VMC :39540", "port": 39540, "loopbackOnly": false }
  ],
  "transmitters": [
    { "id": "vmc-tx-1", "protocol": "vmc", "alias": "Warudo", "host": "127.0.0.1", "port": 39539, "rateHz": 60 }
  ],
  "sources": [
    { "id": "vmc-pose-in-1", "kind": "vmc-pose", "name": "VMC 姿态", "settings": {}, "transceiver": "vmc-rx-1" },
    { "id": "steamvr-in-1", "kind": "steamvr", "name": "SteamVR", "settings": { "rateHz": 60, "excludeVirtual": true } }
  ],
  "outputs": [
    { "id": "vmc-pose-out-1", "kind": "vmc-pose", "name": "到 Warudo", "settings": {}, "transceiver": "vmc-tx-1" }
  ],
  "routes": [
    { "outputId": "vmc-pose-out-1", "entry": "Hips", "sourceId": "vmc-pose-in-1" }
  ],
  "entryTimeoutSeconds": 1
}
```

- id 在四种节点之间全局唯一。端点 id 规则不变（`<kind>-in-N` / `<kind>-out-N`）；收发器 id 是 `<protocol>-rx-N` / `<protocol>-tx-N`。
- 条目名：姿态是 `Root` 和 `HumanBone` 的名字；面捕是 `FaceKey` 的名字和 `Head`；追踪器是序列号；VMC（原始）是"地址|首个字符串参数"（没有字符串参数时只有地址）。

## 5. 协议细节

### 5.1 VMC（只按官方协议）

参考 <https://protocol.vmc.info/specification>。所有 VMC 节点只收发官方消息，删除 `/VMB/Tra/Vel`、`/VMB/Dev/Info`。

| 地址 | 参数 | 谁处理 |
|---|---|---|
| `/VMC/Ext/OK`、`/VMC/Ext/T`、`/VMC/Ext/Blend/Apply` | — | 协议控制消息（`OscProtocol` 的 `controlAddresses`），永远不算未知；输入不存；由 `VmcFramer` 发 |
| `/VMC/Ext/Root/Pos` | `s` + `fff ffff`（后面可能还有缩放/偏移等参数） | 姿态输入：只读前 8 个参数，写 `Root`；原始输入：原样存 |
| `/VMC/Ext/Bone/Pos` | `s:骨骼名` + `fff ffff` | 姿态输入：`PoseType.TryParseBone`，不认识的骨骼名丢弃，计入该输入自己的统计（显示在状态消息里），返回 true |
| `/VMC/Ext/Hmd/Pos`、`/Con/Pos`、`/Tra/Pos` | `s:序列号` + `fff ffff` | 追踪器输入：类别分别是 Hmd、Controller、Tracker（`SetInfo(serial, cls, null)`）；`…/Pos/Local` 变体识别但忽略（返回 true） |
| `/VMC/Ext/Blend/Val` 及其他所有地址 | — | 只有原始输入处理 |

- **VmcFramer**（每个发射器一个）：`EndFrame` 时，若本拍 `sink.HasSent("/VMC/Ext/Blend/Val")` 则加 `/VMC/Ext/Blend/Apply`；然后加 `/VMC/Ext/T f:秒`（从 framer 创建起算）；最后加 `/VMC/Ext/OK i:1`。
- **VMC 姿态输出**：`Root` → `/VMC/Ext/Root/Pos s:"root" fff ffff`；每根存在的骨骼 → `/VMC/Ext/Bone/Pos s:骨骼名 fff ffff`。
- **VMC 追踪器输出**：只发 `State == Ok` 的；类别 Hmd → `Hmd/Pos`，Controller → `Con/Pos`，其余 → `Tra/Pos`；第一个参数是序列号。不发速度。
- **VMC 原始**：类型 `VmcRawType`（id `vmc-raw`，在 VMC 适配器里定义）。帧是"键 → 最新的 `OscMessage` + 时间戳"，键 = `地址|首个字符串参数`（首参数不是字符串时键就是地址）。最多 2048 个键，超出丢弃并计数。分组：地址去掉 `/VMC/Ext/` 前缀（例如 `Bone/Pos`）；标签：首个字符串参数（没有就用地址）。输出原样转发每条存在的消息。
- 姿态输出和原始输出用同一套键（`/VMC/Ext/Root/Pos|root`、`/VMC/Ext/Bone/Pos|Hips`），所以两者挂在同一个发射器上发了同一根骨骼时，发射器能报冲突。

### 5.2 VMB（版本 `"1"`）

OSC over UDP，消息定稿如下（所有位置/旋转都是 Unity 左手系，米；旋转是四元数 x y z w）：

| 地址 | 参数 | 说明 |
|---|---|---|
| `/VMB/Hello` | `s:版本` | `VmbFramer` 在第一拍和之后每 ≥1 秒发一次；当前版本 `"1"` |
| `/VMB/Tra/Pos` | `s:序列号` `f f f` `f f f f` `i:状态` [`f f f:速度` `f f f:角速度`] | 状态 = `TrackingState` 的整数值。`Velocity` 有值时带 6 个速度参数（`AngularVelocity` 没值时补 0）；共 9 或 15 个参数，其他个数视为畸形 |
| `/VMB/Tra/Info` | `s:序列号` `i:设备类别` `s:显示名` | 设备类别 = `DeviceClass` 的整数值；显示名为空串表示没有。某个序列号第一次出现在帧里时立即发，之后每个序列号最多每秒一次 |
| `/VMB/Tra/End` | `i:帧序号` | 每个输出每拍一条（只在本拍发了至少一个条目时发），帧序号按输出递增 |
| `/VMB/Pose/Root` | `f f f` `f f f f` | |
| `/VMB/Pose/Bone` | `s:骨骼名` `f f f` `f f f f` | 骨骼名用 `HumanBone` 的名字 |
| `/VMB/Pose/End` | `i:帧序号` | 同上 |
| `/VMB/Face/Val`、`/VMB/Face/Head`、`/VMB/Face/End` | — | **保留**，这次不实现 |

- 接收端：输入收到本类型的 `End` 时才 `Publish()`（`EndPacket` 什么都不做）。条目时间戳用收到消息时的 `nowTicks`。
- 版本：输入处理 `/VMB/Hello`（返回 true）。还没收到过 Hello 时照常解析；收到版本不一致的 Hello 后，状态变为 Error（消息说明双方版本），并忽略数据消息，直到收到一致的 Hello。
- 没有发送方标识；多台机器发往同一端口不做处理；不带空间概念。

## 6. 任务

依赖关系决定分三波。每波内的任务并行，各自在独立的 worktree 里做。

```
第 1 波（并行）：A OscTransport    B VMC 适配器    C VMB 适配器
                      └──────────────┴───────────────┘
                                     ▼ 合并
第 2 波：         D Runtime + CLI + samples
                                     ▼ 合并
第 3 波（并行）：E App 界面          F 文档
                                     ▼ 合并、整体验证（主会话）
```

### 任务 A：OscTransport（通用 OSC 接收器和发射器）

**文件归属**：`src/VrMocapBox.OscTransport/**`（`OscTransport.cs` 的接口签名不要改）、`src/VrMocapBox.Osc/**`（需要时可以改，例如给 `UdpOscReceiver` 加一个按包回调的事件）、`tests/VrMocapBox.Osc.Tests/**`、新建 `tests/VrMocapBox.OscTransport.Tests/**`（加进 `VrMocapBox.slnx` 的 `/tests/` 文件夹）。

**OscReceiver**（实现 `IReceiver`）：
- `Start()`：绑定 UDP（`LoopbackOnly` 时绑 127.0.0.1，否则 0.0.0.0），不抛异常，失败写进 `Status`（Error + 本地化消息，含端口和原因）。可以重复 Start/Stop。`LocalPort` 返回实际端口（测试用端口 0）。
- 每个包：取一次 `Stopwatch.GetTimestamp()` 作为 `nowTicks`；按顺序把每条消息交给所有已挂上的输入（`IOscInput.HandleMessage`，各自 try/catch 计数）；**没有任何输入返回 true、且不是控制消息**的，计为未知（`UnknownMessageCount`，并记录最多 32 个不同地址到 `UnknownAddresses`，排序后返回）；包处理完后对每个输入调用一次 `EndPacket(nowTicks)`。畸形包计入未知消息数。
- `Attach` 不是 `IOscInput` 时抛 `ArgumentException`；`Attach`/`Detach` 线程安全，随时可调（写时复制数组）。
- `Status`：`PacketsPerSecond`（按秒测量）、状态消息"正在监听 UDP 端口 N"（本机）之类。
- `Dispose` 幂等。

**OscTransmitter**（实现 `ITransmitter`）：
- `Start()`：创建 `UdpOscSender(host, port)`，解析失败照样抛出（Engine 会报 Faulted）。
- `Transmit(frames, now)`：`frames` 为空时什么都不发。否则用一个 `OscBundleBuilder(maxDatagramSize)`：依次对每个 `frame.Output`（必须是 `IOscOutput`，否则计错误）调用 `Encode(frame.Frame, sink)`（各自 try/catch，异常计错误、记最后一条消息，不影响其他输出），然后调用一次 `framer?.EndFrame(sink)`，最后 Flush 并发送所有数据报。
- sink 记录本拍发过的地址（`HasSent`）。**冲突检测**：本拍有 ≥2 个输出时，对首个参数是字符串的消息，按 `(地址, 首个字符串参数)` 记录是哪个输出发的；另一个输出再发同一个键时记一条 `EntryConflict(key: "地址|参数", firstOutputId, secondOutputId)`。`Status.Conflicts` 返回最近 2 秒内出现过的冲突（去重）。framer 发的消息不参与冲突检测。
- `Status`：每秒帧数、错误数（发送错误 + 编码错误）、状态消息"正在发送到 host:port"。
- 测试缝：`public IReadOnlyList<byte[]> EncodeToDatagrams(ReadOnlySpan<OutputFrame> frames, long nowTicks)`，不需要 Start，走和 `Transmit` 相同的编码路径但不发送。

**README**：写 `src/VrMocapBox.OscTransport/README.md`；在 `src/VrMocapBox.Osc/README.md` 里注明新的项目关系（Osc 仍是纯协议层，不知道 Core）。

**验收测试**（至少）：
- 两个输入挂在一个接收器上，各自只处理自己的地址；一个包里的多条消息只触发一次 `EndPacket`；
- 只有所有输入都不认识的地址才算未知；控制地址不算未知；未知地址最多 32 个；
- `LoopbackOnly` 的接收器绑定在回环地址上；端口被占用时 `Status` 是 Error 且 `Start` 不抛；
- Detach 后不再收到消息；Attach 非 `IOscInput` 抛异常；
- 发射器：两个输出的消息合在一次发送里，framer 只调用一次且在最后；`HasSent` 生效；没有输出时不发送；一个输出 `Encode` 抛异常不影响另一个；冲突检测只针对首参数为字符串的消息，同一输出重复发不算冲突；
- 端到端：发射器 → 回环 UDP → 接收器 → 输入，数据完整（含被拆成多个数据报的大帧）。

### 任务 B：VMC 适配器拆分

**文件归属**：`src/VrMocapBox.Adapters.Vmc/**`、`tests/VrMocapBox.Adapters.Vmc.Tests/**`。可以读但不要改 Core 和 OscTransport。

- csproj 加对 `VrMocapBox.OscTransport` 的引用。删除 `VmcSource`、`VmcOutput`、`VmcSettings` 及所有 `/VMB/*` 相关代码和文字。
- 按 5.1 节实现：`VmcRawType` + `VmcRawFrame`、三种输入（实现 `ISource` + `IOscInput`，`ProtocolId => "vmc"`）、三种输出（实现 `IOutput` + `IOscOutput`，`ProtocolId => "vmc"`）、`VmcFramer`、`VmcAddresses`（含 `Control` 集合）。
- `VmcAdapters.Register(registry)`：注册 `OscProtocol("vmc", …, 39540, 39539, () => new VmcFramer(), VmcAddresses.Control)` 和 6 个工厂（每个 kind 的输入、输出各一个工厂；`Fields` 为空；`DataType`、`ProtocolId` 按第 3 节）。名称见第 3 节。
- 输入的行为：
  - `HandleMessage` 只在本输入认识这个地址时返回 true；参数不对（畸形）也返回 true，但计入本输入的"畸形消息"计数；
  - 改动了工作帧时，在 `EndPacket` 里 `Publish()`；
  - `Status`：Start 后 Running，`RatePerSecond` = 每秒"本输入至少处理了一条消息"的包数；有畸形消息、丢弃的骨骼名或超出上限的键时，状态消息里说明（例如"已忽略 3 个未知骨骼名"）；
  - `GetSettings()` 返回 `{}`。
- 输出的行为：`Encode` 里按 5.1 节写消息；`Status.EntryCount` = 本拍发出的条目数；`FramesPerSecond` 按秒测量 `Encode` 调用次数；`Start/Stop` 只改状态。
- **验收测试**：每种输入的解码（含畸形参数、未知骨骼名、`/Local` 变体、键上限）；每种输出的编码（用 `CollectingOscSink`）；`VmcFramer`（有/无 Blend/Val 时的 Apply、T、OK 顺序在最后）；原始输入 → 原始输出往返保持消息不变；姿态输出和原始输入的键一致（`/VMC/Ext/Bone/Pos|Hips`）；工厂注册（6 个工厂 + 1 个协议，kind、类型、协议都对）。删除旧的 VMC 测试中不再适用的部分。
- 重写 `src/VrMocapBox.Adapters.Vmc/README.md`。

### 任务 C：VMB 适配器（新项目）

**文件归属**：新建 `src/VrMocapBox.Adapters.Vmb/**`、`tests/VrMocapBox.Adapters.Vmb.Tests/**`，并把两个项目加进 `VrMocapBox.slnx`（只加这两行，别的不动）。可以读但不要改 Core、OscTransport、其他适配器。

- 项目只引用 `Core`、`Osc`、`OscTransport`。命名空间 `VrMocapBox.Adapters.Vmb`。locale key 前缀 `vmb.`。
- 按 5.2 节实现：`VmbAddresses`、`VmbFramer`（Hello）、`vmb-tracker` 输入/输出、`vmb-pose` 输入/输出、`VmbAdapters.Register(registry)`（注册 `OscProtocol("vmb", …, 39590, 39590, () => new VmbFramer())` 和 4 个工厂）。
- 输入、输出的状态、设置、畸形消息处理和任务 B 相同；另外实现版本检查（5.2 节）。
- **验收测试**：追踪器带/不带速度的往返（输出 Encode → 输入 HandleMessage → `Publish` 后的帧相等，含状态、类别、显示名）；`Info` 的发送时机（首次立即、之后每秒最多一次）；只在 `End` 时发布（`End` 之前快照里看不到新数据）；帧序号递增；版本不一致时 Error 且不解析、恢复后继续；Hello 的发送间隔；畸形消息（参数个数不对）计数；工厂注册。
- 写 `src/VrMocapBox.Adapters.Vmb/README.md`，包含 5.2 节的完整消息表。

### 任务 D：Runtime、CLI、samples（第 2 波，依赖 A、B、C）

**文件归属**：`src/VrMocapBox.Runtime/**`、`src/VrMocapBox.Cli/**`、`tests/VrMocapBox.Runtime.Tests/**`、`samples/**`。

- `RuntimeAdapters.CreateRegistry`：加 `VmbAdapters.Register`；csproj 引用 `Adapters.Vmb`。
- `EngineHost`：
  - 监听 `Engine.Faulted`（原 `OutputFaulted`，现在也包括发射器）、每个输入的 `Frames.EntriesChanged`（原 `ChannelsChanged`，计数器改名 `EntriesVersion`）。
  - `ReplaceSource/ReplaceOutput` 改用 `Engine.ReplaceSource/ReplaceOutput`（路由和连接自动保留，不用再手动恢复）。
  - `AddSource/AddOutput` 增加可选的收发器 id 参数。
  - 新增收发器的增删改，都转给 `Engine`，同样标记 dirty、增加版本号。
- 新增 `TransceiverService`（给界面用的收发器管理，不含任何界面类型）：
  - 列出某协议的接收器 / 发射器，以及每个的使用者（输入或输出列表）和状态；
  - `CreateReceiver(protocol)`：自动选一个没被占用的端口（从协议默认端口开始往上找：不和其他接收器冲突、不和 `IUdpPortClaim` 输入冲突、本机可绑定），别名默认 `"<协议名> :<端口>"`；`CreateTransmitter(protocol)`：默认 `127.0.0.1` + 协议默认发送端口，别名默认 `"<协议名> → 127.0.0.1:<端口>"`；
  - 修改设置（通过 `Engine.Replace*`）；校验：端口 1–65535 且不冲突、频率 0–1000、主机非空、别名非空；
  - 删除：**正在使用的不能删**（返回错误和使用者列表）；没人用的保留，界面上显示"未使用"。
- `EndpointValidator`：端口检查改为同时考虑接收器和 `IUdpPortClaim` 输入；删除 VMC 相关的特殊处理。
- `RoutingService`：全部改为条目（`EntryKey`/`EntryInfo`）；只允许类型相同的输入和输出之间路由（`Engine.CanRoute`）；单元格信息、输出的路由列表（选项只列类型相同且有这个条目的输入）、警告（姿态输出的 `Root` 和 `Hips` 来源不同时警告，沿用现有文字）。
- `EndpointInfo`：输入地址显示接收器别名（没有挂接收器时显示"未选择接收器"）；输出目标显示发射器别名或 `host:port`；`NetworkListenPorts` 改为"非仅本机的接收器端口 + `IUdpPortClaim` 输入的端口"；删除 `VmcSource` 特例（未知地址改由接收器状态提供）。新增接收器 / 发射器的诊断文字。
- `VmtOutputService`：设备选项来自所有追踪器类型输入的 `Frames.Entries`。
- CLI：状态表增加接收器和发射器；`AutoRouter` 只在类型相同的输入和输出之间、按条目自动路由；示例配置（`Examples.cs`）改成新格式；`--help` 文字更新。
- samples：按新格式重写 `samples/*.json`（`vmc-to-vmt.json` 改用 VMC 追踪器输入；`passthrough.json` 用 VMC（原始）输入 + 输出；`merge.json` 演示两个姿态输入按骨骼合并到一个 VMC 姿态输出；`steamvr-to-vmc.json` 用 SteamVR → VMC 追踪器输出）。新增一个 `vmb-bridge.json`：本机 SteamVR → VMB 追踪器输出（发往另一台机器）。
- Runtime 测试：按新模型重写不适用的测试；`ArchitectureTests` 把 `Adapters.Vmb` 加进期望项目列表，并规定 `Adapters.Vmc`、`Adapters.Vmb` 只能引用 Core、Osc、OscTransport；`LocaleFilesTests` 覆盖新项目；新增 `TransceiverService` 测试（自动选端口、使用中不能删、修改后使用者跟着走、校验）；加一个**集成测试**：用真实的 VMC 协议在回环地址上跑通"VMC 姿态输出 → 发射器 → 接收器 → VMC 姿态输入"和"VMB 追踪器输出 → … → VMB 追踪器输入"。
- 更新 `src/VrMocapBox.Runtime/README.md`、`src/VrMocapBox.Cli/README.md`。
- **验收**：`dotnet build VrMocapBox.slnx` 除 `App` 以外全部编译通过（App 由任务 E 修），`Runtime.Tests` 全部通过，samples 都能被 CLI 加载且没有警告。

### 任务 E：App 界面（第 3 波，依赖 D）

**文件归属**：`src/VrMocapBox.App/**`。

- **收发器下拉列表**：有 `ProtocolId` 的输入 / 输出，在参数页的"基本设置"里显示一个收发器下拉列表（标签"接收器"/"发射器"），列出同协议的收发器，外加"新建…"（调用 `TransceiverService.Create*`，选中新建的）和"管理…"（打开对应窗口）。选择立即生效（`EngineHost` → `Engine.SetReceiver/SetTransmitter`），不需要点"应用"。自带收发的端点不显示这个列表。没有设置字段的端点，参数页只有名称和收发器。
- **接收器窗口、发射器窗口**（两个独立窗口，从主窗口的"选项"菜单打开，也从下拉列表的"管理…"打开）：
  - 列表：别名、协议、端口（发射器：目标和频率）、状态、使用者数；"未使用"的标出来；
  - 新增（选协议）、删除（使用中时禁用，提示列出使用者）、编辑设置和别名（校验错误就地显示）；
  - 详情：接收器显示是否绑定成功、每秒包数、未知消息数和未知地址列表（取代原 VMC 输入的"未知地址"页）、防火墙提示（原 `NetworkSourceHints`，移到这里，按接收器端口判断）；发射器显示每秒帧数、错误数、条目冲突（"<输出 A> 和 <输出 B> 都发了 <键>"）；
  - 使用者列表，点击跳到对应端点的详情页。
- **输入的路由页**：树来自 `Source.Frames.Entries`（分组用 `EntryInfo.GroupPath`，标签用 `EntryInfo.Label`）；数值每 ~30 Hz 用一次 `Frames.Snapshot` 拷到页面自己的帧，再用 `Frame.GetValue` 显示（`Fraction` 有值时显示进度条）；列只显示类型相同的输出（不同类型的输出不显示列，而不是显示禁用的格子）；分组的勾选框就是"全选"，只选当时已有的条目。
- **输出的路由页**：按条目显示来源，可切换来源（只列类型相同、有这个条目的输入）；警告照旧。
- 冲突对话框改用 `EntryKey`。状态页、卡片：类型名（`DataType.Label`）、收发器别名、条目数。添加菜单里显示每种 kind 的类型。
- 删除 `Endpoints/Vmc/UnknownAddressesPage*`（功能移到接收器窗口）。VMC 相关的 UI 模块按新 kind 调整（徽标颜色：VMC 系列沿用现在的绿色，VMB 系列选一个新颜色）。
- `ScreenshotMode`：按新模型重写示例数据（SteamVR 追踪器、VMC 姿态输入、VMC 姿态输出挂在发射器上等），保证 `--screenshots` 能跑。
- 文字全部进 `Locales/*.json`。更新 `src/VrMocapBox.App/README.md`。
- **验收**：整个解决方案编译通过、全部测试通过；程序能启动（`--smoke` 之类的现有冒烟方式能跑通）；主会话会实际运行程序检查界面。

### 任务 F：文档（第 3 波，依赖 D）

**文件归属**：`docs/design.md`、`docs/osc-api.md`、`docs/usage.md`、`docs/development.md`、`README.md`、`README.zh-CN.md`、`src/VrMocapBox.Core/README.md`。

- 把设计稿的结论并入 `docs/design.md`（类型、四种节点、收发器只给多类型协议用、按条目路由、按帧发布、VMC 只按官方协议、VMB 协议），删掉已被推翻的内容（通道、`ChannelType`、`Param/*`、VMC 的 `/VMB/*` 扩展、每个输出自己的 IP 端口设置）。`docs/type-model-plan.md` 保留作为记录，开头状态改为"已实施"。
- `docs/osc-api.md`：补 `VrMocapBox.OscTransport` 的公开接口；VMB 协议消息表（和任务 C 的 README 一致）。
- `docs/usage.md`：按新界面写用法（收发器下拉列表、接收器 / 发射器窗口、常见场景：VMC 透传并替换部分骨骼、SteamVR → VMT、跨机器 VMB）。截图暂不更新，在文中标注"截图待更新"。
- 根 README 的模块地图加 `OscTransport`、`Adapters.Vmb`。`src/VrMocapBox.Core/README.md` 按新模型重写（类型、帧、FrameStore、Engine、如何添加新的输入 / 输出：自带收发的和挂在收发器上的两种写法，参考 SteamVR/VMT 和 VMC）。

## 7. 合并与验证（主会话）

每一波结束后，主会话把各任务的分支合并到 `type-model`，解决冲突，跑测试，再开始下一波。最后：

1. `dotnet build VrMocapBox.slnx` 无错误；`dotnet test VrMocapBox.slnx` 全部通过（`VmbDriverServiceTests.StatusChangedIsRaised` 在改造前就偶发失败，单独记录）。
2. 运行程序，检查：添加 VMC 姿态输入并新建接收器、添加 VMC 姿态输出并新建发射器、路由页全选、接收器 / 发射器窗口的增删改和"使用中不能删"、冲突提示、截图模式。
3. 用 CLI 加载每个 sample。
4. 代码审查（重点：线程安全、锁顺序、每拍有没有多余的分配）。
