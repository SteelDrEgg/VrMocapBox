# VrMocapBox.Core

类型系统、通道快照表、路由表、按输出固定频率调度的引擎、配置方案（profile）序列化。**不依赖任何外部项目或包**，是整个解决方案的最底层。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| 通道模型：`ChannelPath`、`ChannelDescriptor`、`TrackedPose`/`BoneLocal`/scalar（统一 Unity 左手系，米） | 任何具体协议（VMC、OpenVR、VMT）——在 `Adapters.*` |
| 源/输出契约：`ISource`、`IOutput`、`OutputFrame`、状态 record | OSC 编解码和 UDP 收发——在 `VrMocapBox.Osc` |
| `ChannelStore`（每个源一个的最新值快照表）、`RoutingTable`（`(outputId, path) -> sourceId`） | “有哪些适配器”的清单——在 `Runtime` 的 `RuntimeAdapters` |
| `Engine`：持有端点和路由，每个输出一个高精度定时调度线程，`BuildFrame` 解析路由 | 当前配置文件路径、自动保存、版本计数——在 `Runtime` |
| 适配器扩展点：`IAdapterFactory`、`AdapterRegistry`、`IUdpPortClaim`、`IRouteObserver`、`EndpointField` 描述符 | 校验与设置编解码、界面文案的使用——在 `Runtime`/`App`；各模块自己的文字——在各自的 `Locales/*.json` |
| `ProfileSerializer`（JSON 往返、由配置构建 `Engine`）、`CoordinateConversion`（OpenVR ↔ Unity）、`ChannelGrouping`（UI 分组树的路径规则） | UI 展示 |

## 依赖 / 禁止依赖

- 依赖：无（仅 BCL，`System.Numerics`、`System.Text.Json`）。
- **禁止**引用任何 `Adapters.*`、`Osc`、`Runtime`、`App`、`Cli` 项目，也不得引用 UI/MVVM 包。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 新增通道类型或改通道值的字段 | `Channels.cs`（`ChannelType`、`TrackedPose`、`BoneLocal`）；同时改 `ChannelStore`（每种类型一套槽位）、`Engine.BuildFrame`、`OutputFrame` |
| 通道命名（`Root`/`Body/`/`Device/`/`Face/`/`Param/`） | `Channels.cs` 的 `ChannelPath` 工厂与 `Is*` 属性；骨骼名表 `ChannelGrouping.cs` 的 `HumanBones.All` |
| UI 分组树的分组规则 | `ChannelGrouping.cs` 的 `ChannelGrouping.GetGroupPath` |
| 路由冲突策略、`Root`/`Hips` 来源一致性警告 | `RoutingTable.cs`（`FindConflicts`、`Apply`、`Validate`）；警告文案（locale key `runtime.routing.*`）在 `Runtime/RoutingService.GetWarnings` |
| 源超时（通道多久没更新就不发） | `Engine.ChannelTimeout` + `Engine.BuildFrame`；配置里的 `ChannelTimeoutSeconds` 在 `Profiles.cs` 的 `ProfileSerializer.Build`（夹在 0.05–3600 秒） |
| 调度线程、频率测量、`OutputFaulted` | `Engine.cs`（内部类 `OutputRunner`）；定时精度在 `HighResolutionTimer.cs` |
| 配置方案 JSON 结构（`sources`/`outputs`/`routes`/`channelTimeoutSeconds`） | `Profiles.cs`：`ProfileConfig`/`EndpointConfig`/`RouteConfig`/`ProfileSerializer` |
| 端点设置字段描述符（界面自动生成表单用） | `EndpointDescriptors.cs`：`EndpointField`、`EndpointFieldKind`、`EndpointChoice` |
| 本地化（`Loc.T/F/N`、语言切换、覆盖目录） | `Localization/Loc.cs`（静态门面）、`Localization/LocCatalog.cs`（实例，可在测试中替换）；Core 自己的文字在 `Locales/*.json`（`core.*`） |
| 坐标系转换（位置、旋转、速度、角速度） | `CoordinateConversion.cs` |
| 类型转换（目前没有任何转换器，类型不接受就跳过） | `ConverterRegistry.cs` |
| 源/输出状态字段 | `Endpoints.cs`：`SourceStatus`、`OutputStatus`、`EndpointState` |

## 对外接口 / 扩展点

- `ISource` / `IOutput`：适配器实现；`GetSettings()` 返回设置 JSON（应是 `Clone()` 过的元素），供 `ProfileSerializer.Capture` 保存。
- `IAdapterFactory`（`Kind`、`IsSource`、界面文案 `KindLabel`/`ShortLabel`/`DefaultName`——每次读取时通过 `L.T` 取当前语言的文字，不缓存；`ShortLabel` 是卡片上的徽标文字，如“VMC 接收”；`Fields` 设置字段描述符、`CreateSource`/`CreateOutput`）。`AdapterRegistry.Register` 对同 `(Kind, IsSource)` 重复注册会抛异常，`Find` 忽略大小写。
- 可选能力：`IUdpPortClaim`（工厂声明监听端口，`Runtime` 据此做端口冲突检查）、`IRouteObserver`（路由变化后回调，经 `AdapterRegistry.AddRouteObserver` 注册）。
- 设置 JSON：每个端点的 `Settings` 是任意 JSON 对象，格式归各适配器所有（见各适配器 README）；缺省/未定义序列化为 `{}`；整体 JSON 为缩进 + camelCase。

### 关键约定

- **线程**：源在自己的线程里写 `ChannelStore`（每个槽位一把锁，值是小结构体）；`ChannelStore.ChannelsChanged` 在写入线程触发（锁外，处理器异常被吞并计入 `HandlerErrorCount`）。每个输出一个调度线程调用 `IOutput.Send`；`Engine.OutputFaulted` 可能在调度线程触发，`Send`/`Start` 抛异常不会让调度线程退出。`Engine.TopologyChanged`、`RoutingTable.Changed` 在修改它们的调用线程触发。
- **`OutputFrame` 只在 `Send` 调用期间有效**，调度器每个 tick 复用，不得保留。
- **所有权**：`Engine` 拥有端点，`RemoveSource`/`RemoveOutput` 会 `Stop`+`Dispose` 并移除其路由；运行中添加/删除会自动启停。源与输出的 id 在引擎内必须全局唯一。
- **锁序**：`Engine._lifecycle -> _gate`；`output.Start()`（可能阻塞 DNS）与事件在 `_gate` 之外执行。
- **坐标系**：通道值一律是 Unity 左手系（+Y 上，+Z 前，米）；转换只发生在源/输出边界（`CoordinateConversion`）。
- **路径类型唯一**：同一路径以不同类型写入 `ChannelStore` 会抛 `InvalidOperationException`。
- `ProfileSerializer.Build` 对未知 kind、工厂抛异常、悬空路由只产生警告并跳过。

## 如何添加新的源/输出（完整步骤）

以新增一个 kind 为 `foo` 的适配器为例。

1. **新项目** `src/VrMocapBox.Adapters.Foo/VrMocapBox.Adapters.Foo.csproj`，只引用 `Core`（需要 OSC 时再加 `Osc`；SteamVR/OpenVR 相关复用 `Adapters.SteamVR`）。**不得**引用 `Runtime`/`App`/`Cli`。加入 `VrMocapBox.slnx` 的 `/src/` 文件夹。
2. **实现端点**：`FooSource : ISource` 和/或 `FooOutput : IOutput`。
   - 源：在自己的线程里解码，用 `Store.WritePose/WriteBone/WriteScalar(descriptor, value)` 写入（首次写入自动声明通道）；`Start()` 失败设 `Status.State=Error` 并带消息，不要抛出；`Stop()` 不清空 Store；通道值转成 Unity 左手系。
   - 输出：声明 `RateHz` 和 `AcceptedTypes`；`Send(frame)` 里只读帧、不保留；`Start()` 失败可抛（Engine 会报 `OutputFaulted`）。
   - 两者的设置解析要容错（非法值回退默认），`GetSettings()` 返回克隆的 JSON。
3. **实现工厂** `FooAdapterFactory : IAdapterFactory`：`Kind = "foo"`、`IsSource`、界面文案、`Fields`（`EndpointField`，端口字段设 `IsPort: true`）。**文字不要写死**：给项目加 `Locales/zh-CN.json` 和 `Locales/en-US.json`（扁平 JSON，key 以 `foo.` 开头，必须有 `_language`，两个文件的 key 完全一致），在 `.csproj` 里加 `<EmbeddedResource Include="Locales\*.json" LogicalName="Locales/%(Filename)%(Extension)" />`，再写一个 `internal static class L`（静态构造函数里 `Loc.RegisterAssembly(typeof(L).Assembly)`，转发 `T/F/N`，可照抄 `Adapters.Vmc/L.cs`）。`KindLabel`/`ShortLabel`/`DefaultName` 写成 `L.T("foo.kind")` 之类的属性；`EndpointField` 的第二个参数是 **label key**（`new("port", "foo.field.port", …)`），可选 `SectionKey`（分节，null = `core.section.basic` “基本设置”）和 `HintKey`（提示文字）；`EndpointChoice` 的第二个参数同样是 key。适配器的 `Register` 里再调一次 `Loc.RegisterAssembly(typeof(FooAdapters).Assembly)`。`Runtime.Tests/LocaleFilesTests` 会检查两个语言的 key 一致、源码里字面量 key 都存在。源与输出各一个工厂实例时，用构造参数 `isSource`（参考 `VmcAdapterFactory`）；调用错误的 `Create*` 抛 `NotSupportedException`。
4. **可选能力**：源监听 UDP 端口时让工厂同时实现 `IUdpPortClaim`（`ListenPort`、`IsLoopbackOnly`）；适配器需要在路由变化时对账（如 VMT 的追踪器行）时实现 `IRouteObserver`，并在 `Register` 里 `registry.AddRouteObserver(...)`。
5. **提供注册函数**：`public static class FooAdapters { public static void Register(AdapterRegistry registry) }`，里面 `registry.Register(factory)`。
6. **接入运行时**：在 `src/VrMocapBox.Runtime/RuntimeServices.cs` 的 `RuntimeAdapters.CreateRegistry` 里调用 `FooAdapters.Register(registry)`，并给 `VrMocapBox.Runtime.csproj` 加对新项目的引用。这是**唯一**需要知道适配器清单的地方；App/CLI 不需要改（界面按 `Fields`/标签自动生成）。
7. **（可选）界面**：默认**不需要写任何界面代码**——App 的 `DefaultEndpointUi` 会给每个没有专门模块的 kind 生成「状态 / 参数 / 转发」三页（参数页按 `Fields` 的 `SectionKey` 分节，字段标签/提示来自 `LabelKey`/`HintKey`）。卡片上的类型徽标文字是 `ShortLabel`，颜色默认为中性色；想要专属徽标颜色，在 `src/VrMocapBox.App/Endpoints/EndpointUiRegistry.cs` 的 `CreateDefault()` 里加一行 `Register(new DefaultEndpointUi("foo", isSource, Color.Parse("#RRGGBB")))`。需要专门页面（额外的页签、替换默认页）时，在 `src/VrMocapBox.App/Endpoints/Foo/` 加一个 `IEndpointUiModule`（`CreatePages` 里先 `DefaultPages.For(ctx)` 再替换/插入；页面 VM→View 在 `RegisterViews` 登记），同样在 `CreateDefault()` 注册。详见 [App README](../VrMocapBox.App/README.md)。
8. **补测试**：新建 `tests/VrMocapBox.Adapters.Foo.Tests`（加入 `.slnx` 的 `/tests/`），覆盖解码/编码、设置解析与容错、`GetSettings` 往返、状态；用 `Core.Tests/TestDoubles.cs` 风格的假对象。`Runtime.Tests/RuntimeTests` 里按注册表遍历所有工厂的测试会自动覆盖新 kind 的描述符。
9. **写文档**：新增 `src/VrMocapBox.Adapters.Foo/README.md`（`Runtime.Tests/ArchitectureTests.cs` 会检查每个项目都有 README），在根 `README.md` 模块地图加一行，协议细节若跨模块放 `docs/`。

其他项目的 README 参照：[Runtime](../VrMocapBox.Runtime/README.md)、[Adapters.Vmc](../VrMocapBox.Adapters.Vmc/README.md)（最小的完整样例）。
