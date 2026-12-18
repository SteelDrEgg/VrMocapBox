# 路线图

当前进度、还没核对的事、还没定的事和以后要做的功能都记在这里。现行的设计见 [design.md](design.md)；本文的事项落地或有了结论后，从这里删掉，把结论写进对应的文档。

## 已有的功能

| 功能 | 说明 |
|---|---|
| 核心 | 类型与帧、按条目路由与合并、冲突检测、两种调度、配置方案 |
| VMC | 原始、追踪器、姿态、面捕（Perfect Sync）的输入和输出；多路合并；透传并替换部分骨骼 |
| VMB 协议 | 追踪器（含速度和设备信息）、姿态、面捕的输入和输出，跨机器转发 |
| SteamVR | 设备输入；虚拟追踪器输出（附带的 VMB 驱动，自动下发房间矩阵）；`steamvr.vrsettings` 无头显选项 |
| 面捕 | iFacialMocap 输入和输出、VMC Perfect Sync 输入和输出、PaperTracker 输入、VRCFT 输入 |
| [Warudo 集成](warudo.md) | Unity 直接导出普通角色或带 Native / VRCFT 配置的角色，Warudo 插件负责输入校准与动画驱动 |
| 界面 | Avalonia 图形界面（中文、英文）、命令行 `vrmocapbox-cli` |

## 待实机核对

这些事已经按资料或推测实现，但还没在真实设备上确认过：

1. **`steamvr.vrsettings` 的键**：无头显用的 `steamvr.requireHmd`、`steamvr.activateMultipleDrivers`，null 头显用的 `steamvr.forcedDriver`、`driver_null.*`，都来自社区资料（见 [Adapters.Vmt/VMT.md](../src/VrMocapBox.Adapters.Vmt/VMT.md)）。
2. **PaperTracker 眉毛**：几次抓包里，眉毛的 6 个参数一直是 0（PaperTracker 的眉毛功能还在 beta），方向和范围没核对。
3. **VRCFT 只有一类模块时**：只有表情模块，或者只有眼追模块，这两种组合没测过。`face`/`eyes` 开关是按源码的行为设计的。
4. **端到端**：VMC 透传到 Warudo、身体和手套合并、两台电脑之间用 VMC 转发，都没有实测记录。

已经实测过的：两台电脑之间用 VMB 协议转发追踪器和面捕；虚拟追踪器在 SteamVR 里的方向。

## 待定问题

1. **虚拟追踪器的部位分配**：现在由用户在 SteamVR 里设置。要不要放进本程序（例如通过 TrackingOverrides）？
2. **跨类型转换节点**：例如用面捕的 `Head` 驱动姿态里的 Head 骨骼。
3. **`Root` 和 `Hips` 来自不同输入**：现在只显示警告。要不要直接禁止？
4. **多个 SteamVR 输入**：现在同时只能运行一个（OpenVR 连接是进程级的）。要不要支持多个（例如按设备类别拆分）？
5. **VMC 追踪器输出全部按 `Tra` 发**：有些接收端只认 `Tra/Pos`。要不要加这个选项？

## 以后的功能

- 实现 VRChat 的 OSCQuery（mDNS + HTTP），扮演 VRChat 完成握手，更稳定地从 VRCFT 取数据，不再依赖 VRCFT 现在的启动行为（见 [Adapters.VrChat/VRCFT.md](../src/VrMocapBox.Adapters.VrChat/VRCFT.md) 第 4 节）
- 追踪器空间对齐校准：把多个来源的追踪器对齐到同一个空间
- 修改 OpenVR 驱动，让虚拟追踪器能接受速度
- 在 [Warudo](warudo.md) 中复用 VRChat 表情菜单，让用户无需逐项搭建蓝图就能换装或切换配饰
  - Unity 导出时将构建后的 `VRCExpressionsMenu` 层级、图标、参数绑定和参数默认值嵌入 `.warudo` 角色文件
  - 优先在 Warudo 的 Asset 面板中自动生成子菜单、开关、按钮、滑动条和双轴、四轴控件，通过 Animator 参数驱动原有 FX 动画
  - 单独验证依赖 Parameter Driver 和参数互斥逻辑的菜单项，后续再评估可选的轮盘界面
