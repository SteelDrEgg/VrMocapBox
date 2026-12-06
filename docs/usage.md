# 使用说明

VrMocapBox 把动作数据（VMC 协议、SteamVR 设备）从**源**合并/转发到**输出**，按通道路由。提供两个入口：命令行 `vrmocapbox-cli` 和图形界面 `VrMocapBox`（Avalonia）。

## 构建与运行

```
export PATH="$HOME/.dotnet:$PATH"        # 或在 PowerShell 中设置 PATH / DOTNET_ROOT
dotnet build VrMocapBox.slnx
dotnet run --project src/VrMocapBox.App                      # 图形界面
dotnet run --project src/VrMocapBox.Cli -- run samples/passthrough.json --route-all
```

## 命令行

```
vrmocapbox-cli run <profile.json> [--route-all] [--duration <秒>]
vrmocapbox-cli example <passthrough|merge|steamvr-to-vmc|vmc-to-vmt|all> [输出文件或目录]
vrmocapbox-cli vrsettings <status|no-hmd|null-hmd|restore>
vrmocapbox-cli driver <status|install|uninstall|roommatrix>
```

全局选项 `--lang <代码>`（`zh-CN` 或 `en-US`，可放在命令行任意位置）设置输出语言；不给时中文系统用 `zh-CN`，其他用 `en-US`。

- `run`：读取配置方案，启动引擎，每秒打印状态表（源：类型/名称/状态/pps/消息；输出：状态/fps/通道数）。Ctrl+C 正常停止；`--duration` 到时自动退出。
- `--route-all`：运行时把每个源声明的每个通道，自动路由到所有接受该类型、且该通道尚无路由的输出。适合 `Device/<序列号>` 这类事先不知道名字的通道。
- `example`：写出示例配置（默认写到当前目录 `<kind>.json`）。`example all samples` 一次写出全部。
- `vrsettings`：编辑 `steamvr.vrsettings`（`status` 随时可用；其他子命令在 SteamVR 运行时拒绝执行；修改前自动备份）。
- `driver`：管理随程序附带的 SteamVR 驱动 `vmb`（VMT 的分支，SteamVR 输出需要它）。`status` 显示安装状态和已注册的驱动目录；`install` 把驱动复制到 `%LOCALAPPDATA%\VrMocapBox\driver` 并通过 vrpathreg 向 SteamVR 注册；`uninstall` 注销并删除；`roommatrix` 显示从 OpenVR 读取到的房间矩阵（需要 SteamVR 正在运行）。安装/卸载后需重启 SteamVR。

## 图形界面

主窗口从上到下分三部分：

- **标题栏**（自定义，保留系统的最小化/最大化/关闭按钮）：左侧是菜单 **文件**（新建/打开/保存/另存为）、**工具**（SteamVR 设置：状态、No-HMD、Null HMD、还原；SteamVR 运行时禁用并说明原因；修改前确认。Windows 防火墙…：见下方"防火墙"）、**选项**（语言：列出所有可用语言，选中立即切换并记住）；随后是配置名（有未保存修改时带 `*`）和最近一条状态消息（悬停看全文）；右侧是**启动/停止**按钮。空白处可以拖动窗口，双击最大化。
- **详情区**（上方）：显示下方选中的端点。左侧是该端点类型的页签（默认为 **状态 / 参数 / 转发**，个别类型会不同，例如 SteamVR 输出的"转发"页是虚拟追踪器表），右侧是当前页的 outline（分节目录，点击跳转；没有分节时不显示）。详情区没有标题——当前编辑的是哪个端点，看下方高亮的卡片。切换端点时会停留在同名页签。
- **两个卡片面板**（下方，左**输入源**、右**输出**；上下、左右各有可拖动的分隔条，位置会记住）：每张卡片有状态灯、名称、类型徽标、速率（pps / fps），第二行是地址/目标、输出数或频率、通道数，出错时显示错误信息。两个面板共用一个选中状态，选中的卡片高亮。

操作：

- **添加**：面板底部的"+"弹出该面板可添加的类型菜单（见 `10-add-menu.png`）。选中后用默认名称（重名自动加 " 2"、" 3"…）和默认设置（源的监听端口自动避开已占用的）创建端点，并跳到它的"参数"页。
- **删除**：面板底部的垃圾桶按钮删除选中的端点，删除前确认（会提示将丢弃的路由数）。
- **编辑**：在"参数"页直接改。字段按分节排列，名称在最前；有修改时"应用"/"还原"按钮可用，点"应用"才生效（会以相同 id 重建端点，原有路由保留；先校验，如 VMC 源的端口与其他源冲突、或被其他程序占用时给出明确错误）。切换到别的端点或切换语言会丢弃尚未应用的修改。双击卡片等于选中并打开"参数"页。
- **状态页**：运行状态、消息、速率、通道数、监听地址/目标等。
- **源的"转发"页**：按 `ChannelGrouping` 分组的通道树，每个通道有约 30 Hz 刷新的实时值（位姿数值/表情条形图），右边每个输出一列复选框，勾选即路由（分组节点可整组勾选，半选表示部分已路由）。整组路由出现冲突时弹出冲突对话框：树中高亮已被其他源占用的通道，可「全部替换」「全部跳过」，或逐项勾选后「应用勾选」。
- **输出的"转发"页**：已路由通道的树和每个通道当前的来源，可用下拉框更换来源，或点 ✕ 移除。Root 与 Body/Hips 来源不同时顶部显示警告。
- **VMC 源的"未识别地址"页**（排在"转发"之后）：列出这个源收到、但程序不认识的 OSC 地址（最多 32 个不同地址），以及无法识别的消息总条数。这些消息不会生成通道，也不会被转发，用来排查"对方在发数据但某些数据没出现"。
- **SteamVR 输出的"转发"页**：虚拟追踪器表。每行一个虚拟追踪器：设备（来自路由的 `Device/<序列号>` 通道）、兼容类型、编号、状态（发送中/已断开/草稿/未分配…）和"发送/断开"按钮；驱动未安装或未运行时页面顶部有提示。
- **防火墙**（仅 Windows）：VMC 源在 `0.0.0.0` 上监听 UDP，另一台电脑发来的数据要经过 Windows 防火墙；本机发来的数据不受影响。程序启动时（以及源的端口变化后）会在后台只读检查防火墙，如果有面向网络的源（未勾选"仅本机"）而其他电脑的数据会被拦截，标题栏下方出现琥珀色提示条：
  - 「允许通过防火墙…」：先显示将修改什么并确认，然后 Windows 弹出"用户账户控制"（UAC）。同意后添加入站规则 **VrMocapBox (UDP-In)**：只允许本程序（当前 exe 的完整路径）、UDP、所有本地端口、**仅专用网络**；如果以前在 Windows 弹窗里点了"取消"留下了阻止本程序的规则，这些规则不再作用于专用网络（在公用网络上仍然阻止）。不会放行公用网络，也不会改动其他程序的规则。完成后提示条消失，状态栏显示结果。
  - 当前网络被 Windows 识别为**公用网络**时，规则不起作用：提示条改为说明这一点，并提供「打开网络设置」，在那里把该网络改为"专用"。
  - 「不再提示」：以后启动也不再显示提示条（记在 `settings.json`）。随时可以用 工具 → Windows 防火墙… 检查：显示是否放行、当前网络类型、程序路径，需要时同样可以一键修复。
  - 已经手动按端口放行（例如"允许 UDP 39540"）的规则也算数，只要它覆盖了源的端口。"阻止所有传入连接"、组策略管理的防火墙、以及针对所有程序的阻止规则无法自动修复，提示里会说明；装有第三方防火墙/安全软件时请在其中放行 VrMocapBox。程序换了位置（exe 路径变了）需要重新允许。
- **语言**：选项 → 语言。内置 `zh-CN`、`en-US`；在 exe 旁创建 `locales/` 文件夹并放入 `<语言>.json`（格式同源码里的 `Locales/*.json`，必须有 `_language` 键）即可修正翻译或新增语言，缺失的 key 回退到 en-US、zh-CN。命令行用全局选项 `--lang`（见上）。
- 程序启动时自动载入 `%APPDATA%\VrMocapBox\last.json`（若存在）并启动引擎；每次修改约 1.5 秒后自动保存到该文件。界面偏好（语言、分隔条位置、防火墙提示的"不再提示"）保存在 `%APPDATA%\VrMocapBox\settings.json`。
- 冒烟测试：`VrMocapBox.exe --smoke-test` 构建主窗口并走一遍主要流程（防火墙提示条与一键修复、选择、路由、参数页应用、添加/删除、语言切换），退出码 0 且输出 `SMOKE OK` 表示正常（不会读写 last.json 和偏好设置，防火墙用假实现，不读也不改真实防火墙）。
- 截图：`VrMocapBox.exe --screenshots <目录>` 用 Avalonia.Headless + Skia 渲染，加载内存中的假数据（身体骨骼、52 个 ARKit 表情、4 个 SteamVR 设备；2 个 VMC 输出、1 个 SteamVR 输出）并写出下列 PNG，不读写 last.json，也不使用网络输入。

### 界面截图

源的"转发"页（Body → 左臂 → 手指展开，右侧为各输出的路由复选框）：

![源转发页](screenshots/01-source-routing.png)

表情通道（条形图 + 数值）：

![表情通道](screenshots/01b-source-face.png)

输出的"转发"页（Root 与 Body/Hips 来自不同源时的警告横幅）：

![输出转发页与警告](screenshots/02-output-routing-warning.png)

SteamVR 输出（虚拟追踪器表）：

![SteamVR 输出](screenshots/03-output-vmt.png)

VMC 输出的"参数"页（分节字段，应用/还原）：

![参数页](screenshots/04-settings.png)

VMC 源的"状态"页：

![状态页](screenshots/05-status.png)

冲突对话框：

![冲突对话框](screenshots/06-conflict-dialog.png)

SteamVR 设置（含 VMB 驱动状态）：

![SteamVR 设置](screenshots/07-steamvr-settings.png)

英文界面：

![英文界面](screenshots/08-en-US.png)

深色主题（跟随系统明暗）：

![深色主题](screenshots/09-dark.png)

"+"添加菜单：

![添加菜单](screenshots/10-add-menu.png)

## 示例配置（`samples/`）

| 文件 | 说明 |
|---|---|
| `passthrough.json` | VMC 39540 → VMC 127.0.0.1:39539，Root 和全部 55 个 HumanBones 都路由 |
| `merge.json` | 身体 VMC(39540) + 手套 VMC(39541) → 一个 VMC 输出；手指骨骼来自手套，其余来自身体 |
| `steamvr-to-vmc.json` | 机器 1：SteamVR 源 → VMC 输出到占位地址 `192.168.1.2:39540`（请改成机器 2 的 IP） |
| `vmc-to-vmt.json` | 机器 2：VMC 源(`vmc`, 39540) → SteamVR 输出（本机 VMB 驱动，room） |

后两个配置没有路由（`Device/*` 需要序列号），命令行请加 `--route-all`；图形界面中选中源后勾选「Devices」分组即可。

## 两台机器的设置（机器 1 有头显，机器 2 没有）

**机器 1（有头显和追踪器，运行 SteamVR）**

1. 修改 `steamvr-to-vmc.json` 中输出的 `host` 为机器 2 的 IP。
2. `vrmocapbox-cli run samples/steamvr-to-vmc.json --route-all`（或在图形界面载入后勾选 Devices）。SteamVR 源读取所有设备位姿，经 VMC 的 `/VMC/Ext/Hmd|Con|Tra/Pos` 发送，并带 `/VMB/Tra/Vel` 速度扩展。

**机器 2（运行 SteamVR + VMB 驱动，使用机器 1 的数据）**

机器 2 使用普通的 VMC 源（Kind `vmc`，图形界面添加源时选择“VMC 接收 (源)”）接收机器 1 的数据：它会收到 `Device/*` 以及机器 1 发来的其他内容，显示名（如 `VRLINKHMDQUEST3`）和设备类别由 `/VMB/Dev/Info` 带过来。只有被路由的设备才会到达 SteamVR 输出。

1. 安装随程序附带的 VMB 驱动：图形界面 工具 → SteamVR 设置 →「VMB 驱动」→ 安装（或运行 `vrmocapbox-cli driver install`），然后重启 SteamVR。不需要另外安装 VMT，也不需要在 VMT Manager 中校准：房间矩阵由程序自动从 SteamVR 读取并发送给驱动；没有头显或未设置房间时使用恒等矩阵（相当于 Raw）。设置对话框会显示驱动是否在运行、房间矩阵来源，以及是否需要重启 SteamVR。
2. 若机器 2 没有头显：关闭 SteamVR，运行 `vrmocapbox-cli vrsettings no-hmd`（或 `null-hmd`），或使用图形界面的 工具 → SteamVR 设置。修改前自动备份，可用 `restore` 还原。
3. 启动 SteamVR，然后 `vrmocapbox-cli run samples/vmc-to-vmt.json --route-all`。路由到 SteamVR 输出的每个 `Device/*` 通道对应一个虚拟追踪器（一行）；追踪器不会因为“有数据”而自动出现，只来自路由。命令行下只有配置里保存为 `"sending": true` 的行才会发送，新建的行需要在图形界面里点「发送」后保存配置。
4. 在 SteamVR 中为这些虚拟追踪器分配身体部位。注意 VMT 不接受速度输入。

**虚拟追踪器列表**（选中 SteamVR 输出后；它取代了通用的“已路由的通道”列表）每行是一个虚拟追踪器：`[设备] → [类型] [编号] [状态] [发送/断开]`。

- 设备：下拉框列出「未分配」和所有源的 `Device/*` 通道（显示为“显示名 (源名)”）。选择一个设备会把该通道从所选源路由到本输出并放进这一行；该设备原来在本输出的另一行时，那一行会与这一行交换（原本没有设备则变为「未分配」）。选「未分配」会删除该通道的路由。也可以直接在源一侧勾选 Devices 通道，每个新通道会自动得到一行。
- 新增路由时：优先复用本输出里「未分配」且已注册类型等于「默认设备类型」的行（复用 SteamVR 里已有的追踪器）；否则新建草稿行，编号取所有 SteamVR 输出和驱动已注册编号之外的最小编号，类型为默认设备类型；编号用完时才会占用任意「未分配」行。
- 状态：
  - 草稿：还没有在 SteamVR 中注册，也没有发送。类型下拉框和编号下拉框可改（编号下拉框只列出空闲编号）。
  - 发送中：数据正在发送。
  - 无数据：已点「发送」，但超过超时时间没有收到数据；驱动会收到 enable=0，SteamVR 里显示为断开，编号保留。
  - 已断开：已在 SteamVR 中注册，当前未发送（点「发送」恢复）。
  - 未分配：没有设备，但追踪器仍存在于 SteamVR 中，可被新设备复用。
- 「发送」「断开」：点「发送」后该行开始发送（第一次发送会在 SteamVR 中注册该追踪器）；点「断开」发送一次 enable=0。「未分配」行无法发送。路由被删除时，该行变为「未分配」（若正在发送，会先发送一次 enable=0）；尚未注册的草稿行则直接消失。
- 锁定：驱动会报告当前 SteamVR 会话中已注册的编号和类型（`/VMT/Out/Registered`）。已注册的行显示 🔒，类型和编号变为只读文字，只有重启 SteamVR 才能修改（SteamVR 对每个编号只在一次会话内注册一次类型）。若已注册类型与该行想要的类型不同（例如 VMB 重启后配置里的类型与上次不同），按已注册类型发送，并在状态下用琥珀色提示「需重启 SteamVR 才能改为 …」。
- SteamVR 重启后（驱动会话变化）：所有「未分配」行消失，所有行解锁；正在发送的行会在下一帧按自己的类型重新注册，其余行回到草稿，可重新修改类型和编号。如果 VMB 在 SteamVR 会话中途重启，驱动已注册但配置里没有的编号会作为「未分配」行出现在第一个 SteamVR 输出中，以便复用，不会被重复分配。
- 旧版驱动（Alive 消息不带会话 ID）：无法得知注册状态，所有行都不会锁定，重启检测退回心跳间隔判断；界面提示“驱动版本过旧，请在 SteamVR 设置中更新驱动”。

行保存在输出设置的 `trackers` 中（只保存有设备的行；「未分配」行不保存）：

```json
{ "rateHz": 60, "space": "room", "deviceType": 1, "timeoutSeconds": 1,
  "trackers": [ { "index": 0, "type": 7, "path": "Device/LHR-1234", "sending": true } ] }
```

`sending` 为 `true` 的行在 VMB 启动后自动继续发送。载入时若编号被另一行占用，后面的行会换成新的草稿编号并在状态中提示；保存的行如果其设备已不再路由到此输出，会变为「未分配」（未注册则消失）。设置格式在此版本中有不兼容变更，旧的 `assignments` 被忽略。
5. 防火墙：机器 2 必须允许接收 UDP 39540。在机器 2 上用图形界面打开 `vmc-to-vmt.json` 时，如果防火墙会拦截，标题栏下方会出现提示条，点「允许通过防火墙…」并在 UAC 中同意即可（只放行 VrMocapBox 自己、仅专用网络）；也可以随时用 工具 → Windows 防火墙… 检查。两台机器所在的网络在 Windows 里必须是"专用网络"。用命令行 `vrmocapbox-cli` 接收时，需要手动为 `vrmocapbox-cli.exe`（或 UDP 39540）添加入站规则。

## 编译二进制

在仓库根目录运行 `.\build.ps1`，会先跑测试，再把 App（`VrMocapBox.exe`）和 CLI（`vrmocapbox-cli.exe`）发布为自包含单文件，输出到 `artifacts\win-x64\`。目标机器不需要安装 .NET。可选参数：`-FrameworkDependent`（依赖本机 .NET 10 运行时，体积小）、`-SkipTests`、`-Runtime`、`-Configuration`。

