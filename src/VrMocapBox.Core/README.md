# VrMocapBox.Core

数据类型与帧、按帧发布的 `FrameStore`、按条目的路由表、引擎（四种节点、两种调度）、配置方案（profile）序列化。**不依赖任何外部项目或包**，是整个解决方案的最底层。设计背景见 [docs/design.md](../../docs/design.md)。

## 概念速览

- **类型（`DataType`）** 表示数据的语义（追踪器、姿态、面捕…），规定一帧的结构、有哪些条目、怎么分组。输入只产出一种类型，输出只接收一种类型；路由只在类型相同（引用相等）的输入和输出之间建立。
- **帧（`Frame`）** 是某个类型在某一时刻的数据：一组条目，每个条目有值和时间戳（`Stopwatch.GetTimestamp()` 的 tick，**0 = 条目不存在**，缺失不等于 0）。固定集合的类型（姿态、面捕）用 `EntryKey.Index` 做数组下标，开放集合的类型（追踪器、VMC 原始）用名字。
- **四种节点**：接收器 → 输入 → 输出 → 发射器。接收器和发射器（`IReceiver`/`ITransmitter`）只给多类型协议（VMC、VMB，由 `IProtocol` 提供）用；其余输入、输出自带收发。Engine 记录"哪个输入挂在哪个接收器上""哪个输出挂在哪个发射器上"。
- **路由**：`RoutingTable` 记录"输出 + 条目名 ← 输入"，逐条目，没有通配。
- **合并**：每拍对一个输出，按路由从各输入的共享帧拷贝选中的条目，过期的跳过（`Engine.BuildFrame`），再交给输出。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| 类型与帧：`DataType`、`Frame`、`EntryKey`/`EntryInfo`/`EntryValue`；`TrackerType`/`TrackerFrame`、`PoseType`/`PoseFrame`（`HumanBone`）、`FaceType`/`FaceFrame`（`FaceKey`）；值类型 `RigidTransform`、`TrackedPose`（统一 Unity 左手系，米） | 任何具体协议（VMC、VMB、OpenVR、VMT）——在 `Adapters.*` |
| `FrameStore`/`FrameStore<TFrame>`：工作帧 + `Publish()`、条目列表与 `EntriesChanged` | OSC 编解码和 UDP 收发——在 `VrMocapBox.Osc`；OSC 协议的通用接收器 / 发射器——在 `VrMocapBox.OscTransport` |
| 节点契约：`ISource`、`IOutput`、`IScheduledOutput`、`IReceiver`、`ITransmitter`、`IProtocol`、各种状态 record、`EntryConflict`、`OutputFrame` | "有哪些适配器"的清单——在 `Runtime` 的 `RuntimeAdapters` |
| `RoutingTable`（`(outputId, 条目名) → sourceId`，含合并计划 `GetPlan`） | 当前配置文件路径、自动保存、版本计数、收发器的创建与校验——在 `Runtime` |
| `Engine`：持有四种节点、连接关系和路由，两种调度（`IScheduledOutput` 线程、发射器线程），`BuildFrame` | 校验与设置编解码、界面文案的使用——在 `Runtime`/`App`；各模块自己的文字——在各自的 `Locales/*.json` |
| 适配器扩展点：`IAdapterFactory`、`AdapterRegistry`（含协议注册）、`IUdpPortClaim`、`IRouteObserver`、`EndpointField` 描述符 | UI 展示 |
| `ProfileSerializer`（JSON 往返、由配置构建 `Engine`）、`CoordinateConversion`（OpenVR ↔ Unity） | |

## 依赖 / 禁止依赖

- 依赖：无（仅 BCL，`System.Numerics`、`System.Text.Json`）。
- **禁止**引用任何 `Adapters.*`、`Osc`、`OscTransport`、`Runtime`、`App`、`Cli` 项目，也不得引用 UI/MVVM 包。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 新增数据类型（新语义）或改帧结构 | 新建 `DataType` + `Frame<TSelf>` 子类（参考 `TrackerType.cs`、`PoseType.cs`、`FaceType.cs`；适配器私有的类型放适配器里，如 `Adapters.Vmc/VmcRawType.cs`）；基类契约在 `DataTypes.cs` |
| 追踪器的帧、设备类别和显示名 | `TrackerType.cs`；`DeviceClass`、`TrackingState` 在 `Values.cs` |
| 姿态：骨骼表、解剖顺序、分组 | `PoseType.cs`（`HumanBone` 与 Unity `HumanBodyBones` 同名同序，VMC/VMB 都用这些名字） |
| 面捕：条目（UE 88 个 + 眼部 + `Head`）、分组、取值范围 | `FaceType.cs`（`FaceKey`）；约定见 design.md 4.3 |
| 帧的发布、条目列表、`EntriesChanged` | `FrameStore.cs` |
| 路由冲突策略、合并计划 | `RoutingTable.cs`（`FindConflicts`、`Apply`、`GetPlan`）；`Root`/`Hips` 来源一致性警告（locale key `runtime.routing.*`）在 `Runtime/RoutingService.GetWarnings` |
| 条目超时 | `Engine.EntryTimeout` + `Engine.BuildFrame`；配置里的 `EntryTimeoutSeconds` 在 `Profiles.cs` 的 `ProfileSerializer.Build`（夹在 0.05–3600 秒） |
| 调度线程、频率测量、`Faulted` | `Engine.cs`（内部类 `Runner`）；定时精度在 `HighResolutionTimer.cs` |
| 输入/输出与接收器/发射器的挂接（`SetReceiver`/`SetTransmitter`、`Replace*`） | `Engine.cs` |
| 配置方案 JSON 结构（`receivers`/`transmitters`/`sources`/`outputs`/`routes`/`entryTimeoutSeconds`） | `Profiles.cs`：`ProfileConfig`/`ReceiverConfig`/`TransmitterConfig`/`EndpointConfig`/`RouteConfig`/`ProfileSerializer` |
| 端点设置字段描述符（界面自动生成表单用） | `EndpointDescriptors.cs`：`EndpointField`、`EndpointFieldKind`、`EndpointChoice` |
| 本地化（`Loc.T/F/N`、语言切换、覆盖目录） | `Localization/Loc.cs`（静态门面）、`Localization/LocCatalog.cs`（实例，可在测试中替换）；Core 自己的文字在 `Locales/*.json`（`core.*`） |
| 坐标系转换（位置、旋转、速度、角速度） | `CoordinateConversion.cs` |
| 状态字段 | `Endpoints.cs`（`SourceStatus`、`OutputStatus`、`EndpointState`）、`Transceivers.cs`（`ReceiverStatus`、`TransmitterStatus`） |

## 对外接口 / 扩展点

- **`ISource`**：`Frames`（`FrameStore`，`Frames.Type` 是产出的类型）、`ProtocolId`（null = 自带收发）、`Status`、`Start/Stop`、`GetSettings()`（返回 `Clone()` 过的 JSON 元素，供 `ProfileSerializer.Capture` 保存）。`Start()` 不得抛异常，失败通过 `Status` 报告。
- **`IOutput`**：`InputType`（接收的唯一类型）、`ProtocolId`、`Status`、`Start/Stop`、`GetSettings()`。两种：
  - 自带收发：实现 **`IScheduledOutput`**（`RateHz` + `Send(Frame, nowTicks)`），Engine 按频率在专属线程上调用；
  - 挂在发射器上：`ProtocolId` 不为 null，另外实现协议相关的编码接口（OSC 协议是 `OscTransport.IOscOutput.Encode(Frame, IOscSink)`），由发射器每拍调用。
- **`IReceiver` / `ITransmitter` / `IProtocol`**：多类型协议的网络一侧。`IProtocol`（`Id`、`Label`、默认端口、`CreateReceiver`/`CreateTransmitter`）由适配器经 `AdapterRegistry.RegisterProtocol` 注册；OSC 协议统一用 `OscTransport.OscProtocol`。
- **`IAdapterFactory`**：`Kind`、`IsSource`、`DataType`、`ProtocolId`、界面文案 `KindLabel`/`ShortLabel`/`DefaultName`/`Description`（`Description` 是添加窗口卡片上的一行说明，默认空；每次读取时通过 `L.T` 取当前语言的文字，不缓存）、`Fields` 设置字段、`CreateSource`/`CreateOutput`。`AdapterRegistry.Register` 对同 `(Kind, IsSource)` 重复注册会抛异常，`Find` 忽略大小写。收发器的选择不是设置字段。
- 可选能力：`IUdpPortClaim`（自带收发、监听 UDP 的输入声明端口，`Runtime` 据此做端口冲突检查）、`IRouteObserver`（路由变化后回调，经 `AdapterRegistry.AddRouteObserver` 注册）。
- **配置方案**（JSON，缩进 + camelCase）：

```json
{
  "receivers":    [ { "id": "vmc-rx-1", "protocol": "vmc", "alias": "VMC :39540", "port": 39540, "loopbackOnly": false } ],
  "transmitters": [ { "id": "vmc-tx-1", "protocol": "vmc", "alias": "Warudo", "host": "127.0.0.1", "port": 39539, "rateHz": 60 } ],
  "sources": [
    { "id": "vmc-pose-in-1", "kind": "vmc-pose", "name": "VMC 姿态", "settings": {}, "transceiver": "vmc-rx-1" },
    { "id": "steamvr-in-1", "kind": "steamvr", "name": "SteamVR", "settings": { "rateHz": 60, "excludeVirtual": true } }
  ],
  "outputs": [ { "id": "vmc-pose-out-1", "kind": "vmc-pose", "name": "到 Warudo", "settings": {}, "transceiver": "vmc-tx-1" } ],
  "routes":  [ { "outputId": "vmc-pose-out-1", "entry": "Hips", "sourceId": "vmc-pose-in-1" } ],
  "entryTimeoutSeconds": 1
}
```

  `transceiver` 只有挂在收发器上的端点才有；端点的 `settings` 格式归各适配器所有（缺省/未定义序列化为 `{}`）。`ProfileSerializer.Build` 对未知 kind/协议、工厂抛异常、挂接不匹配、悬空路由、类型不同的路由、未知条目名只产生警告并跳过。

### 关键约定

- **按帧发布**：输入在自己的线程里写 `FrameStore<TFrame>.Working`（只有该线程能碰），处理完一个包 / 一次轮询后调用一次 `Publish()`——锁内把工作帧整帧拷贝到共享帧，同一个包的数据一起生效。没更新的条目保留旧时间戳，到时间自然过期。读者（输出的每拍、界面）用 `FrameStore.CopyTo`（按条目）或 `Snapshot`（整帧）在同一把锁内拷贝。`EntriesChanged` 在发布线程触发（锁外，处理器异常被吞并计入 `HandlerErrorCount`）。
- **线程**：每个 `IScheduledOutput` 一个调度线程；每个**启动成功**的发射器一个调度线程，每拍对挂在上面的每个输出 `BuildFrame`，再调用 `ITransmitter.Transmit`。`Engine.Faulted` 可能在调度线程触发，输出/发射器的 `Start`/`Send`/`Transmit` 抛异常不会让调度线程退出。`Engine.TopologyChanged`、`RoutingTable.Changed` 在修改它们的调用线程触发。
- **`BuildFrame` 的帧只在当次调用期间有效**，调度器每个 tick 复用，不得保留。
- **所有权**：`Engine` 拥有所有节点，`Remove*` 会 `Stop`+`Dispose` 并移除相关路由和挂接；运行中添加/删除会自动启停。`Replace*` 用同 id 的新实例换掉旧的（设置改变时），保留路由和挂接。节点的 id 在引擎内必须全局唯一（四种节点共用一个 id 空间）。启动顺序：接收器 → 输入 → 发射器 → 输出；停止顺序相反。
- **锁序**：`Engine._lifecycle -> _gate`；节点的 `Start/Stop/Dispose` 与事件在 `_gate` 之外执行；发射器的 tick 持 `_tickGate` 读锁，移除/替换输出时用写锁做一次屏障。
- **坐标系**：值一律是 Unity 左手系（+Y 上，+Z 前，米）；转换只发生在输入/输出边界（`CoordinateConversion`）。
- **类型检查**：`Engine.CanRoute(sourceId, outputId)` 检查类型相同；`RoutingTable` 自己不检查，由调用方（`Runtime.RoutingService`、`ProfileSerializer`）保证。

## 如何添加新的源/输出（完整步骤）

以新增一个 kind 为 `foo` 的适配器为例。先决定它属于哪一种：

- **自带收发**：没有网络层（API 轮询、本机驱动），或者是只承载一种类型的网络协议（以后的面捕协议）。端口、地址、频率放在它自己的设置里，参考 `Adapters.SteamVR`（输入）和 `Adapters.Vmt`（输出）。
- **挂在收发器上**：一个协议承载多种类型（VMC、VMB）。端口、目标、频率属于接收器 / 发射器，适配器只做"消息 ↔ 类型帧"的转换，参考 `Adapters.Vmc`。

步骤：

1. **新项目** `src/VrMocapBox.Adapters.Foo/VrMocapBox.Adapters.Foo.csproj`，只引用 `Core`（OSC 协议再加 `Osc`、`OscTransport`；SteamVR/OpenVR 相关复用 `Adapters.SteamVR`）。**不得**引用 `Runtime`/`App`/`Cli`。加入 `VrMocapBox.slnx` 的 `/src/` 文件夹。
2. **选类型**：用 Core 里已有的类型（追踪器、姿态、面捕）；确实是新语义时再定义新的 `DataType` + `Frame<TSelf>`。适配器私有的类型（如 VMC 原始）放在适配器里。
3. **实现输入** `FooSource : ISource`：
   - 持有 `FrameStore<TFrame>`，在自己的线程里写 `Frames.Working`（`SetBone`/`SetPose` 之类，带时间戳），每个包 / 每次轮询结束调用一次 `Publish()`；`Start()` 失败设 `Status.State=Error` 并带消息，不要抛出；`Stop()` 不清空帧；值转成 Unity 左手系。
   - 自带收发：自己开线程、自己收（SteamVR 是轮询，`RateUnit = Frames`）。
   - 挂在收发器上：`ProtocolId` 返回协议 id，并实现该协议的接收接口（OSC 协议是 `IOscInput`：`HandleMessage` 认识这个地址就返回 true，`EndPacket` 里 `Publish()`），不开 socket。
4. **实现输出** `FooOutput : IOutput`：声明 `InputType`；`Send`/`Encode` 里只读帧、不保留，跳过不存在的条目（时间戳 0），不要把缺失当成 0。
   - 自带收发：实现 `IScheduledOutput`（`RateHz` + `Send(frame, now)`），`Start()` 失败可抛（Engine 会报 `Faulted`）。
   - 挂在收发器上：`ProtocolId` 返回协议 id，并实现协议的编码接口（OSC：`IOscOutput.Encode(frame, sink)`）；每帧的收尾消息（VMC 的 `OK`/`T`/`Blend/Apply`、VMB 的 `Hello`）不属于输出，由协议的 `IOscFramer` 提供。
   - 两者的设置解析要容错（非法值回退默认），`GetSettings()` 返回克隆的 JSON；一个输入或输出只对应一种类型，协议里有几种类型就拆成几个 kind。
5. **（挂在收发器上时）注册协议**：`registry.RegisterProtocol(new OscProtocol(id, label, 默认接收端口, 默认发送端口, framer 工厂, 控制地址))`；已有的 `vmc`、`vmb` 协议直接复用，不用再注册。
6. **实现工厂** `FooAdapterFactory : IAdapterFactory`：`Kind = "foo"`、`IsSource`、`DataType`、`ProtocolId`（自带收发为 null）、界面文案、`Fields`（`EndpointField`，端口字段设 `IsPort: true`；挂在收发器上的端点通常没有字段）。**文字不要写死**：给项目加 `Locales/zh-CN.json` 和 `Locales/en-US.json`（扁平 JSON，key 以 `foo.` 开头，必须有 `_language`，两个文件的 key 完全一致），在 `.csproj` 里加 `<EmbeddedResource Include="Locales\*.json" LogicalName="Locales/%(Filename)%(Extension)" />`，再写一个 `internal static class L`（静态构造函数里 `Loc.RegisterAssembly(typeof(L).Assembly)`，转发 `T/F/N`，可照抄 `Adapters.Vmc/L.cs`）。`KindLabel`/`ShortLabel`/`DefaultName`/`Description` 写成 `L.T("foo.kind")` 之类的属性（添加窗口按 `DataType` 自动归入面捕/动捕/其他，不用另外登记）；`EndpointField` 的第二个参数是 **label key**（`new("port", "foo.field.port", …)`），可选 `SectionKey` 和 `HintKey`；`EndpointChoice` 的第二个参数同样是 key。适配器的 `Register` 里再调一次 `Loc.RegisterAssembly(typeof(FooAdapters).Assembly)`。`Runtime.Tests/LocaleFilesTests` 会检查两个语言的 key 一致、源码里字面量 key 都存在。源与输出各一个工厂实例时，用构造参数 `isSource`（参考 `VmcAdapterFactory`）；调用错误的 `Create*` 抛 `NotSupportedException`。
7. **可选能力**：自带收发、监听 UDP 的输入让工厂同时实现 `IUdpPortClaim`（`ListenPort`、`IsLoopbackOnly`）；适配器需要在路由变化时对账（如 VMT 的追踪器行）时实现 `IRouteObserver`，并在 `Register` 里 `registry.AddRouteObserver(...)`。
8. **提供注册函数**：`public static class FooAdapters { public static void Register(AdapterRegistry registry) }`，里面 `registry.Register(factory)`（以及上一步的协议）。
9. **接入运行时**：在 `src/VrMocapBox.Runtime/RuntimeServices.cs` 的 `RuntimeAdapters.CreateRegistry` 里调用 `FooAdapters.Register(registry)`，并给 `VrMocapBox.Runtime.csproj` 加对新项目的引用。这是**唯一**需要知道适配器清单的地方；App/CLI 不需要改（界面按 `Fields`/标签自动生成；有 `ProtocolId` 的端点会自动出现收发器下拉列表）。
10. **（可选）界面**：默认**不需要写任何界面代码**——App 的 `DefaultEndpointUi` 会给每个没有专门模块的 kind 生成「状态 / 参数 / 转发」三页。想要专属徽标颜色，在 `src/VrMocapBox.App/Endpoints/EndpointUiRegistry.cs` 的 `CreateDefault()` 里加一行 `Register(new DefaultEndpointUi("foo", isSource, Color.Parse("#RRGGBB")))`；需要专门页面时加一个 `IEndpointUiModule`，同样在 `CreateDefault()` 注册。详见 [App README](../VrMocapBox.App/README.md)。
11. **补测试**：新建 `tests/VrMocapBox.Adapters.Foo.Tests`（加入 `.slnx` 的 `/tests/`），覆盖解码/编码、设置解析与容错、`GetSettings` 往返、状态。挂在收发器上的端点直接调用 `HandleMessage`/`EndPacket`，输出用 `CollectingOscSink`，不开网络；用 `Core.Tests/TestDoubles.cs` 风格的假对象。`Runtime.Tests/RuntimeTests` 里按注册表遍历所有工厂的测试会自动覆盖新 kind 的描述符。
12. **写文档**：新增 `src/VrMocapBox.Adapters.Foo/README.md`（`Runtime.Tests/ArchitectureTests.cs` 会检查每个项目都有 README），在 `docs/development.md` 的模块地图和 `docs/design.md` 的端点一览各加一行；对外部程序或协议的调查记录放在项目目录下的 `<名字>.md`（见 `docs/development.md` 的“文档放在哪里”）。

其他项目的 README 参照：[Runtime](../VrMocapBox.Runtime/README.md)、[OscTransport](../VrMocapBox.OscTransport/README.md)、[Adapters.Vmc](../VrMocapBox.Adapters.Vmc/README.md)（挂在收发器上的最小完整样例）、[Adapters.SteamVR](../VrMocapBox.Adapters.SteamVR/README.md) 和 [Adapters.Vmt](../VrMocapBox.Adapters.Vmt/README.md)（自带收发的样例）。
