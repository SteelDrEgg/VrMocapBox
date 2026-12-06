# VrMocapBox.Runtime

**无 UI 的应用逻辑层**：适配器注册、引擎宿主、配置会话、路由与 VMT 分配的业务规则、端点设置的编解码与校验。App（Avalonia）和 CLI 都只通过它使用 Core 和各适配器，界面只做展示。目的是以后整体重做界面时，不丢任何业务逻辑。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| **唯一知道“有哪些适配器”的地方**：`RuntimeAdapters.CreateRegistry` | 任何 UI 类型、绑定、对话框、Dispatcher、定时器——在 `App`（Runtime 自己没有定时器，由界面定时调用） |
| `EngineHost`：持有当前 `Engine`、版本计数/脏标记/故障记录、加载/新建/捕获、增删与替换端点、路由观察者的唯一出口 | 协议与设备细节——在各 `Adapters.*` |
| `ProfileSession`：当前文件路径、打开/保存/另存、`last.json` 自动保存（去抖）、标题与脏状态 | 文件选择器、确认框、错误框——在 `App` |
| `RoutingService`：应用/解决冲突路由、单元格状态、输出路由列表与排序、警告文案 | 路由表数据结构——`Core.RoutingTable` |
| `VmtOutputService`：把设备分配到虚拟追踪器行、选项列表、给 UI 的快照 | VMT 行本身的状态机——`Adapters.Vmt.VmtOutput` |
| `EndpointSettingsCodec`/`EndpointValidator`：按 `EndpointField` 描述符做设置读写与校验，源端口冲突检查 | 字段描述符的定义——在各适配器工厂（类型在 `Core`） |
| `AppPreferencesStore`/`AppPreferences`：`settings.json`（语言、窗口布局）读写与语言解析；`EndpointDefaults`：新端点的默认名称/设置 | |
| `RuntimeServices`：注册表 + 按需创建的 `VmbDriverService`；`RuntimePaths`：数据目录；`EndpointInfo`：状态/目标/诊断文本 | |
| Windows 防火墙：读取规则（COM，只读不需管理员）、判断本程序能否收到其他电脑的 UDP、一键修复的最小改动与提权辅助进程、相关文案 | 提示条、确认框、UAC 之外的任何界面——在 `App`（`Shell/FirewallVm`） |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Osc`（`UdpOscReceiver.IsPortAvailable`）、`Adapters.Vmc`、`Adapters.SteamVR`、`Adapters.Vmt`。`AllowUnsafeBlocks` 仅为源生成的 COM / `LibraryImport` 互操作（`WindowsFirewallStore`）而开。
- **禁止**引用 `App`、`Cli`，**禁止**引用任何 Avalonia / `CommunityToolkit.*` 包（以及其他 UI 框架）。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。
- 只有 `Runtime`（以及按需的 `Cli`/`App` 里要用适配器专有类型的少数地方）能同时看到多个适配器；适配器彼此之间不应靠它互相耦合。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 新增/移除一个内置适配器 | `RuntimeServices.cs` 的 `RuntimeAdapters.CreateRegistry`（+ csproj 引用）；完整步骤见 [Core README](../VrMocapBox.Core/README.md#如何添加新的源输出完整步骤) |
| 驱动服务何时创建/启动、测试注入 | `RuntimeServices.cs`（`Driver`、构造函数重载） |
| 加载/新建/替换端点、路由观察者调用时机、版本计数、脏标记、故障记录 | `EngineHost.cs`（`Load`、`ReplaceSource/Output`、`SyncRoutes`、`*Version`、`Faults`、`NextId`） |
| 配置文件打开/保存/另存、`last.json` 自动保存、窗口标题、丢弃确认条件 | `ProfileSession.cs`；数据目录 `RuntimePaths.cs` |
| 路由应用/冲突解决/删除/换源、单元格三态、输出路由列表排序、Root/Hips 警告 | `RoutingService.cs` |
| 把设备分配到 VMT 行、设备下拉选项、驱动提示条 | `VmtOutputService.cs` |
| 端点设置字段的读写（保留未知键，如 VMT 的 `trackers`） | `EndpointSettingsCodec.cs` |
| 表单校验与错误文案（`runtime.validator.*`，字段名用 `Loc.T(field.LabelKey)`）、源端口冲突/占用检查 | `EndpointValidator.cs`（`ValidateFields`、`Validate`、`CheckSourcePort`） |
| 状态文案、输出目标 `host:port`、源监听地址（`SourceAddress`）、源诊断文本 | `EndpointInfo.cs` |
| 用户偏好（`settings.json`：`language`、`layout.detailHeight/sourcesWidthRatio`）、语言解析 | `AppPreferences.cs`（`AppPreferencesStore.Load/Save`、`AppPreferences.ResolveLanguage`） |
| 新端点的默认名称（自动加 " 2"、" 3"）与默认设置（源端口冲突时递增） | `EndpointDefaults.cs`（`SuggestName`、`SuggestSettings`） |
| 防火墙判断规则（哪些规则算数、优先级、端口列表、程序路径比较）、判定结果 `FirewallVerdict`、一键修复改什么 | `Firewall.cs`（`FirewallEvaluator.Evaluate`/`IsAllowed`/`PlanFix`，纯逻辑，有单元测试） |
| 读写 Windows 防火墙（COM 接口声明、读取规则、应用修复计划） | `WindowsFirewallStore.cs`（`INetFwPolicy2`/`INetFwRules`/`INetFwRule`，槽位顺序与 netfw.h 一致） |
| 检查/修复的对外接口、提权辅助进程（参数、退出码、规则名与描述）、防火墙文案（`runtime.firewall.*`） | `FirewallService.cs`（`IFirewallAccess`、`WindowsFirewallAccess`、`FirewallHelper`、`FirewallTexts`）；需要检查的端口 `EndpointInfo.NetworkListenPorts` |
| Runtime 自己的文字（key 前缀 `runtime.`） | `Locales/zh-CN.json`、`Locales/en-US.json`，经 `L.cs` 读取；`RuntimeAdapters.CreateRegistry` 会注册本程序集 |

## 对外接口 / 约定

- **`RuntimeServices`**（`IDisposable`）：`Registry` 和 `Driver`（`VmbDriverService`，**首次读取时才创建并启动**；创建 VMT 输出时也会触发）。所以 CLI 只在配置里有 SteamVR 输出时才占用反馈端口；App 用 `new RuntimeServices(startDriver: true)`。`new RuntimeServices(AdapterRegistry)` 和 `new RuntimeServices(Func<VmbDriverService>)` 供测试/嵌入（后者用临时端口、无定时器的驱动服务）。
- **`EngineHost(RuntimeServices, ownsServices = false)`**：`Engine` 事件在后台线程触发，这里只改计数器/脏标记，界面在自己的定时器里轮询 `TopologyVersion`/`RoutesVersion`/`ChannelsVersion`、`IsDirty`、`Faults`。`SyncRoutes()` 依次调用 `Registry.RouteObservers`：路由表 `Changed` 时自动调用，`Load`/`ReplaceSource`/`ReplaceOutput` 期间挂起、结束时只调用一次；界面在路由表之外需要强制同步时（把设备拖入某行）也调它。`ReplaceSource/Output` 重建同 id 端点并还原路由；`RemoveOutput` 同时清掉故障记录。
- **`ProfileSession(host, paths = null, autosave = true)`**：纯数据，没有自己的定时器；界面定时调 `Tick()`（测试用 `Tick(long nowTicks)`），脏且距最后一次修改超过 `AutosaveDelayMs`（1500）才写 `last.json`；未命名配置随后变干净，已命名文件保持脏直到显式保存。`Initialize(initial?)` 加载 initial 或 `last.json` 并启动引擎，返回要显示的状态文本（失败为“加载上次的配置失败: …”，有警告为“加载警告: …”，否则 null）。`Open/Save/SaveAs` 返回 `ProfileResult(Ok, Message)`；`NeedsDiscardConfirmation` 仅在“已命名文件且有未保存更改”时为 true。
- **`RoutingService(host)`**：`CountOutputsFedBy(sourceId)`（有路由的输出个数，卡片用）；`Apply` 无冲突直接应用，有冲突什么也不改并返回 `RouteConflict` 列表；`Resolve(…, ConflictResolution, replaceSet?)`；`GetCell` → `RouteCellInfo`；`GetOutputRoutes` 已按 Root→骨骼解剖顺序→字母序排好；`GetWarnings` 为 Root/Hips 来源不一致的中文提示，否则取库的校验信息。冲突对话框 VM 在 `App`，只消费这些结果。
- **`VmtOutputService(host)`**：`AssignDevice(output, index, sourceId, path)`（path=null → 删路由并清空行；否则 ReplaceAll 路由 + `AssignPathToRow` + `SyncRoutes`）、`GetDeviceOptions`、`GetDriverHints()`（驱动未运行 / 已过时）、`GetSnapshot` → `VmtOutputSnapshot(ShowDriverHint, ShowOutdatedHint, Rows)`；驱动提示由 `host.Driver.Status`（`!DriverAlive` / `DriverAlive && DriverOutdated`）得出。
- **设置编解码与校验**：值一律是字符串（Bool 为 `"true"`/`"false"`，选项为选项值）；`BuildSettings(fields, values, original)` 在原设置上覆盖字段，保留未知键，按字段类型写 JSON 类型（`IntChoice` 写数字）。校验：名称非空；Int 必须整数，`IsPort` 字段 1–65535；Double 为 0–1000 的正数；Text 非空。端口冲突通过工厂的 `IUdpPortClaim`：先查引擎里其他声明同端口的源，再用 `UdpOscReceiver.IsPortAvailable` 查是否被其他程序占用（编辑时源自己的端口不算）。
- **数据目录**：`RuntimePaths.Default` = `%APPDATA%\VrMocapBox`，`LastProfile` = `last.json`，`Settings` = `settings.json`；测试注入临时目录。
- **偏好设置**：`settings.json` 的键为 `language`、`layout`、`firewallNoticeDismissed`（防火墙提示条"不再提示"）。`AppPreferencesStore(paths).Load()` 永不抛异常（文件缺失/损坏/非法布局值 → 默认值）；`Save(prefs, out error)` 先写临时文件再替换，失败返回 false 并给出消息。`AppPreferences.ResolveLanguage(preferred, uiCulture, available)`：偏好语言可用就用它，否则系统语言以 zh 开头用 zh-CN，其余 en-US。
- **新端点默认值**：`EndpointDefaults.SuggestName` 同一侧重名时追加 " 2"、" 3"…；`SuggestSettings` 按字段默认值生成设置，源的 `IsPort` 字段在 `CheckSourcePort` 报冲突时整体加 1（最多 100 次，之后返回最后一次的结果）。
- **线程**：Runtime 不创建线程也不持有 UI 同步上下文；所有类型假定由“界面线程 + 引擎后台线程”访问，需要线程安全的部分（`EngineHost` 计数器、`Faults`）已处理。回调（观察者、`OutputFaulted`）可能来自后台线程。
- **Windows 防火墙**（只在 Windows 上；其他系统 `IsSupported=false`）：
  - 检查：`WindowsFirewallAccess.Check(ports)` 在调用线程（应是后台线程）加入 MTA，用源生成 COM（App 关闭了内置 COM：`BuiltInComInteropSupport=false`）读出当前网络类型、各配置文件的开关/“阻止所有传入连接”/默认入站动作、本地策略状态，以及所有**入站、UDP 或任意协议**的规则，再交给 `FirewallEvaluator.Evaluate(snapshot, 程序路径, 端口)`。端口来自 `EndpointInfo.NetworkListenPorts`（声明了 UDP 端口且非“仅本机”的源）；没有端口时只看“所有端口”的规则。判定按防火墙的优先级：配置文件关闭 → 放行；阻止所有传入 / 策略使本地规则无效 → 拦截；任一匹配的阻止规则 → 拦截；匹配的允许规则或默认允许 → 放行。“匹配”= 启用、包含该配置文件、无服务限制、程序为“所有程序”或正是本程序（展开环境变量、忽略大小写比较完整路径）、协议 UDP/任意、本地端口为 `*` 或包含该端口。远程地址/接口类型限制不评估；组策略下发的规则读不到（策略覆盖本地规则时按“受限”处理）。
  - 结果 `FirewallStatus.Verdict`：`Allowed`（专用网络放行且当前网络放行；`BlockedProfiles` 列出当前仍拦截的其他网络类型）、`NotAllowed`（专用网络被拦截；`CanFix` 除非 `InboundRestricted`）、`NonPrivateNetwork`（专用网络已放行，但当前网络都是公用/域网络）、`FirewallOff`、`Unknown`（读取失败，`Error`）、`NotSupported`。`HasProgramBlockRules`：有针对本程序的阻止规则（多半是在系统弹窗里点了“取消”）；`OtherBlockingRuleNames`：针对所有程序的阻止规则，只报告不修改。
  - 修复：`FirewallEvaluator.PlanFix` 只做两件事——没有放行本程序（UDP、所有端口、专用网络）的规则时，添加规则 `FirewallEvaluator.RuleName`（“VrMocapBox (UDP-In)”，仅本程序、入站、UDP、所有本地端口、**仅专用网络**；已有同名且指向本程序的规则则修复它而不是重复添加）；把针对本程序的 UDP/任意协议阻止规则中的“专用”去掉（其他配置文件照旧阻止；去掉后没有配置文件则禁用该规则）。**从不**放行公用网络、不改其他程序或“所有程序”的规则、不改配置文件开关。`WindowsFirewallAccess.AllowAsync` 以 `runas` 启动本程序 `FirewallHelper.AllowArgument`（`--firewall-allow-udp`），Windows 弹出 UAC；辅助进程在 `Main` 里调用 `FirewallHelper.RunAllow(FirewallHelper.CurrentProgramPath())`，总是只放行**它自己的路径**，退出码 0 = 已放行、2 = 仍被其他设置拦截、3 = 出错、4 = 不支持、5 = 无管理员权限；UAC 被拒绝 → `Cancelled`。通过 `dotnet xxx.dll` 运行时程序路径为 null（不会给 dotnet.exe 加规则）。
  - 注意 FirewallAPI 的数值型 getter（如 `Profiles`）是把位 **或** 进调用方的输出变量，不是赋值，所以 COM 声明里这些 getter 用初始化为 0 的 `ref` 参数（`GetInt`/`GetBool`），不要改回返回值形式。
- 测试：`tests/VrMocapBox.Runtime.Tests`（`FirewallTests`：判定与修复计划的纯逻辑、端口列表、文案、辅助进程退出码，以及在 Windows 上只读读取真实防火墙和一个不加入防火墙的独立规则对象的属性往返；`RuntimeTests`：Replace 还原路由、观察者在复合操作后只调用一次、端口冲突、描述符校验、设置往返；`ProfileSessionTests`；`RoutingServiceTests`；`VmtOutputServiceTests`；`AppPreferencesTests`、`EndpointDefaultsTests`、`EndpointDisplayTests`（`SourceAddress`、`CountOutputsFedBy`））。

## 如何添加新的源/输出

完整步骤见 [Core README 的“如何添加新的源/输出”](../VrMocapBox.Core/README.md#如何添加新的源输出完整步骤)。Runtime 侧只需要两处：
1. `VrMocapBox.Runtime.csproj` 加对新适配器项目的 `ProjectReference`；
2. `RuntimeAdapters.CreateRegistry` 里调用 `FooAdapters.Register(registry)`（需要驱动等服务时，仿照 `VmtAdapters.Register(registry, driverProvider)` 由 `RuntimeServices` 传入）。

界面和 CLI 不需要改：端点类型选择、设置表单、校验、端口冲突检查都由工厂的 `KindLabel`/`Fields`/`IUdpPortClaim` 驱动。若适配器需要在路由变化时对账，实现 `IRouteObserver` 并在 `Register` 里 `AddRouteObserver`，`EngineHost.SyncRoutes` 会自动调用。若需要专门的界面（像 VMT 的追踪器行），逻辑放在 Runtime 的 `*Service`（如 `VmtOutputService`），界面只绑定其快照。
