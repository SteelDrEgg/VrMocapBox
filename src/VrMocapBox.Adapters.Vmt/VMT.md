# VMT 与 VMB 驱动：调查记录

SteamVR 输出依赖的驱动协议，以及无头显运行要改的 `steamvr.vrsettings` 键。来源是 VMT 官方文档和驱动源码（2026-12-05 调研），以及本项目附带的分支驱动（出处见 `third_party/vmb-driver.SOURCE.txt`）。适配器的约定见 [README.md](README.md)。

驱动名 `vmb` 和 VMB 网络协议（[docs/vmb-protocol.md](../../docs/vmb-protocol.md)）是两回事：前者是 SteamVR 驱动，后者是两个 VrMocapBox 之间的 OSC 协议。

## 上游 VMT 和 VMB 驱动

| | 上游 VMT | VMB 驱动（本项目附带的分支） |
|---|---|---|
| 许可证 | MIT | MIT |
| 驱动名 | `vmt` | `vmb` |
| 接收端口 / 回发端口 | 39570 / 39571 | 39580 / 39581（`127.0.0.1`） |
| 追踪器序列号 | `VMT_<n>` | `VMB_0`..`VMB_57` |
| `Prop_TrackingSystemName_String` | `VirtualMotionTracker` | `VrMocapBox` |

SteamVR 输入按两套名称和前缀都做回环过滤。

## 控制消息

- `/VMT/Room/Unity i:index i:enable f:timeoffset fff:pos ffff:rot`
  - `index`：0–57。
  - `enable`：0 关闭，1 追踪器，2/3 左/右手柄，4 基站，5/6 Index 兼容手柄，7 VIVE Tracker 兼容追踪器。
  - 设备类型在 SteamVR 启动后第一次注册时就固定了，同一次会话里改不了。
- `/VMT/Raw/Unity` 参数相同，不经过房间矩阵。
- **`Room/*` 需要房间矩阵**，否则驱动回报 `/VMT/Out/Unavailable`。上游由 VMT Manager 校准；本程序由 `VmbDriverService` 从 OpenVR 读取，通过 `/VMT/Set/RoomMatrix/Temporary` 下发。
- **驱动不接受速度**：驱动源码把速度和角速度都置 0。所以 SteamVR 输出无法上报速度，SteamVR 也不能用速度做外推。

## 驱动的反馈

驱动发到本程序的回发端口：

- `/VMT/Out/Alive`：带版本和 `sessionId`（VMB 驱动新增，每次驱动进程启动都不同）。
- `/VMT/Out/Registered`：本次会话里已经向 SteamVR 注册的编号和类型（VMB 驱动新增）。
- `/VMT/Out/Unavailable`：没有房间矩阵等原因，`Room/*` 不可用。

## `steamvr.vrsettings`

- 位置：`<SteamPath>\config\steamvr.vrsettings`，SteamPath 取自注册表 `HKCU\Software\Valve\Steam\SteamPath`。
- SteamVR 运行时会覆盖这个文件，所以只能在它没有运行时修改。

| 选项 | 写入的键 |
|---|---|
| 无头显运行 | `steamvr.requireHmd = false`、`steamvr.activateMultipleDrivers = true` |
| 静态虚拟头显（null 驱动） | `steamvr.forcedDriver = "null"`、`steamvr.activateMultipleDrivers = true`、`driver_null.enable = true`，以及缺失时写入的 `driver_null` 默认值 |

这些键来自社区资料，**还没实机确认**（见 [roadmap](../../docs/roadmap.md)）。
