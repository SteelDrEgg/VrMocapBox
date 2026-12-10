# 路线图

当前进度、还没核对的事、还没定的事和以后要做的功能都记在这里。现行的设计见 [design.md](design.md)；本文的事项落地或有了结论后，从这里删掉，把结论写进对应的文档。

## 已有的功能

| 功能 | 说明 |
|---|---|
| 核心 | 类型与帧、按条目路由与合并、冲突检测、两种调度、配置方案 |
| VMC | 原始、追踪器、姿态的输入和输出；多路合并；透传并替换部分骨骼 |
| VMB 协议 | 追踪器（含速度和设备信息）、姿态、面捕的输入和输出，跨机器转发 |
| SteamVR | 设备输入；虚拟追踪器输出（附带的 VMB 驱动，自动下发房间矩阵）；`steamvr.vrsettings` 无头显选项 |
| 面捕 | iFacialMocap 输入和输出、PaperTracker 输入、VRCFT 输入 |
| 界面 | Avalonia 图形界面（中文、英文）、命令行 `vrmocapbox-cli` |

## 待实机核对

这些事已经按资料或推测实现，但还没在真实设备上确认过：

1. **`steamvr.vrsettings` 的键**：无头显用的 `steamvr.requireHmd`、`steamvr.activateMultipleDrivers`，null 头显用的 `steamvr.forcedDriver`、`driver_null.*`，都来自社区资料（见 [Adapters.Vmt/VMT.md](../src/VrMocapBox.Adapters.Vmt/VMT.md)）。
2. **iFacialMocap 头部**：眼睛和头部偏航已经核对过；头部的俯仰、翻滚和位置还没有。
3. **PaperTracker 眉毛**：几次抓包里，眉毛的 6 个参数一直是 0（PaperTracker 的眉毛功能还在 beta），方向和范围没核对。
4. **VRCFT 只有一类模块时**：只有表情模块，或者只有眼追模块，这两种组合没测过。`face`/`eyes` 开关是按源码的行为设计的。
5. **端到端**：VMC 透传到 Warudo、身体和手套合并、两台电脑之间转发（VMB 和 VMC）、虚拟追踪器在 SteamVR 里的方向，都没有实测记录。

## 待定问题

1. **VRM 面捕（VMC）输出发哪种名字**：VRM 预设还是 ARKit 名，要先确认 Warudo 通过 VMC 接收面捕时用的是哪一种。
2. **面捕映射表**：UE → ARKit、UE → VRM 预设的具体内容。参照 VRCFT 的实现，并在 NOTICE 中注明出处。
3. **超时以后怎么办**：现在条目超时就不再发送。要不要提供“保持最后一帧”或者备用源？
4. **虚拟追踪器的部位分配**：现在由用户在 SteamVR 里设置。要不要放进本程序（例如通过 TrackingOverrides）？
5. **跨类型转换节点**：例如用面捕的 `Head` 驱动姿态里的 Head 骨骼。
6. **`Root` 和 `Hips` 来自不同输入**：现在只显示警告。要不要直接禁止？
7. **多个 SteamVR 输入**：现在同时只能运行一个（OpenVR 连接是进程级的）。要不要支持多个（例如按设备类别拆分）？
8. **不同输入里的同名设备**：两个输入发同一个序列号时，路由能区分，但界面上名字相同。要不要加前缀？
9. **VMC 追踪器输出全部按 `Tra` 发**：有些接收端只认 `Tra/Pos`。要不要加这个选项？
10. **速度差分**：输入没有速度时，要不要用相邻两帧估算？
11. **Avalonia 12**：现在用的是 11.3。要不要升级？

## 以后的功能

- 面捕输出：VRM 面捕（VMC）、VRChat 原生面捕（`/tracking/face/v1`）
- VRChat OSC
- 备用源
- 多个来源的追踪器对齐到同一个空间（校准）
- 自己写的 OpenVR 驱动（可以接受速度）
- VRCFT 输入：
  - 扮演 VRChat 完成握手（mDNS + OSCQuery），不再依赖 VRCFT 现在的启动行为（见 [Adapters.VrChat/VRCFT.md](../src/VrMocapBox.Adapters.VrChat/VRCFT.md) 第 5 节）
  - 头部（通过 `forceRelevant` 取 `FT/v2/Head*`）
- App 视图模型的单元测试（现在只有冒烟测试）
