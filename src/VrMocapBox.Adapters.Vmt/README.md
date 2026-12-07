# VrMocapBox.Adapters.Vmt

“SteamVR 输出”（Kind `vmt`，仅输出）：把追踪器类型的条目（按序列号）变成 SteamVR 里的虚拟追踪器，经随程序附带的 **VMB 驱动**（VMT 的分支，`third_party/vmb-driver`）用 OSC 控制。同时包含驱动本身的安装、运行时反馈服务、房间矩阵下发，以及 `steamvr.vrsettings`（无头显运行）编辑器。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| `VmtOutput`：虚拟追踪器行（编号、类型、设备、发送开关）及其 OSC 发送 | 读取 SteamVR 设备（源）——`Adapters.SteamVR` |
| `VmtHub`：所有 VMT 输出之间的编号分配、驱动会话与“已注册编号”记录 | 路由本身——`Core.RoutingTable`；把路由和行对账的**调用入口**在 `Runtime`（`EngineHost.SyncRoutes`） |
| `VmbDriverService`：监听驱动反馈、保持房间矩阵最新、汇总驱动状态（`VmbDriverRuntimeStatus`） | 界面控件与绑定——`App`（这里只放纯展示逻辑 `VmtUiLogic`/`VmbDriverUiLogic`） |
| `VmbDriverInstaller` + `VrPathReg`：安装/注销驱动（`vrpathreg`） | “把设备分配到某行”的路由+行组合操作——`Runtime.VmtOutputService` |
| `SteamVrSettingsEditor`：无头显相关的 `steamvr.vrsettings` 键级修改与还原 | OpenVR 连接——复用 `Adapters.SteamVR` |
| `OpenVrRoomMatrixProvider`（`RoomMatrix.cs`）：从 OpenVR 读房间矩阵 | |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Osc`、`Adapters.SteamVR`（复用 `IOpenVrRuntime`/`OpenVrRuntime` 读房间矩阵）。
- 附带资源：`third_party/vmb-driver/**` 复制到输出目录 `driver\vmb\`（不进单文件包）。
- **禁止**引用 `Runtime`、`App`、`Cli`。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 虚拟追踪器行的行为：对账、增删、超时 `enable=0`、状态 | `VmtOutput.cs`（`SyncRoutedPaths`、`SyncAll`、`Send`、`SetSending`、`AssignPathToRow`、`TrySetType`/`TrySetIndex`） |
| 行快照/状态枚举（供 UI） | `VmtTrackerInfo.cs`（`VmtTrackerInfo`、`VmtRowState`：Draft/Sending/NoData/Disconnected/Unassigned） |
| 编号占用、设备类型表、会话变化/已注册编号、孤儿接管 | `VmtHub.cs`（`VmtHub`、`VmtDeviceTypes`、`IVmtRowHost`） |
| 驱动状态、心跳超时、房间矩阵何时发、反馈端口 | `VmbDriverService.cs`（`VmbDriverServiceOptions`、`VmbDriverRuntimeStatus`） |
| 驱动端口、驱动名、序列号前缀、附带目录 | `VmbDriverConstants.cs`（接收 39580，反馈 39581，序列号 `VMB_0..57`，`TrackingSystemName`=`VrMocapBox`） |
| 驱动安装/卸载/需要更新的判断 | `VmbDriverInstaller.cs`、`VrPathReg.cs` |
| 房间矩阵来源（OpenVR 重试、退出事件） | `RoomMatrix.cs` |
| `steamvr.vrsettings` 的键与还原策略 | `SteamVrSettingsEditor.cs` |
| 界面文案（已本地化）/按钮可用性/重启提示（纯逻辑） | `VmtUiLogic.cs`、`VmbDriverUiLogic.cs`；文字在 `Locales/*.json`（`vmt.*`），经 `L.cs` 读取 |
| 设置项（界面字段）与 `deviceType` 选项 | `VmtAdapterFactory.cs`（`SettingsFields`）；设置的实际解析在 `VmtOutput` 构造函数 |
| 注册、路由观察者 | `VmtAdapterFactory.cs`：`VmtAdapters.Register`、`VmtRouteObserver` |

## 对外接口 / 约定

- **注册**：`VmtAdapters.Register(registry, driverProvider)` 注册工厂 `VmtAdapterFactory` **并**注册 `VmtRouteObserver`（`IRouteObserver`，调用 `VmtOutput.SyncAll(engine)`）。`driverProvider` 在每次创建输出时调用，把 `VmbDriverService` 交给输出（null = 无驱动反馈，仍可发送）。
- **路由 → 行的唯一入口**是 `Runtime` 的 `EngineHost.SyncRoutes()`（在路由表 `Changed` 时调用所有观察者，`Load`/`ReplaceSource`/`ReplaceOutput` 期间挂起、结束时通知一次，否则逐段重放路由会把行变成未分配）；本项目之外没有任何代码直接调用 `SyncAll`。CLI `run` 也走 `EngineHost`，行为与 App 一致（含 `--route-all` 之后新增的路由）。
- **输出设置**：`{ "rateHz":60, "space":"room|raw", "deviceType":1, "timeoutSeconds":1.0, "trackers":[{"index":0,"type":7,"serial":"LHR-XXXX","sending":true}] }`。`deviceType` 是新建行的默认类型；`trackers` 只保存有 `serial` 的行（“未分配”行不保存）；载入时按顺序通过 `VmtHub` 占用编号，冲突/非法编号换成空闲编号并在状态里警告；`VmtOutput` 实现 `IScheduledOutput`（自带收发，由 Engine 按 `rateHz` 调度），`InputType` 是追踪器类型。
- **行模型**：`VmtOutput` 持有有序的行（= 虚拟追踪器）：`Index`（0..57，经 `VmtHub` 在所有 VMT 输出间唯一）、`Type`（用户意图类型）、`Path`（追踪器序列号，null = 未分配）、`Sending`（发送/断开）。行只来自路由：`SyncRoutedPaths(serials)` 幂等对账——新序列号复用类型等于默认类型的未分配行，否则取最小空闲编号建草稿行，再不行取任意未分配行，仍不行记入“跳过”并在状态里警告；消失的序列号 → 行变未分配，若正在发送则发一次 `enable=0`，未注册的草稿行直接删除。编辑 API：`TrySetType`、`TrySetIndex`（仅草稿行：未锁定且未发送）、`SetSending`、`AssignPathToRow(index, serial)`（原在另一行则交换或使其未分配，路由由调用方负责）、`AvailableIndices`；快照 `Trackers` + `TrackersChanged` 事件供 UI。
- **发送**：`/VMT/Room/Unity`（`space=raw` 时 `/VMT/Raw/Unity`）`i:index i:enable f:0 fff:pos ffff:quat(xyzw)`，`enable`=该行类型（已锁定时为已注册类型）；只发 `Sending` 且有设备的行；`OscBundleBuilder` 打包（≤1400 字节）；`State != Ok` 的姿态本帧不发；**速度被忽略**（VMT 驱动不接受速度）。超时按 `frame.TimestampTicks`：发送中的行超过 `timeoutSeconds` 没有 Ok 姿态，发一次 `enable=0`（状态“无数据”，编号保留），再次出现时自动重新启用；断开或路由被删除发一次 `enable=0`；`Stop`/`Dispose` 对所有已启用行发 `enable=0`（`Sending` 意图保留，下次启动继续）。
- **驱动会话与注册**：以驱动上报为准。`/VMT/Out/Alive` 的第三个字符串参数为 `sessionId`（每次驱动进程启动唯一），与上次不同 = 新会话 → `VmtHub.BeginSession(sessionId)`；没有 sessionId 的旧驱动退回“心跳间隔超过 `AliveTimeout`（3 秒）”判断，并提示驱动过旧（`DriverOutdated`）。`/VMT/Out/Registered (string sessionId, int index0, int type0, ...)` 在每次 Alive 后发送，列出本会话已向 SteamVR 注册的全部编号和类型，`VmtHub.SetRegistered` 保存；行 `Locked` = 该编号已注册（设备类型在 SteamVR 启动后首次注册时固定，实际发送的就是已注册类型）。会话变化时 hub 通知各输出（`IVmtRowHost.OnSessionChanged`）：删除未分配行，其余行解锁。已注册但没有输出占用的编号（孤儿）由 hub 交给第一个 VMT 输出作为未分配行（`AdoptOrphan`）。收到第一条 `Registered` 之前注册状态未知，分配不依赖它。
- **`VmbDriverService`**（进程级，由 `Runtime.RuntimeServices` 按需创建并拥有）：监听 `127.0.0.1:39581`（`FeedbackPort`），解析 `/VMT/Out/Alive`、`/Registered`、`/Unavailable`；绑定失败只在状态消息里说明；每秒 `Tick`（`TickInterval`）按 `IRoomMatrixProvider` 读到的矩阵向驱动发 `/VMT/Set/RoomMatrix/Temporary`，没有 SteamVR 房间设置且驱动也没有时发单位矩阵（`RoomMatrixSource`：OpenVr/Identity）。`Hub` 属于该服务，所有 VMT 输出共享。`StatusChanged` 在服务线程触发，`Status` 取快照。
- **`Room/*` 需要房间矩阵**，否则驱动回报 `/VMT/Out/Unavailable`；`Raw/*` 不需要。
- **`SteamVrSettingsEditor(path, isRunning)`**：`FindSteamPath`/`FindSettingsFile`/`IsSteamVrRunning` 静态；`ReadState`、`ApplyNoHmd`、`ApplyNullHmd`、`Restore`。首次修改时把**实际改动的键**的原始值（或“不存在”）记入旁路文件 `steamvr.vrsettings.vrmocapbox.orig.json`（已有记录绝不覆盖，后续只追加新键）并另存整文件快照 `.vrmocapbox.bak`（仅最后手段，`Restore` 不用，成功还原后删除）。`Restore` 为**键级还原**：读取当前文件，写回记录的原值/删除原本不存在的键（变空的 `steamvr`/`driver_null` 节一并删除；原文件不存在且还原后为空则删除文件），原子保存后删除旁路文件，SteamVR 之后对其他键的改动得以保留。SteamVR 运行时修改/还原抛 `InvalidOperationException`（`ReadState` 不受限）。用 `JsonNode` 只改必要键，3 空格缩进，临时文件 + `File.Replace` 原子写入；`driver_null` 默认值仅在缺失时写入也仅在缺失时记录。具体键与待实机确认的事项见 [docs/design.md](../../docs/design.md) 第 16 节。
- **线程**：`VmtOutput.Send` 在输出调度线程；驱动反馈在 `UdpOscReceiver` 线程进入 `VmbDriverService` → `VmtHub` → 各输出（hub 总在自己的锁外回调输出）；`TrackersChanged`/`VmtHub.Changed`/`StatusChanged` 都可能在非 UI 线程触发，UI 需自行合并并切回 UI 线程。`Stop` 在锁外取消订阅并释放反馈接收器。
- 测试：`tests/VrMocapBox.Adapters.Vmt.Tests`（`VmtOutputTests`、`VmtTrackerTests`、`VmbDriver{Service,Session,Installer,UiLogic}Tests`、`OpenVrRoomMatrixProviderTests`、`SteamVrSettingsEditorTests`）；`Runtime.Tests/VmtOutputServiceTests` 测上层组合操作。
- 新增适配器的步骤见 [Core README](../VrMocapBox.Core/README.md#如何添加新的源输出完整步骤)。
