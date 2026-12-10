# 参考

界面、命令行、配置文件和防火墙的完整说明。上手和常见场景见 [usage.md](usage.md)。

## 端点种类

| 名称 | kind | 方向 | 类型 | 收发 |
|---|---|---|---|---|
| SteamVR | `steamvr` | 输入 | 追踪器 | 自带（读取 SteamVR 里的头显、手柄、追踪器） |
| SteamVR 输出 | `vmt` | 输出 | 追踪器 | 自带（本机 VMB 驱动的虚拟追踪器） |
| VMC（原始） | `vmc` | 输入 / 输出 | VMC（原始） | VMC 接收器 / 发射器。原样透传所有 VMC 消息，包括不认识的 |
| VMC 追踪器 | `vmc-tracker` | 输入 / 输出 | 追踪器 | VMC 接收器 / 发射器。`Hmd/Con/Tra Pos` |
| VMC 姿态 | `vmc-pose` | 输入 / 输出 | 姿态 | VMC 接收器 / 发射器。`Root/Pos`、`Bone/Pos` |
| VMC 面捕 | `vmc-face` | 输入 / 输出 | 面捕 | VMC 接收器 / 发射器。Perfect Sync：ARKit 52 个表情名的 `Blend/Val`；输出可选 Unity / 苹果命名风格 |
| VMB 追踪器 / 姿态 / 面捕 | `vmb-tracker` / `vmb-pose` / `vmb-face` | 输入 / 输出 | 追踪器 / 姿态 / 面捕 | VMB 接收器 / 发射器（[协议](vmb-protocol.md)） |
| iFacialMocap | `ifacialmocap` | 输入 / 输出 | 面捕 | 自带（UDP） |
| PaperTracker | `papertracker` | 输入 | 面捕 | 自带（UDP） |
| VRCFT | `vrcft` | 输入 | 面捕 | 自带（UDP） |

默认端口：VMC 接收 39540、发送 39539；VMB 接收和发送都是 39590；PaperTracker 9100；VRCFT 9000；iFacialMocap 49983。

## 图形界面

![主窗口](screenshots/08-en-US.png)

### 标题栏和菜单

- **文件**：新建、打开、保存、另存为。
- **工具**：SteamVR 设置（VMB 驱动的安装和卸载、无头显运行、静态虚拟头显、还原）、Windows 防火墙…
- **选项**：语言、接收器…、发射器…
- 菜单右边是配置名（有未保存的修改时带 `*`）和最近一条状态消息，最右边是**启动 / 停止**。标题栏空白处可以拖动窗口，双击最大化。

### 添加、删除、编辑端点

- **添加**：面板底部的“+”打开添加窗口。左边是分类（面捕 / 动捕 / 其他，按类型自动归类），右边是这一类可以添加的端点。点一个就用默认名称和默认设置创建，并跳到它的参数页。
- **删除**：面板底部的垃圾桶删除选中的端点。删除前会确认，并提示会丢弃几条路由。
- **编辑**：在参数页修改。名称在最前面，其余设置按分节排列。改完点“应用”才生效（程序会用同一个 id 重建端点，路由和接收器、发射器的选择都保留）。切换到别的端点或切换语言时，没应用的修改会被丢弃。

![参数页](screenshots/04-settings.png)

### 接收器和发射器

VMC、VMB 端点的参数页里有一个下拉列表（输入是“接收器”，输出是“发射器”）：

- 列出同一协议的接收器或发射器，外加两项：**新建…**创建一个并选中（接收器自动选一个没被占用的端口；发射器默认 `127.0.0.1` + 协议默认端口 + 60 Hz），**管理…**打开对应的窗口。
- 选择**立即生效**，不需要点“应用”。没有选择接收器的输入收不到数据，没有选择发射器的输出不会发出数据。

**接收器窗口**和**发射器窗口**从“选项”菜单或下拉列表的“管理…”打开：

![接收器窗口](screenshots/05b-receivers-window.png)

- 列表显示别名、协议、端口（发射器显示目标和频率）、状态和使用者数。没人使用的标为“未使用”，不会被自动删除。
- 可以新增、删除、修改设置和别名。**正在使用的不能删除**，窗口里会列出使用者，点击跳到那个端点。同一个端口只能有一个接收器。
- 接收器详情：是否绑定成功、每秒包数、未识别的消息数和**未识别的地址**（所有挂上的输入都不认识的 OSC 地址，最多列 32 个，可用来排查“对方在发数据，但某些数据没出现”）、防火墙提示。
- 发射器详情：每秒帧数、错误数、**条目冲突**（两个挂在同一个发射器上的输出，在同一拍发了同一条消息，例如都发了 `Head` 骨骼）。

![发射器窗口](screenshots/05c-transmitters-window.png)

### 路由

- **输入的转发页**：条目树（姿态按身体部位分组，追踪器按设备，面捕按区域，VMC 原始按地址），每个条目显示约 30 Hz 刷新的当前值。右边每个**类型相同**的输出占一列，勾选就是路由；输出不接收的条目（例如 VMC 面捕的 `Head`）那一格不能勾。分组的勾选框是“全选”，只选中当时已有的条目（以后新出现的要再选一次）；半选表示部分已路由。
- **冲突对话框**：整组路由遇到已被别的输入占用的条目时弹出。树里高亮被占用的条目，可以“全部替换”“全部跳过”，或者逐项勾选后“应用勾选”。

![冲突对话框](screenshots/06-conflict-dialog.png)

- **输出的转发页**：已路由的条目和每个条目当前的来源。可以用下拉框换来源（只列类型相同、有这个条目的输入），或者点 ✕ 删除。姿态输出上 `Root` 和 `Hips` 来源不同时，顶部显示警告。

### SteamVR 输出的虚拟追踪器

SteamVR 输出的转发页是一张虚拟追踪器表，每行一个虚拟追踪器：`[设备] → [类型] [编号] [状态] [发送 / 断开]`。

- **设备**：下拉框列出“未分配”和所有追踪器输入的设备（显示为“显示名 (输入名)”）。选一个设备，就把它从那个输入路由到这个输出，并放进这一行；如果这个设备原来在另一行，两行交换。选“未分配”会删除这个设备的路由。也可以在输入一侧勾选设备，每个新设备会自动得到一行。
- **新的一行**：优先复用“未分配”、并且已注册类型等于默认设备类型的行（也就是复用 SteamVR 里已有的追踪器）；否则新建草稿行，编号取所有 SteamVR 输出和驱动已注册编号之外最小的那个。
- **状态**：
  - 草稿：还没在 SteamVR 里注册，也没有发送。类型和编号可以改（编号只列空闲的）。
  - 发送中：数据正在发送。
  - 无数据：点过“发送”，但超过超时时间没有收到数据。SteamVR 里显示为断开，编号保留。
  - 已断开：在 SteamVR 里注册过，现在没有发送。
  - 未分配：没有设备，但追踪器仍然存在于 SteamVR 里，可以给新设备复用。
- **发送 / 断开**：点“发送”后这一行开始发送（第一次发送会在 SteamVR 里注册这个追踪器）；点“断开”会让 SteamVR 里的追踪器断开。路由被删除时，这一行变成“未分配”；还没注册的草稿行直接消失。
- **锁定**：驱动会报告这次 SteamVR 会话里已注册的编号和类型。已注册的行显示 🔒，类型和编号只读，要重启 SteamVR 才能改（SteamVR 在一次会话里只为每个编号注册一次类型）。
- **SteamVR 重启后**：所有“未分配”行消失，所有行解锁；正在发送的行在下一帧按自己的类型重新注册，其余回到草稿。

表里的行保存在输出设置的 `trackers` 里（只保存有设备的行）。`sending` 为 `true` 的行在程序启动后自动继续发送；命令行只发送配置里 `"sending": true` 的行。

![SteamVR 设置](screenshots/07-steamvr-settings.png)

### 防火墙

接收器在 `0.0.0.0` 上监听 UDP 时，另一台电脑发来的数据要经过 Windows 防火墙；本机发来的不受影响。

- 没勾“只监听本机”的接收器，详情里会在后台检查它的端口。被拦截时显示提示：防火墙未放行、当前网络类型（专用 / 公用）、本程序是否已放行（是 / 否 / 仅专用网络）。
- **放行**（当前是专用网络时）：先说明会改什么并确认，然后 Windows 弹出 UAC。同意后添加入站规则 **VrMocapBox (UDP-In)**：只允许本程序（当前 exe 的完整路径）、UDP、所有本地端口、**仅专用网络**。如果以前在 Windows 弹窗里点了“取消”、留下了阻止本程序的规则，这些规则不再作用于专用网络（公用网络上仍然阻止）。不会放行公用网络，也不改其他程序的规则。
- 当前是**公用网络**时，一键放行不起作用，提示里会多一行“请手动编辑防火墙规则”，按钮变成“打开防火墙设置”。“阻止所有传入连接”和组策略管理的防火墙也只能手动处理。
- **工具 → Windows 防火墙…**可以随时检查，需要时同样可以一键放行。
- 已经手动按端口放行的规则（例如“允许 UDP 39540”）也算数。装了第三方安全软件时请在里面放行。程序换了位置（exe 路径变了）要重新放行。
- 用命令行接收时，需要手动为 `vrmocapbox-cli.exe` 或对应的端口添加入站规则。

### 语言

**选项 → 语言**。内置 `zh-CN` 和 `en-US`。在 exe 旁边建一个 `locales/` 文件夹，放入 `<语言>.json`（格式和源码里的 `Locales/*.json` 相同，必须有 `_language` 键），就能修改翻译或新增语言；缺失的 key 依次回退到 en-US、zh-CN。命令行用全局选项 `--lang`。

### 文件位置

| 文件 | 说明 |
|---|---|
| `%APPDATA%\VrMocapBox\last.json` | 当前配置。启动时自动载入并启动，每次修改约 1.5 秒后自动保存 |
| `%APPDATA%\VrMocapBox\settings.json` | 界面偏好（语言、分隔条位置） |
| `%LOCALAPPDATA%\VrMocapBox\driver` | 安装后的 VMB 驱动 |

### 测试用的启动参数

- `VrMocapBox.exe --smoke-test`：构建主窗口并走一遍主要流程，退出码 0 且输出 `SMOKE OK` 表示正常。不读写 `last.json` 和偏好设置，防火墙用假实现。
- `VrMocapBox.exe --screenshots <目录>`：用内存里的示例数据渲染文档截图（PNG），不读写 `last.json`，不使用网络。

## 命令行

```
vrmocapbox-cli run <profile.json> [--route-all] [--duration <秒>]
vrmocapbox-cli example <passthrough|merge|steamvr-to-vmc|vmc-to-vmt|vmb-bridge|all> [输出文件或目录]
vrmocapbox-cli vrsettings <status|no-hmd|null-hmd|restore>
vrmocapbox-cli driver <status|install|uninstall|roommatrix>
```

全局选项 `--lang <zh-CN|en-US>` 可以放在任意位置；不给时，中文系统用 `zh-CN`，其他用 `en-US`。

- **`run`**：读取配置并启动，每秒打印状态表（接收器、输入、发射器、输出四段）。Ctrl+C 停止；`--duration` 到时自动退出。
- **`--route-all`**：把每个输入已有的每个条目，自动路由到所有同类型、这个条目还没有路由的输出，并且持续监听新出现的条目（例如新开的追踪器、VMC 的表情消息）。配置里没写路由时需要它。需要替换部分数据时，不要用它，把路由写进配置。
- **`example`**：写出示例配置，默认写到当前目录的 `<名字>.json`。`example all samples` 一次写出全部。
- **`vrsettings`**：修改 `steamvr.vrsettings`。`status` 随时可用；其他子命令在 SteamVR 运行时拒绝执行，修改前自动备份。
- **`driver`**：管理附带的 VMB 驱动。`status` 显示安装状态和已注册的驱动目录；`install` 把驱动复制到 `%LOCALAPPDATA%\VrMocapBox\driver` 并向 SteamVR 注册；`uninstall` 注销并删除；`roommatrix` 显示从 OpenVR 读到的房间矩阵（需要 SteamVR 正在运行）。安装、卸载后要重启 SteamVR。

## 示例配置（`samples/`）

| 文件 | 说明 |
|---|---|
| `passthrough.json` | VMC（原始）39540 → VMC `127.0.0.1:39539`，预先路由了 `Root` 和全部 55 根人形骨骼；表情等其他消息要 `--route-all` 才一起转发 |
| `merge.json` | 身体 VMC 姿态（39540）+ 手套 VMC 姿态（39541）→ 一个 VMC 姿态输出，手指来自手套，其余来自身体 |
| `steamvr-to-vmc.json` | 机器 1：SteamVR → VMC 追踪器输出，目标是占位地址 `192.168.1.2:39540`。走 VMC，没有速度和显示名 |
| `vmc-to-vmt.json` | 机器 2：VMC 追踪器输入（39540）→ SteamVR 输出 |
| `vmb-bridge.json` | SteamVR → VMB 追踪器输出，目标 `192.168.1.2:39590`，90 Hz |

追踪器的示例没有写路由（事先不知道设备序列号），命令行请加 `--route-all`，图形界面里在输入的转发页全选。

## 配置文件

```json
{
  "receivers": [
    { "id": "vmc-rx-1", "protocol": "vmc", "alias": "VMC :39540", "port": 39540, "loopbackOnly": false }
  ],
  "transmitters": [
    { "id": "vmc-tx-1", "protocol": "vmc", "alias": "Warudo", "host": "127.0.0.1", "port": 39539, "rateHz": 60 }
  ],
  "sources": [
    { "id": "vmc-pose-in-1", "kind": "vmc-pose", "name": "身体", "settings": {}, "transceiver": "vmc-rx-1" },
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

- id 在所有节点之间唯一。端点的 id 是 `<kind>-in-N` / `<kind>-out-N`，接收器和发射器是 `<协议>-rx-N` / `<协议>-tx-N`。
- `transceiver` 只出现在 VMC、VMB 端点上，指向一个接收器（输入）或发射器（输出）。
- 条目名：姿态是 `Root` 和 Unity `HumanBodyBones` 的骨骼名；面捕是 Unified Expressions 名、`EyeLeftX` 等眼部条目和 `Head`；追踪器是设备序列号；VMC（原始）是 `地址|第一个字符串参数`（没有字符串参数时只有地址）。
- `entryTimeoutSeconds`：条目超时，默认 1 秒，范围 0.05–3600。

各种端点的 `settings`：

| kind | settings |
|---|---|
| VMC、VMB 的所有端点 | `{}` |
| `steamvr` | `{ "rateHz": 60, "excludeVirtual": true, "includeTrackingReferences": false, "retryIntervalSeconds": 3 }` |
| `vmt` | `{ "rateHz": 60, "space": "room", "deviceType": 1, "timeoutSeconds": 1, "trackers": [ { "index": 0, "type": 7, "serial": "LHR-1234", "sending": true } ] }` |
| `ifacialmocap` 输入 | `{ "phoneAddress": "192.168.1.7", "port": 49983 }` |
| `ifacialmocap` 输出 | `{ "address": "127.0.0.1", "port": 49983, "rateHz": 60 }` |
| `papertracker` | `{ "port": 9100 }` |
| `vrcft` | `{ "port": 9000, "face": true, "eyes": true }` |

每个字段的含义和取值范围见对应项目的 README。
