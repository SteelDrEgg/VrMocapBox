# VrMocapBox.App

Avalonia 图形界面（程序集名 `VrMocapBox`，`WinExe`）。**只做展示和线程编排**：所有应用逻辑都在 `Runtime`，这里把 Runtime 的结果绑定到控件。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| 主窗口、详情区框架与各端点页面、对话框的 XAML 与绑定 | 路由规则、冲突检测、配置读写、自动保存策略、设置校验——`Runtime` |
| ViewModel：命令、选择状态、树节点展开/复选框、`Tick` 里的版本计数轮询与 30 Hz/2 Hz 分频 | 协议、设备、驱动安装逻辑——`Adapters.*`（状态文案/按钮可用性的纯逻辑在适配器的 `VmbDriverUiLogic`/`VmtUiLogic`） |
| UI 线程合并刷新（Dispatcher 投递）、文件选择器、确认框、错误框 | 业务数据结构——`Core` |
| 截图模式与冒烟测试（`--screenshots`、`--smoke-test`） | |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Runtime`、`Adapters.Vmt`（直接用到 `VmtOutput`、`VmbDriverService`/`VmbDriverInstaller`、`VmtUiLogic`、`VmbDriverUiLogic`、`SteamVrSettingsEditor` 等类型；其余适配器经 `Runtime` 传递引用）；包：Avalonia 12（`Avalonia`、`.Desktop`、`.Headless`、`.Skia`、`.Themes.Fluent`）、`CommunityToolkit.Mvvm`。
- 是**唯一**允许引用 Avalonia/MVVM 包的项目；不要在 `Core`/`Osc`/适配器/`Runtime` 里引入它们。
- 不得被任何其他 `src/` 项目引用（它是应用层的顶端）。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 启动、`EngineHost`/`ProfileSession` 的创建与销毁、30 Hz 定时器之外的冒烟流程 | `App.axaml.cs`、`Program.cs` |
| 主窗口：自定义标题栏（菜单、配置名、状态、启停）、详情卡片、两个面板、分隔条与布局偏好 | `Shell/MainWindow.axaml(.cs)`、`Shell/MainViewModel.cs` |
| 面板（卡片列表、"+"、垃圾桶）与卡片（状态点、徽标、速率、第二行） | `Shell/EndpointPanelVm.cs`、`EndpointPanelView.axaml(.cs)`、`EndpointCardVm.cs` |
| 添加窗口（左侧分类、右侧 kind 卡片） | `Shell/AddEndpointVm.cs`（`AddKindVm`、`AddCategoryVm`）、`AddEndpointWindow.axaml(.cs)`；分类规则 `Runtime.EndpointCatalog`；卡片说明 `IAdapterFactory.Description` |
| 菜单命令（新建/打开/保存/另存为/SteamVR 设置/接收器/发射器/语言）、偏好设置的读写 | `Shell/MainViewModel.cs`（`AppPreferencesStore` 由 `App.axaml.cs` 创建并传入） |
| 工具 → Windows 防火墙、各适配器详情页里的提示（防火墙 / SteamVR / 驱动）及其按钮 | `Shell/AppNavigator.cs`（`NavigationTarget` → 打开什么；防火墙检查与修复流程）；提示框 `Endpoints/Common/HintsVm` + `HintsView`，各适配器的判断在 `NetworkSourceHints`、`Endpoints/Vmt/VmtHints.cs`、`Endpoints/SteamVr/`；环境状态来自 `Runtime` 的 `IEnvironmentState`；提权辅助进程入口在 `Program.Main`（`--firewall-allow-udp`）；冒烟用的假实现 `Services/FirewallAccessStubs.cs` |
| 主题颜色（亮/暗）、图标几何、分隔条圆点样式 | `App.axaml`（`ThemeDictionaries`；视图里只用 `DynamicResource`） |
| 轮询与刷新节奏（`Tick`） | `Shell/MainViewModel.Tick`（版本计数 `TopologyVersion/RoutesVersion/EntriesVersion` 来自 `EngineHost`，组装成 `DetailTick` 转给当前详情页） |
| 详情区框架：导航、当前页、outline、页面 VM→View 映射 | `Detail/`：`DetailHostVm/View`、`IDetailPage`/`DetailPageBase`/`DetailTick`、`PageViewRegistry`（`PageViewLocator`）、`OutlineAnchor` |
| 某类端点有哪些页、徽标颜色、卡片第二行 | `Endpoints/IEndpointUiModule.cs`（卡片第二行默认：类型名、接收器/发射器别名、路由数、条目数）；注册表 `Endpoints/EndpointUiRegistry.cs`（`CreateDefault()` 一行一个模块）；默认页 `DefaultPages.cs`、`DefaultEndpointUi.cs` |
| 通用页：状态 / 参数（字段自动生成、应用·还原；有 `ProtocolId` 的端点另有接收器/发射器下拉列表，选择立即生效）/ 转发 | `Endpoints/Common/`：`StatusPage`、`SettingsPage`（+`FieldVms.cs`、`TransceiverPicker.cs`）、`SourceRoutingPage`（+`EntryNodeVm.cs`，含 `RouteCellVm`）、`OutputRoutingPage`（含 `OutputNodeVm`）及各自的 `*View.axaml` |
| 接收器窗口 / 发射器窗口（列表、新增、删除、编辑与就地校验、状态、未知地址、防火墙提示、条目冲突、使用者跳转），从"选项"菜单和下拉列表的"管理…"打开 | `Transceivers/`：`TransceiversVm`（含 `TransceiverItemVm`）、`TransceiversWindow.axaml`；打开方式 `INavigator.ShowTransceivers` → `AppNavigator` → `IDialogService.ShowTransceivers`；逻辑全在 `Runtime.TransceiverService` |
| SteamVR 输出：虚拟追踪器行、驱动提示 | `Endpoints/Vmt/`：`VmtTrackersPage`、`VmtTrackerRowVm.cs`、`VmtHints.cs`（用 `VmbDriverDiagnosis` 给出具体原因） |
| 界面文字 | `Locales/zh-CN.json`、`en-US.json`（key 前缀 `app.`）；XAML 用 `{l:Tr app.xxx}`（`Localization/Tr.cs`），VM 里用 `Loc.T/F/N`（或 `L.T/F/N`） |
| 添加端点 / 默认名称与端口 | 面板的 `AddCommand`（`Shell/EndpointPanelVm.cs`）→ `Runtime.EndpointDefaults`；编辑在"参数"页（`Endpoints/Common/SettingsPage.cs`、`FieldVms.cs`），编解码与校验在 `Runtime` |
| 路由冲突对话框（按 `EntryKey`，分组和标签由调用方传入） | `Dialogs/ConflictVm.cs`、`ConflictDialog.axaml`；冲突检测在 `Runtime.RoutingService` |
| SteamVR 设置/VMB 驱动对话框 | `Dialogs/SteamVrSettingsVm.cs`、`VmbDriverVm.cs`（`IVmbDriverBackend`）、`SteamVrSettingsDialog.axaml` |
| 弹窗/文件选择抽象（冒烟模式用自动确认的 `AutoDialogService`） | `Services/IDialogService.cs`、`Dialogs/DialogService.cs` |
| 文档截图 | `Services/ScreenshotMode.cs`（假源、假驱动后端、headless Skia；输出到 `docs/screenshots`） |
| 值转换器（状态点颜色、冲突高亮）、字体回退 | `Shell/Converters.cs`；`Program.BuildAvaloniaApp`（CJK 字体回退） |

## 接收器 / 发射器（`Transceivers/`、`Endpoints/Common/TransceiverPicker.cs`）

- **下拉列表**（`TransceiverPicker`，参数页"基本设置"里，只对 `ProtocolId` 不为 null 的端点显示）：列出同协议的收发器，加"（未选择）"、"新建…"（`TransceiverService.Create*`，自动选端口，选中新建的）、"管理…"（打开窗口，选中当前的）。选择经 `EngineHost.SetReceiver/SetTransmitter` 立即生效，不经"应用"。
- **窗口**：`TransceiversVm(isReceiver)` 一个类两个实例（接收器窗口、发射器窗口），`AppNavigator` 持有并缓存，`DialogService` 保证每种只开一个窗口（再次打开只是置前）。窗口自己以 2 Hz 调用 `Refresh()`；正在编辑的字段不会被刷新覆盖。删除按钮在有使用者时禁用并列出使用者；点使用者调用 `MainViewModel.SelectEndpoint`（选中卡片，保持当前页）并把主窗口置前。
- 新建的 VMC/VMB 端点（"+"）自动挂到同协议的第一个接收器/发射器，没有则新建一个（`EndpointPanelVm.AttachDefaultTransceiver`）。

## 外壳（`Shell/`）

```
Shell/        MainWindow（自定义标题栏 + 主体布局）、MainViewModel、EndpointPanelVm/View、EndpointCardVm、Converters
Detail/       详情区框架（导航 / 当前页 / outline）
Endpoints/    端点 UI 模块与各页面（见下）
Dialogs/      路由冲突、SteamVR 设置对话框及其 VM，DialogService
Localization/ Tr 标记扩展与绑定源；Locales/ 为 App 自己的 zh-CN / en-US 文字
Services/     IDialogService、截图模式
```

- **标题栏**：`ExtendClientAreaToDecorationsHint=True` + `PreferSystemChrome`（保留系统最小化/最大化/关闭按钮，Windows 贴靠照常）。从左到右：菜单、配置名（有未保存修改加 `*`）、最近一条状态消息（悬停看全文）、启动/停止按钮；右侧（Windows）留出 140 px 给系统按钮，只在 `IsExtendedIntoWindowDecorations` 为真时才留。**拖动**：Avalonia 在这种模式下把标题栏区域交给客户区处理，所以标题栏 Grid 的 `PointerPressed` 处理空白处/文字：单击 `BeginMoveDrag`，双击切换最大化；菜单和按钮自己处理（并标记 Handled），不会触发拖动。
- **选择**：两个面板共用一个选择（`MainViewModel.SelectedCard`）。在一个面板选中会清掉另一个，并为所选端点建立详情页（保持当前页 key）。拓扑变化时 `Sync()` 按实例复用卡片、按 id 恢复选择，只有选中的端点实例变了才重建详情页（所以无关的变化不会丢掉"参数"页里未应用的修改）。
- **添加 / 删除**："+" 是面板的 `OpenAddCommand`：经 `IDialogService.PickEndpointKindAsync` 打开模态的添加窗口（`AddEndpointVm`：分类来自 `Runtime.EndpointCatalog`——面捕类型 → 面捕，姿态/追踪器 → 动捕，其余 → 其他；默认选中第一个非空分类；卡片显示 `KindLabel`、类型徽标（模块颜色）和 `Description`）。点卡片即选定并关窗，再调用 `AddCommand`：`EndpointDefaults.SuggestName/SuggestSettings` → `EngineHost.Add*` → 选中新卡片并切到"参数"页。垃圾桶是 `DeleteCommand`（没有选中时不可用），确认文字带路由数。双击卡片 = 选中并打开"参数"页。
- **语言**：选项 → 语言（每个 `Loc.AvailableLanguages` 一项，原生名，单选）。`MainViewModel.SetLanguageCommand` 设置 `Loc.Language` 并写入偏好设置；`{l:Tr}` 绑定自动刷新（`LocalizationSource` 同时发出 `Item` 和 `Item[]` 通知，自定义索引器绑定只认前者），VM 里缓存的文字靠重建（详情页、卡片徽标、面板标题）。
- **主题**：选项 → 主题（跟随系统 / 浅色 / 深色，单选）。`MainViewModel.SetThemeCommand` 经 `ThemeSupport.Apply` 设置 `Application.RequestedThemeVariant`（跟随系统 = `Default`）并写入偏好设置；启动时在建窗口前应用。单选项的勾选由 `MainWindow.UpdateThemeMenu` 按 `MainViewModel.Theme` 设置。
- **防火墙 / 环境提示**：`IEnvironmentState`（`Runtime`，只读事实：SteamVR、VMB 驱动、按端口集合的防火墙状态，后台按需刷新，读取从不阻塞）由 `App` 创建并注入 `EndpointUiContext.Environment`。详情页的状态页用 `HintsVm`（`StatusPage.Extras`）显示提示框：有 UDP 监听端口且不是"仅本机"的源（`IUdpPortClaim`，`DefaultPages.For` 自动加入 `NetworkSourceHints`）在 `NeedsAttention` 时显示防火墙提示（`FirewallTexts.StatusLines` 的几行状态；专用网络上「放行」→ `FirewallAllow`，否则「打开防火墙设置」）；SteamVR 输出显示驱动诊断；SteamVR 源显示未安装 / 未运行。按钮只指定 `NavigationTarget`，由 `AppNavigator` 打开（确认框 → `AllowAsync` 以 `runas` 启动本程序 `--firewall-allow-udp`，UAC → 重新检查；成功只在状态栏提示，其他结果弹窗说明）。工具 → Windows 防火墙… 随时检查并显示完整状态。接收器的防火墙提示在接收器窗口里（`NetworkSourceHints.ForPorts`，按该接收器的端口判断）；自带收发且声明了 UDP 端口的输入（`IUdpPortClaim`）仍在状态页显示。非 Windows 上菜单项隐藏。冒烟模式用 `SmokeFirewallAccess`（不读也不改真实防火墙，URI 只记录），截图模式用 `NoEnvironmentState`。
- **布局偏好**：`AppPreferences.Layout`（详情卡片高度、输入源宽度占比）在窗口首次布局后恢复，关闭时保存；冒烟/截图模式不读写真实的偏好设置文件（`MainViewModel` 的 `preferencesStore` 为 null）。
- **主题**：颜色都在 `App.axaml` 的 `ThemeDictionaries`（`App*Brush`），视图只用 `DynamicResource`；徽标颜色来自模块（`IEndpointUiModule.BadgeColor`；VMC 系列绿色、VMB 系列青色，在 `EndpointUiRegistry.CreateDefault()` 里按 kind 登记），文字色按对比度自动选黑/白。
- **文字**：App 里所有用户可见文字走 `Locales/*.json`；`LocaleFilesTests` 会拦截 `.cs/.axaml` 里注释之外的汉字（`ScreenshotMode.cs` 与 `App.axaml.cs` 里的假数据/冒烟数据例外）。

## 详情页模块（`Detail/`、`Endpoints/`）

- 选中一个端点 → `MainViewModel` 经 `EndpointUiRegistry.Find(kind, isSource)` 找到该类型的 `IEndpointUiModule`（没有专门模块就用 `DefaultEndpointUi`：状态 / 参数 / 转发），用 `EndpointUiContext`（Host、Routing、Dialogs、Id、Source/Output、Factory）创建页面，包进 `DetailHostVm`。
- **新增适配器不需要写任何界面代码**。需要专门界面时：在 `Endpoints/<Foo>/` 写一个模块类（`CreatePages` 里先 `DefaultPages.For(ctx)` 再替换/插入页面；页面特有的 VM/View 在 `RegisterViews` 里登记），然后在 `EndpointUiRegistry.CreateDefault()` 加一行 `Register`。只需要徽标颜色时注册 `new DefaultEndpointUi(kind, isSource, color)`（SteamVR 源就是这样）。
- **Tick**：只有当前页收到 30 Hz 的 `Tick(DetailTick)`（`Slow` 约 2 Hz；`TopologyChanged/RoutesChanged/EntriesChanged` 来自版本计数）；页面被激活时先收到一次全部为 true 的 Tick。`StatusPage.Extras` 里实现 `ITickable` 的 VM 随页面收到 Tick。
- **保持页面**：`DetailHostVm.PreferredKey` 只在用户选页时更新，目标端点没有该 key 时回退到第一页但不改 PreferredKey。端点被 `Replace*`（参数页"应用"）或拓扑变化后，`MainViewModel.SyncLists` 重建详情并带回同一个 key。
- **outline**：页面把 `OutlineItem(id, title)` 放进 `Outline`，在 View 的分节标题上写 `d:OutlineAnchor.Id="…"`；`DetailHostView` 点击后在当前页 View 里找到同 id 的控件并 `BringIntoView()`。
- **语言切换**：`Tr`（`{l:Tr key}`）是对 `LocalizationSource` 索引器的单向绑定，`Loc.LanguageChanged` 时在 UI 线程发出 `Item[]` 通知，XAML 里的文字即时刷新。VM 里缓存的文字（页面标题、字段标签、`Loc.F` 拼出的字符串）则靠**重建**：`MainViewModel` 订阅 `Loc.LanguageChanged`，在 UI 线程重建详情（同一个 page key）、刷新卡片的类型徽标、面板标题和语言菜单。所以页面可以在构造时缓存本地化文字；代价是切换语言会丢弃参数页未应用的修改。

## 对外接口 / 约定

- 命令行参数：`--smoke-test`（走一遍新外壳：接收器窗口里的防火墙提示与一键修复（假实现）、选择、对话框与窗口、源路由页（分组全选）、参数页应用与收发器下拉列表（新建/切换/管理）、收发器的删除限制与就地校验、"+" 添加（唯一名称、自动挂到已有的接收器/发射器）、跨面板选择、垃圾桶删除（自动确认）、语言切换；成功输出 `SMOKE OK` 且退出码 0）、`--screenshots [目录]`（headless 渲染 PNG 后退出，含接收器/发射器窗口、en-US 与深色各一张；数据：假的 SteamVR 追踪器输入 + 经回环地址发给真实接收器的 VMC 姿态包 + 真实的 VMC 姿态/追踪器输出和发射器）、`--firewall-allow-udp`（**内部用**：防火墙修复的提权辅助进程，由 `WindowsFirewallAccess.AllowAsync` 经 UAC 启动；必须是唯一参数，在 Avalonia 初始化之前处理，不显示窗口，退出码见 `Runtime.FirewallHelper`）。
- **线程**：`EngineHost`/`Engine` 事件在后台线程触发，**不要**在事件里直接改 ObservableCollection 或属性；只在 `MainViewModel.Tick`（UI 定时器，约 30 Hz，其中 2 Hz 刷新列表/状态）里读版本计数并应用。适配器事件（如 `VmtOutput.TrackersChanged`）在非 UI 线程触发时，必须用 `Dispatcher.UIThread.Post` 合并后再改 VM。
- **所有权**：`App` 创建 `new EngineHost(new RuntimeServices(startDriver: true), ownsServices: true)`，退出时 `vm.Dispose()`（触发一次自动保存）并 `host.Dispose()`。`MainViewModel(host, dialogs, session)` 内部创建 `RoutingService` 与 `EndpointUiRegistry`；`VmtOutputService` 由 VMT 模块的页面自己创建。
- **可测试性**：对话框、文件选择只经 `IDialogService`；VM 内的“防回写”标志（如 `_loading`）用于下拉/复选框的程序化赋值。
- 本项目没有单元测试项目，界面逻辑靠 `--smoke-test` 与截图模式验证（`Runtime.Tests` 里的 `LocaleFilesTests` 另外检查 App 的 locale key 与"无硬编码汉字"）；因此需要测试的业务规则应放进 `Runtime` 或适配器的纯逻辑类，而不是 VM。
- 用法与界面截图见 [docs/usage.md](../../docs/usage.md)。
