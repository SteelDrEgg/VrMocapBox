# VrMocapBox.Runtime

**无 UI 的应用逻辑层**：适配器注册、引擎宿主、配置会话、接收器/发射器管理、路由与 VMT 分配的业务规则、端点设置的编解码与校验。App（Avalonia）和 CLI 都只通过它使用 Core 和各适配器，界面只做展示。目的是以后整体重做界面时，不丢任何业务逻辑。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| **唯一知道“有哪些适配器”的地方**：`RuntimeAdapters.CreateRegistry` | 任何 UI 类型、绑定、对话框、Dispatcher、定时器——在 `App`（Runtime 自己没有定时器，由界面定时调用） |
| `EngineHost`：持有当前 `Engine`、版本计数/脏标记/故障记录、加载/新建/捕获、增删与替换端点和收发器、改接收器/发射器的挂接、路由观察者的唯一出口 | 协议与设备细节——在各 `Adapters.*` |
| `ProfileSession`：当前文件路径、打开/保存/另存、`last.json` 自动保存（去抖）、标题与脏状态 | 文件选择器、确认框、错误框——在 `App` |
| `RoutingService`：按条目应用/解决冲突路由（只在类型相同的输入和输出之间）、单元格状态、输出路由列表与排序、警告文案 | 路由表数据结构——`Core.RoutingTable` |
| `TransceiverService`：接收器/发射器的列表（含使用者和状态）、新建（自动选端口、默认别名）、修改（校验）、删除（使用中不能删） | 套接字、编解码——`OscTransport`、`Adapters.Vmc/Vmb` |
| `VmtOutputService`：把设备分配到虚拟追踪器行、选项列表、给 UI 的快照 | VMT 行本身的状态机——`Adapters.Vmt.VmtOutput` |
| `EndpointSettingsCodec`/`EndpointValidator`：按 `EndpointField` 描述符做设置读写与校验，端口冲突检查（接收器端口 + 自带收发输入的 `IUdpPortClaim`） | 字段描述符的定义——在各适配器工厂（类型在 `Core`） |
| `AppPreferencesStore`/`AppPreferences`：`settings.json`（语言、窗口布局）读写与语言解析；`EndpointDefaults`：新端点的默认名称/设置 | |
| `RuntimeServices`：注册表 + 按需创建的 `VmbDriverService`；`RuntimePaths`：数据目录；`EndpointInfo`：状态/目标/地址/诊断文本（输入、输出、接收器、发射器） | |
| Windows 防火墙：读取规则（COM，只读不需管理员）、判断本程序能否收到其他电脑的 UDP、一键修复的最小改动与提权辅助进程、相关文案 | 提示条、确认框、UAC 之外的任何界面——在 `App`（`Shell/AppNavigator`） |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Osc`（`UdpOscReceiver.IsPortAvailable`）、`OscTransport`（测试里用其接收器）、`Adapters.Vmc`、`Adapters.Vmb`、`Adapters.SteamVR`、`Adapters.Vmt`。`AllowUnsafeBlocks` 仅为源生成的 COM / `LibraryImport` 互操作（`WindowsFirewallStore`）而开。
- **禁止**引用 `App`、`Cli`，**禁止**引用任何 Avalonia / `CommunityToolkit.*` 包（以及其他 UI 框架）。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。
- 只有 `Runtime`（以及按需的 `Cli`/`App` 里要用适配器专有类型的少数地方）能同时看到多个适配器；适配器彼此之间不应靠它互相耦合。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 新增/移除一个内置适配器 | `RuntimeServices.cs` 的 `RuntimeAdapters.CreateRegistry`（+ csproj 引用）；完整步骤见 [Core README](../VrMocapBox.Core/README.md#如何添加新的源输出完整步骤) |
| 驱动服务何时创建/启动、测试注入 | `RuntimeServices.cs`（`Driver`、构造函数重载） |
| 加载/新建/替换端点、收发器的增删改、挂接、路由观察者调用时机、版本计数、脏标记、故障记录 | `EngineHost.cs`（`Load`、`Add*`/`Replace*`/`Remove*`、`SetReceiver/SetTransmitter`、`SyncRoutes`、`*Version`、`Faults`、`NextId`） |
| 配置文件打开/保存/另存、`last.json` 自动保存、窗口标题、丢弃确认条件 | `ProfileSession.cs`；数据目录 `RuntimePaths.cs` |
| 路由应用/冲突解决/删除/换源、单元格三态、输出路由列表排序、Root/Hips 警告、哪些输出/输入能互相路由 | `RoutingService.cs` |
| 接收器/发射器：列表与使用者、自动选端口、默认别名、校验、删除规则 | `TransceiverService.cs` |
| 把设备分配到 VMT 行、设备下拉选项、驱动提示条 | `VmtOutputService.cs` |
| 端点设置字段的读写（保留未知键，如 VMT 的 `trackers`） | `EndpointSettingsCodec.cs` |
| 表单校验与错误文案（`runtime.validator.*`，字段名用 `Loc.T(field.LabelKey)`）、端口冲突/占用检查 | `EndpointValidator.cs`（`ValidateFields`、`Validate`、`CheckSourcePort`、`FindPortOwner`） |
| 状态文案、输出目标（发射器别名或 `host:port`）、输入地址（接收器别名）、防火墙端口、输入/接收器/发射器诊断文本、冲突文案 | `EndpointInfo.cs` |
| 用户偏好（`settings.json`：`language`、`theme`、`layout.detailHeight/sourcesWidthRatio`）、语言解析 | `AppPreferences.cs`（`AppPreferencesStore.Load/Save`、`AppPreferences.ResolveLanguage`） |
| 新端点的默认名称（自动加 " 2"、" 3"）与默认设置（自带收发输入的端口冲突时递增） | `EndpointDefaults.cs`（`SuggestName`、`SuggestSettings`） |
| 添加窗口的分类（面捕 / 动捕 / 其他，按 `DataType` 归类） | `EndpointCatalog.cs`（`CategoryOf`、`Group`） |
| 防火墙判断规则（哪些规则算数、优先级、端口列表、程序路径比较）、判定结果 `FirewallVerdict`、一键修复改什么 | `Firewall.cs`（`FirewallEvaluator.Evaluate`/`IsAllowed`/`PlanFix`，纯逻辑，有单元测试） |
| 读写 Windows 防火墙（COM 接口声明、读取规则、应用修复计划） | `WindowsFirewallStore.cs`（`INetFwPolicy2`/`INetFwRules`/`INetFwRule`，槽位顺序与 netfw.h 一致） |
| 检查/修复的对外接口、提权辅助进程（参数、退出码、规则名与描述）、防火墙文案（`runtime.firewall.*`） | `FirewallService.cs`（`IFirewallAccess`、`WindowsFirewallAccess`、`FirewallHelper`、`FirewallTexts`）；需要检查的端口 `EndpointInfo.NetworkListenPorts` |
| Runtime 自己的文字（key 前缀 `runtime.`） | `Locales/zh-CN.json`、`Locales/en-US.json`，经 `L.cs` 读取；`RuntimeAdapters.CreateRegistry` 会注册本程序集 |

## 对外接口 / 约定

- **`RuntimeServices`**（`IDisposable`）：`Registry` 和 `Driver`（`VmbDriverService`，**首次读取时才创建并启动**；创建 VMT 输出时也会触发）。所以 CLI 只在配置里有 SteamVR 输出时才占用反馈端口；App 用 `new RuntimeServices(startDriver: true)`。`new RuntimeServices(AdapterRegistry)` 和 `new RuntimeServices(Func<VmbDriverService>)` 供测试/嵌入（后者用临时端口、无定时器的驱动服务）。
- **`EngineHost(RuntimeServices, ownsServices = false)`**：`Engine` 事件在后台线程触发，这里只改计数器/脏标记，界面在自己的定时器里轮询 `TopologyVersion`/`RoutesVersion`/`EntriesVersion`（任一输入的条目列表变了）、`IsDirty`、`Faults`（输出或发射器的启动/运行故障，按 id）。`SyncRoutes()` 依次调用 `Registry.RouteObservers`：路由表 `Changed` 时自动调用，`Load`/`ReplaceSource`/`ReplaceOutput` 期间挂起、结束时只调用一次；界面在路由表之外需要强制同步时（把设备拖入某行）也调它。
  - 端点：`AddSource(kind, name, settings, receiverId = null)`、`AddOutput(kind, name, settings, transmitterId = null)`（id 为 `<kind>-in-N` / `<kind>-out-N`）；`ReplaceSource/ReplaceOutput(id, name, settings)` 换同 id 的新实例，路由和接收器/发射器挂接由 `Engine.Replace*` 保留（`ReplaceOutput` 同时清掉故障记录）；`RemoveSource/RemoveOutput`。
  - 挂接：`SetReceiver(sourceId, receiverId?)`、`SetTransmitter(outputId, transmitterId?)`，立即生效；协议不同抛 `ArgumentException`。
  - 收发器（低层、不校验；界面用 `TransceiverService`）：`AddReceiver(protocolId, ReceiverSettings)`、`AddTransmitter(protocolId, TransmitterSettings)`（id 为 `<protocol>-rx-N` / `<protocol>-tx-N`）、`ReplaceReceiver/ReplaceTransmitter(id, settings)`、`RemoveReceiver/RemoveTransmitter(id)`（使用者被摘下但保留）。
  - `NextId(prefix)` 在四种节点之间全局唯一。
- **`ProfileSession(host, paths = null, autosave = true)`**：纯数据，没有自己的定时器；界面定时调 `Tick()`（测试用 `Tick(long nowTicks)`），脏且距最后一次修改超过 `AutosaveDelayMs`（1500）才写 `last.json`；未命名配置随后变干净，已命名文件保持脏直到显式保存。`Initialize(initial?)` 加载 initial 或 `last.json` 并启动引擎，返回要显示的状态文本（失败为“加载上次的配置失败: …”，有警告为“加载警告: …”，否则 null）。`Open/Save/SaveAs` 返回 `ProfileResult(Ok, Message)`；`NeedsDiscardConfirmation` 仅在“已命名文件且有未保存更改”时为 true。
- **`RoutingService(host)`**：路由逐条目（`EntryKey`），且只在类型相同的输入和输出之间。`CanRoute(sourceId, outputId)`、`RoutableOutputs(source)`（界面的列：只给这些输出画列）、`RoutableSources(output)`；`CountOutputsFedBy(sourceId)`（有路由的输出个数，卡片用）；`Apply(sourceId, outputId, entries)` 无冲突直接应用，有冲突什么也不改并返回 `RouteConflict` 列表，类型不同抛 `ArgumentException`；`Resolve(…, ConflictResolution, replaceSet?)`（`replaceSet` 是条目名）；`RemoveFromSource`、`ChangeSource`、`Remove`；`GetCell(sourceId, output, entries)` → `RouteCellInfo`（类型不同时 `Enabled=false`）；`GetOutputRoutes` → `OutputRouteInfo(Entry, SourceId, Label, GroupPath, Choices, Current, Missing)`，按类型的 `SortRank`（姿态为解剖顺序）排好，选项只列类型相同且有这个条目的输入，标签和分组取自输入的 `EntryInfo`；`GetWarnings` 只对姿态输出：`Root` 和 `Hips` 来源不同时给出提示，否则为空。冲突对话框 VM 在 `App`，只消费这些结果。
- **`VmtOutputService(host)`**：`AssignDevice(output, index, sourceId, serial)`（serial=null → 删路由并清空行；否则 ReplaceAll 路由 + `AssignPathToRow` + `SyncRoutes`）、`GetDeviceOptions`（选项来自所有追踪器类型输入的 `Frames.Entries`，文字为“条目标签 (输入名)”，`VmtDeviceOptionInfo(SourceId, Serial, Text)`）、`GetSnapshot` → `VmtOutputSnapshot(Rows)`；驱动提示不在这里，见 `IEnvironmentState` 与 `VmbDriverDiagnosis`。
- **`TransceiverService(host, portProbe = null)`**（接收器/发射器的管理，界面直接用，全是普通 record、本地化字符串）：
  - `Protocols` → `ProtocolInfo(Id, Label, DefaultReceivePort, DefaultTransmitPort)`（已注册的多类型协议：`vmc`、`vmb`）。
  - 列表：`ListReceivers(protocolId?)` → `ReceiverInfo(Id, ProtocolId, ProtocolLabel, Alias, Port, LoopbackOnly, State, StateLabel, Message, PacketsPerSecond, UnknownMessageCount, UnknownAddresses, Users)`，`InUse` = 有使用者（没有就是“未使用”）；`ListTransmitters(protocolId?)` → `TransmitterInfo(…, Host, Port, RateHz, State, StateLabel, Message, FramesPerSecond, ErrorCount, Conflicts, Fault, Users)`，`Conflicts` 是 `TransmitterConflictInfo(Key, FirstOutputId/Name, SecondOutputId/Name, Text)`（`Text` 已本地化：“「A」和「B」都发了 键”），`Fault` 是启动失败的原因（如主机名解析失败）。`GetReceiver(id)`/`GetTransmitter(id)`；`UsersOfReceiver/UsersOfTransmitter(id)` → `TransceiverUser(Id, Name, Kind, IsSource)`（界面点击使用者跳转用 `Id`）。给下拉列表用：`ListReceivers(source.ProtocolId)`，当前选择是 `host.Engine.ReceiverOf(sourceId)`，选择后调 `host.SetReceiver`（发射器同理）。
  - 新建：`CreateReceiver(protocolId)`（从协议默认接收端口起往上找第一个“不和其他接收器冲突、不被自带收发输入声明、本机可绑定”的端口；别名 `"<协议名> :<端口>"`，如 `VMC :39540`；监听所有网卡）、`CreateTransmitter(protocolId)`（`127.0.0.1` + 协议默认发送端口 + 60 Hz；别名 `"<协议名> → 127.0.0.1:<端口>"`）→ `TransceiverResult(Ok, Id, Error, Users)`。`FindFreeReceivePort`、`DefaultReceiverAlias`、`DefaultTransmitterAlias` 单独可用。
  - 修改：`ValidateReceiver(editingId, alias, port, loopbackOnly)` / `ValidateTransmitter(alias, host, port, rateHz)` 返回错误文字或 null（别名非空、主机非空、端口 1–65535 且不与其他接收器/自带收发输入冲突、不被其他程序占用——自己的端口不算、频率 0 < f ≤ 1000，用于就地显示错误）；`UpdateReceiver(id, alias, port, loopbackOnly)` / `UpdateTransmitter(id, alias, host, port, rateHz)` 校验后经 `Engine.Replace*` 应用（同 id，使用者跟着走）。
  - 删除：`RemoveReceiver(id)` / `RemoveTransmitter(id)`：有使用者时什么都不改，返回 `Ok=false`、错误文字和 `Users`（界面据此禁用删除并列出使用者）；没人用的收发器保留，直到显式删除。
  - 构造函数的 `portProbe` 是“端口能否绑定”的探测函数（测试注入）；默认 `UdpOscReceiver.IsPortAvailable`。
- **`EndpointInfo`**：`StateLabel`、`OutputTarget(engine, output)`（挂发射器的输出显示发射器别名，没挂显示“未选择发射器”；自带收发的输出显示设置里的 `host:port` 或空）、`SourceAddress(engine, source, registry)`（挂接收器的输入显示接收器别名，没挂显示“未选择接收器”；声明了 UDP 端口的自带收发输入显示 `地址:端口`）、`ReceiverAddress(r)`/`TransmitterAddress(t)`、`NetworkListenPorts(engine, registry)`、`DescribeSource(source)`（状态行）、`DescribeReceiver(r)` → `ReceiverDiagnostics(Text, UnknownMessageCount, UnknownAddresses)`（未知地址列表取代原来 VMC 输入的“未知地址”页）、`DescribeTransmitter(engine, t)` → `TransmitterDiagnostics(Text, ConflictTexts)`、`DescribeConflict(engine, conflict)`。
- **设置编解码与校验**：值一律是字符串（Bool 为 `"true"`/`"false"`，选项为选项值）；`BuildSettings(fields, values, original)` 在原设置上覆盖字段，保留未知键，按字段类型写 JSON 类型（`IntChoice` 写数字）。校验：名称非空；Int 必须整数，`IsPort` 字段 1–65535；Double 为 0–1000 的正数；Text 非空。VMC/VMB 的端点没有设置字段（收发器的选择不是字段）。端口冲突只对自带收发、工厂实现了 `IUdpPortClaim` 的输入（现在内置适配器里没有）：先查引擎里的接收器和其他声明同端口的输入（`EndpointValidator.FindPortOwner`），再用 `UdpOscReceiver.IsPortAvailable` 查是否被其他程序占用（编辑时输入自己的端口不算）。接收器的端口检查在 `TransceiverService`。
- **数据目录**：`RuntimePaths.Default` = `%APPDATA%\VrMocapBox`，`LastProfile` = `last.json`，`Settings` = `settings.json`；测试注入临时目录。
- **偏好设置**：`settings.json` 的键为 `language`、`theme`（`light`/`dark`，null 或其他值 = 跟随系统，`AppPreferences.NormalizeTheme`）、`layout`。`AppPreferencesStore(paths).Load()` 永不抛异常（文件缺失/损坏/非法布局值 → 默认值）；`Save(prefs, out error)` 先写临时文件再替换，失败返回 false 并给出消息。`AppPreferences.ResolveLanguage(preferred, uiCulture, available)`：偏好语言可用就用它，否则系统语言以 zh 开头用 zh-CN，其余 en-US。
- **新端点默认值**：`EndpointDefaults.SuggestName` 同一侧重名时追加 " 2"、" 3"…；`SuggestSettings` 按字段默认值生成设置，自带收发输入的 `IsPort` 字段在 `CheckSourcePort` 报冲突时整体加 1（最多 100 次，之后返回最后一次的结果）。
- **线程**：Runtime 不创建线程也不持有 UI 同步上下文；所有类型假定由“界面线程 + 引擎后台线程”访问，需要线程安全的部分（`EngineHost` 计数器、`Faults`）已处理。回调（观察者、`Engine.Faulted`）可能来自后台线程。
- **Windows 防火墙**（只在 Windows 上；其他系统 `IsSupported=false`）：
  - 检查：`WindowsFirewallAccess.Check(ports)` 在调用线程（应是后台线程）加入 MTA，用源生成 COM（App 关闭了内置 COM：`BuiltInComInteropSupport=false`）读出当前网络类型、各配置文件的开关/“阻止所有传入连接”/默认入站动作、本地策略状态，以及所有**入站、UDP 或任意协议**的规则，再交给 `FirewallEvaluator.Evaluate(snapshot, 程序路径, 端口)`。端口来自 `EndpointInfo.NetworkListenPorts(engine, registry)`（非“仅本机”的接收器端口 + 声明了 UDP 端口且非“仅本机”的自带收发输入）；单个接收器的端口用 `NetworkListenPorts(receiver)`；没有端口时只看“所有端口”的规则。判定按防火墙的优先级：配置文件关闭 → 放行；阻止所有传入 / 策略使本地规则无效 → 拦截；任一匹配的阻止规则 → 拦截；匹配的允许规则或默认允许 → 放行。“匹配”= 启用、包含该配置文件、无服务限制、程序为“所有程序”或正是本程序（展开环境变量、忽略大小写比较完整路径）、协议 UDP/任意、本地端口为 `*` 或包含该端口。远程地址/接口类型限制不评估；组策略下发的规则读不到（策略覆盖本地规则时按“受限”处理）。
  - 结果 `FirewallStatus.Verdict`：`Allowed`（专用网络放行且当前网络放行；`BlockedProfiles` 列出当前仍拦截的其他网络类型）、`NotAllowed`（专用网络被拦截；`CanFix` 除非 `InboundRestricted`）、`NonPrivateNetwork`（专用网络已放行，但当前网络都是公用/域网络）、`FirewallOff`、`Unknown`（读取失败，`Error`）、`NotSupported`。`HasProgramBlockRules`：有针对本程序的阻止规则（多半是在系统弹窗里点了“取消”）；`OtherBlockingRuleNames`：针对所有程序的阻止规则，只报告不修改。
  - 修复：`FirewallEvaluator.PlanFix` 只做两件事——没有放行本程序（UDP、所有端口、专用网络）的规则时，添加规则 `FirewallEvaluator.RuleName`（“VrMocapBox (UDP-In)”，仅本程序、入站、UDP、所有本地端口、**仅专用网络**；已有同名且指向本程序的规则则修复它而不是重复添加）；把针对本程序的 UDP/任意协议阻止规则中的“专用”去掉（其他配置文件照旧阻止；去掉后没有配置文件则禁用该规则）。**从不**放行公用网络、不改其他程序或“所有程序”的规则、不改配置文件开关。`WindowsFirewallAccess.AllowAsync` 以 `runas` 启动本程序 `FirewallHelper.AllowArgument`（`--firewall-allow-udp`），Windows 弹出 UAC；辅助进程在 `Main` 里调用 `FirewallHelper.RunAllow(FirewallHelper.CurrentProgramPath())`，总是只放行**它自己的路径**，退出码 0 = 已放行、2 = 仍被其他设置拦截、3 = 出错、4 = 不支持、5 = 无管理员权限；UAC 被拒绝 → `Cancelled`。通过 `dotnet xxx.dll` 运行时程序路径为 null（不会给 dotnet.exe 加规则）。
  - 注意 FirewallAPI 的数值型 getter（如 `Profiles`）是把位 **或** 进调用方的输出变量，不是赋值，所以 COM 声明里这些 getter 用初始化为 0 的 `ref` 参数（`GetInt`/`GetBool`），不要改回返回值形式。
- 测试：`tests/VrMocapBox.Runtime.Tests`（`FirewallTests`：判定与修复计划的纯逻辑、文案、辅助进程退出码，以及在 Windows 上只读读取真实防火墙；`RuntimeTests`：注册表、Replace 保留路由和挂接、观察者在复合操作后只调用一次、端口冲突、描述符校验、设置往返；`TransceiverServiceTests`：自动选端口、默认别名、校验、使用中不能删、修改后使用者跟着走；`LoopbackIntegrationTests`：用真实的 VMC / VMB 协议在回环地址上跑通“输出 → 发射器 → UDP → 接收器 → 输入”，以及未知地址和条目冲突的报告；`RoutingServiceTests`、`VmtOutputServiceTests`、`ProfileSessionTests`、`AppPreferencesTests`、`EndpointDefaultsTests`、`EndpointDisplayTests`；`SamplesTests`：`samples/*.json` 都能无警告加载；`ArchitectureTests`：项目层次；`LocaleFilesTests`：所有项目的语言文件）。测试里用 `TestSources.cs` 的 `FakeSource` 直接往输入的帧里写数据。

## 如何添加新的源/输出

完整步骤见 [Core README 的“如何添加新的源/输出”](../VrMocapBox.Core/README.md#如何添加新的源输出完整步骤)。Runtime 侧只需要两处：
1. `VrMocapBox.Runtime.csproj` 加对新适配器项目的 `ProjectReference`；
2. `RuntimeAdapters.CreateRegistry` 里调用 `FooAdapters.Register(registry)`（需要驱动等服务时，仿照 `VmtAdapters.Register(registry, driverProvider)` 由 `RuntimeServices` 传入）。

界面和 CLI 不需要改：端点类型选择、设置表单、校验都由工厂的 `KindLabel`/`Fields` 驱动；挂在收发器上的端点（工厂的 `ProtocolId` 不为 null）由界面显示收发器下拉列表（`TransceiverService`），自带收发且监听 UDP 的输入实现 `IUdpPortClaim` 参与端口冲突检查。新的多类型协议只需 `registry.RegisterProtocol(...)`，收发器管理自动覆盖。若适配器需要在路由变化时对账，实现 `IRouteObserver` 并在 `Register` 里 `AddRouteObserver`，`EngineHost.SyncRoutes` 会自动调用。若需要专门的界面（像 VMT 的追踪器行），逻辑放在 Runtime 的 `*Service`（如 `VmtOutputService`），界面只绑定其快照。
