# VrMocapBox 设计文档

> 状态：v0.2（2026-12-07）。类型模型改造（见 [type-model-plan.md](type-model-plan.md)）已实施并并入本文；旧的"通道"模型已删除。
> 标注 **【待定】** 的条目仍需讨论或实测验证。

---

## 1. 概述

VrMocapBox（简写 **VMB**，即 Vr Mocap Box）是一个轻量的 Windows 桌面程序，用于连接 VR 生态（SteamVR）与动捕生态（VMC 协议、各品牌面捕/动捕设备、Warudo 等），把多个来源的数据**按类型、按条目整合后转发**到一个或多个输出。

典型场景：

- 身体来自 FBT（VMC），手指来自动捕手套（VMC），合并为一路 VMC 发给 Warudo。
- 机器 1 上的 SteamVR 设备位姿（头显、手柄、追踪器）通过网络发送到机器 2，在机器 2 的 SteamVR 中创建虚拟追踪器。
- 透传一路 VMC，只把其中几根骨骼换成另一个动捕输入的数据。

### 1.1 目标

- 以**输入 → 输出**为核心、按**类型**对接的直观路由模型：类型相同才能连。
- 精确到单个条目的来源选择（例如"手的旋转来自 FBT，手指来自手套"）。
- 冲突可见、可控：已被占用的条目高亮，用户选择替换或不传。
- 轻量：纯 .NET，无游戏引擎依赖，可常驻后台。

### 1.2 非目标

- **不做 IK / humanoid 转换**：不把追踪器位姿解算为骨骼旋转（由下游软件负责）。
- **不做滤波、平滑**：只转发，数据保持原样（坐标系转换除外）。
- **不做跟随位姿的虚拟头显**：机器 2 只提供"无头显运行"和"静态虚拟头显"两个可选项。
- **暂不提供跨语义类型的转换**（例如"面捕转姿态"）。以后需要时加一种转换节点即可，不用改架构。
- 暂不写自定义 OpenVR 驱动（C++），虚拟设备由随程序附带的 VMB 驱动（VMT 分支）提供。

---

## 2. 技术栈

| 部分 | 选择 | 备注 |
|---|---|---|
| 运行时 | .NET 10（LTS），C# | |
| UI | Avalonia（MVVM） | 自定义 `Control` 绘制状态视图 |
| SteamVR 读取 | OpenVR 官方 `openvr_api.cs` + `openvr_api.dll` | 以 `VRApplication_Background` 初始化，不主动启动 SteamVR |
| SteamVR 虚拟设备 | VMB 驱动（VMT 的分支） | 通过 OSC 控制，见第 15 节 |
| OSC | 自研精简编解码器（`VrMocapBox.Osc`） | 便于控制内存分配、bundle 拆分 |
| 配置 | JSON（`System.Text.Json`） | |
| 测试 | xUnit | 编解码、坐标转换、路由、协议必须有单元测试 |

---

## 3. 核心概念

### 3.1 数据流与四种节点

```
接收器(VMC :39540) ──► VMC 姿态输入 ──[姿态]──► VMC 姿态输出 ───┐
                  └──► VMC 追踪器输入 ─[追踪器]─► VMT 输出        │
                                                                  ├──► 发射器(VMC → Warudo:39539, 60Hz)
SteamVR 输入（自带收发）──[追踪器]──► VMB 追踪器输出 ─────────────┘（另一个发射器，VMB 协议）
```

| 节点 | 接收的类型 | 产出的类型 | 由谁提供 |
|---|---|---|---|
| 接收器（`IReceiver`） | 无（数据来自网络） | 协议消息 | 程序（通用，`OscTransport`） |
| 输入（`ISource`） | 协议消息（或自己读 API） | 语义类型，例如"姿态" | 适配器 |
| 输出（`IOutput`） | 语义类型 | 协议消息（或自己写 API） | 适配器 |
| 发射器（`ITransmitter`） | 协议消息 | 无（数据发往网络） | 程序（通用，`OscTransport`） |

### 3.2 原则

| 原则 | 说明 |
|---|---|
| 类型表示语义 | 类型规定数据的含义、条目、单位和坐标约定；存储格式只是实现细节。 |
| 一个节点只对应一种类型 | 每个输入只产出一种类型，每个输出只接收一种类型。 |
| 输入 = 协议 × 类型 | 一个协议里有几类数据，就拆成几个输入或输出：`vmc-pose`、`vmc-tracker`、`vmc`（原始）、`vmb-tracker`、`vmb-pose`、`vmb-face`。界面名称不带"输入/输出"，两者分在两个面板。 |
| 转换放在节点内部 | 协议格式和内部类型之间的转换由各适配器负责，不放在 Core。多个适配器需要同一张映射表时各写各的，不共用代码。 |
| 路由按条目 | 路由表记录"输出 + 条目 ← 输入"，只允许类型相同的输入和输出之间建立。 |
| 路由表是唯一事实来源 | "从输入看"和"从输出看"只是同一张表的两个视图。 |
| 一个条目在一个输出上只有一个输入 | 冲突时由用户明确选择。 |
| 协议层的控制消息不透传 | 例如 VMC 的 `OK`、`T`、`Blend/Apply` 由发射器的 framer 统一生成。 |

### 3.3 收发器只给多类型协议用

接收器和发射器只给 **VMC、VMB 这类一个协议承载多种类型**的协议使用——只有这种协议才会出现"多个输入共用一个端口""多个输出发往同一个目标"。端口、目标地址、频率、"只监听本机"这类网络设置属于接收器和发射器，由程序统一管理，适配器的输入和输出只做转换，不带端口和地址设置。

其余端点**自带收发**：

- 没有网络层：SteamVR 输入（OpenVR 轮询）、VMT 输出（只连本机驱动）；
- 以后的单一类型网络协议（PaperTracker、VRCFT、iFacialMocap 等）：端口、手机地址等放在它自己的设置里，详情页不显示收发器选择。

它们的输出实现 `IScheduledOutput`（自带 `RateHz`），由 Engine 按这个频率调度；输入自己管线程、自己发布帧。

收发器的规则：

- 接收器和发射器在创建时就和一种协议绑定，之后不能更改；输入和输出的下拉列表里只列同协议的收发器。
- **同一个端口只能有一个接收器**（Windows 上两个 socket 绑定同一个 UDP 端口是不可靠的）。接收器处理"只监听本机"过滤，输入不做任何过滤。
- 接收器把每个包分发给挂在它上面的**所有**输入，每个输入只处理自己认识的地址；只有**所有输入都没认识**的地址才计为未知（协议自己的控制地址不算）。
- 发射器决定频率：每拍对挂在上面的每个输出先合并出帧、再编码，**所有输出的消息合成一批**发出，协议层的每帧收尾（framer，例如 VMC 的 `Blend/Apply`、`T`、`OK`）只调用一次。
- 两个输出挂在同一个发射器、在同一拍写了同一个消息键时，发射器报告**条目冲突**（界面提示），用户通过按条目挑选来避免。
- 没人使用的收发器保留（标为"未使用"）；正在使用的不能删除。

---

## 4. 数据类型

### 4.1 类型、条目与帧

每种类型（`DataType`）定义三样东西：**一帧的结构**（`Frame` 的子类）、**有哪些条目**（`EntryKey`）、**条目怎么分组和排序**。`Frame` 是某个类型在某一时刻的数据：一组条目，每个条目有值和时间戳（`Stopwatch.GetTimestamp()` 的 tick，**0 表示条目不存在**）。

- 固定集合的类型（姿态、面捕）用数组下标（`EntryKey.Index`）；开放集合的类型（追踪器、VMC 原始）用名字。
- **缺失不等于 0**：输入只声明自己真正有的条目；输出跳过不存在的条目，不把它当成 0。
- Engine 不理解数据的含义，只负责保存每个输入最新的一帧、按路由逐条目拷贝、按条目判断超时。
- 类型相同的判断是引用相等；适配器可以自己定义类型（如 VMC 原始）。

### 4.2 内置类型

| 类型 | 一帧的结构 | 条目 | 条目集合 |
|---|---|---|---|
| 追踪器（`TrackerType`） | 设备序列号 → 位姿（位置、旋转，可选线速度和角速度、追踪状态）+ 设备类别 + 显示名 | 一个设备 | 开放 |
| 姿态（`PoseType`） | 根节点（`Root`）位姿 + 每根人形骨骼的局部位姿 | `Root`、一根 Unity `HumanBodyBones` 骨骼；界面按身体部位分组 | 固定 |
| 面捕（`FaceType`） | 标量值 + `Head` 位姿 | 一个 key；界面按区域分组 | 固定 |
| VMC（原始，`vmc-raw`，由 `Adapters.Vmc` 定义） | 每个"地址 + 首个字符串参数"最新的一条原始 OSC 消息 | 一条消息，键如 `/VMC/Ext/Bone/Pos\|Hips` | 开放 |

说明：

- **根节点归入姿态类型**：骨骼都是相对父骨骼的局部旋转，只有加上根节点才能确定 avatar 在空间中的位置。不认识的骨骼名丢弃并计数。
- **VMC（原始）用于 VMC 之间的透传**：它存的是原始 OSC 消息，连不认识的消息（相机等）也会原样转发。`OK`、`T`、`Blend/Apply` 这类每帧控制消息不存，由发射器的 framer 统一发送。
- 面捕目前有 iFacialMocap 输入和输出（`Adapters.IFacialMocap`）、PaperTracker 输入（`Adapters.PaperTracker`）、VRCFT 输入（`Adapters.VrChat`，VRChat 原生面捕格式，见 [vrcft-input.md](vrcft-input.md)）。
- 追踪器的设备类别和显示名放在条目里，随条目一起拷贝。

### 4.3 面捕类型

以 VRCFaceTracking 的 Unified Expressions（UE）为标准，直接使用它的名字（PascalCase）：

| 条目 | 取值 | 说明 |
|---|---|---|
| 88 个 UE 表情，例如 `JawOpen` | 0..1，0 为自然状态 | 名字与 UE 枚举一致 |
| `EyeLeftX`、`EyeLeftY`、`EyeRightX`、`EyeRightY` | 角度的正切，±1 = ±45°，不限于 ±1 | 视线方向，与 VRCFT 的 `Gaze` 一致：X = tan(偏航角)，向右为正；Y = tan(俯仰角)，向上为正（VRCFT 用 `atan` 换回角度） |
| `EyeClosedLeft`、`EyeClosedRight` | 0..1，0 为睁开 | 等于 1 − VRCFT 的 `Openness`，使 0 总是自然状态 |
| `PupilLeft`、`PupilRight` | −1..1，0 为正常大小 | 归一化的瞳孔大小 |
| `PupilDiameterLeft`、`PupilDiameterRight` | 毫米 | 可选，输入源只有归一化值时不存在 |
| `Head` | 位姿 | 可选。头部相对追踪中立位置的偏移，Unity 左手系，米；放在面捕里是因为摄像头面捕的头部和表情来自同一次追踪，几乎总是一起出现。和头显的绝对位姿（追踪器类型）含义不同，不混用 |

不存的东西：`EyeLook*` 单向权重、`EyeDilation*`/`EyeConstrict*`（由视线和 `Pupil*` 推导，输出需要时自己算）、瞳孔校准范围、`UnifiedSimpleExpressions` 的简化表情（输出层的事）。这样同一个量只有一份数据。输出在合成时（几个 UE 表情合成一个 ARKit 值）跳过不存在的输入，所需条目全部缺失时不输出这个结果。

`Param/*`（自由参数）已删除；以后出现实际用途时再作为新类型设计。

### 4.4 按帧发布（并发模型）

- 每个输入有一个 `FrameStore<TFrame>`：私有的**工作帧**（`Working`，只有该输入的线程能碰）和对读者可见的**共享帧**。
- 输入每处理完一个包（或一次轮询）调用一次 `Publish()`，在一把锁内把工作帧整帧拷贝到共享帧。输出的每一拍和界面也在这把锁内从共享帧拷贝条目。
- 帧很小（面捕约 1–2 KB），加锁拷贝足够快，不需要无锁结构；好处是同一个包里的数据一起生效。没更新的条目保留原来的时间戳，到时间自然过期。
- `FrameStore.Entries` 是产生过的所有条目（`EntryInfo`：key、标签、分组），`EntriesChanged` 在条目增加或描述变化时触发，供界面和路由用。

---

## 5. 路由、合并与冲突

### 5.1 路由

- 路由只在类型相同的输入和输出之间建立（`Engine.CanRoute`）。
- 路由**逐个条目**记录："输出 + 条目名 ← 输入"。没有"整个输入"或"整个分组"这种通配的选择器，所以冲突都在添加路由时检查。
- 界面上可以一次**全选**某个输入（或某个分组）的所有条目；全选只选中当时已有的条目，之后新出现的（例如新开的追踪器）需要再选一次。
- 配置文件里条目用名字保存（`"Hips"`、`"JawOpen"`、序列号等）。固定集合的类型在路由变化时把名字解析成数组下标并缓存，每一拍只按下标拷贝（`RoutingTable.GetPlan`）。

### 5.2 合并与超时

每一拍对一个输出：按路由从各输入的共享帧里把选中的条目拷到一个合并帧，**过期的条目跳过**（`Engine.BuildFrame`），再交给输出。合并是通用的，各类型不需要自己的合并逻辑。

**超时按条目判断**（默认 1 秒，配置里的 `entryTimeoutSeconds`，夹在 0.05–3600 秒）：一个追踪器丢失不影响其他设备；输入停止发送后，它负责的条目超时后就不再发送（没有"保持最后一帧"）。

### 5.3 冲突处理

添加路由时，若目标输出上的某些条目已有其他输入：

1. 弹出冲突对话框，显示分组树，已占用的节点高亮，并标出当前的输入。
2. 用户可以选择：**全部替换**（新输入接管所有冲突条目）、**全部跳过**（保留原来的）、或**手动编辑**（逐组或逐条目选择"替换"或"不传"）。

示例：FBT 和手套都发姿态。对左臂选择 FBT，对左手手指选择手套。由于 VMC 骨骼是局部旋转，手指会跟随 FBT 的手部。

特殊规则：

- 姿态输出上，`Root` 和 `Hips` 来自不同输入时界面给出警告，否则身体会跳动。
- 多个姿态输入合并时，假设它们都基于 VRM 规范化骨骼（T-Pose 时局部旋转为单位旋转）。
- **跨输出的冲突**：两个输出挂在同一个发射器上并写了同一个消息键时，发射器检测并提示（3.3 节）。

### 5.4 在原始透传的基础上替换部分数据

例如透传来自机器 A 的 VMC，但其中几根骨骼改用另一个动捕输入。做法：让"VMC（原始）"输出和"VMC 姿态"输出挂在**同一个发射器**上：

- 在"VMC（原始）"输出的路由页里，取消勾选要替换的那几根骨骼；
- 在"VMC 姿态"输出的路由页里，只勾选这几根骨骼。

发射器把两边的消息合成一批发出去。冲突检查按"地址 + 首个字符串参数"进行，原始消息和姿态输出编码出来的消息使用同一套键，所以两边都选了同一根骨骼时也能检查出来。

---

## 6. 调度与线程

| 组件 | 线程 | 说明 |
|---|---|---|
| 接收器 | 一个接收线程 | 每个包：每条消息交给所有挂上的输入（`HandleMessage`），包末尾对每个输入调用一次 `EndPacket`（输入在这里 `Publish()`） |
| 自带收发的输入（SteamVR） | 独立轮询线程 | 以设定频率轮询，每次轮询后 `Publish()` |
| 自带收发的输出（`IScheduledOutput`，如 VMT） | 每个输出一个固定频率线程 | 合并帧后调用 `Send(frame, now)` |
| 发射器 | 每个**启动成功**的发射器一个固定频率线程 | 每拍对挂在上面的每个输出合并帧，然后一起交给 `ITransmitter.Transmit`（各输出 `Encode`，framer 收尾一次，发送） |
| UI | UI 线程 | 约 30Hz 从共享帧拷贝快照用于显示 |

- 输出以**固定频率**发送，不是"收到一包转发一包"，以避免多源频率不一致导致的抖动和突发。
- Windows 定时器精度：使用高精度可等待定时器，避免默认 15.6ms 的精度。
- 锁序：`Engine._lifecycle → _gate`；节点的 `Start/Stop/Dispose` 和事件在 `_gate` 之外执行。详见 [Core README](../src/VrMocapBox.Core/README.md)。

---

## 7. 坐标系

| 系统 | 手性 | 上方向 | 前方向 | 单位 |
|---|---|---|---|---|
| OpenVR / SteamVR | 右手系 | +Y | −Z | 米 |
| VMC / VMB（Unity） | 左手系 | +Y | +Z | 米 |

- **内部统一使用 Unity 左手系**（大部分数据是 VMC）。
- 转换只在输入和输出的边界发生（`CoordinateConversion`，有单元测试，覆盖位置、旋转、速度、角速度）。
- 协议不带"空间"概念；多个来源的追踪器如何对齐到同一个空间由以后的校准功能负责。

---

## 8. 适配器

| kind | 方向 | 类型 | 收发 | 说明 |
|---|---|---|---|---|
| `steamvr` | 输入 | 追踪器 | 自带（OpenVR） | 8.1 |
| `vmt` | 输出 | 追踪器 | 自带（本机 VMB 驱动） | 8.2 |
| `vmc` | 输入 / 输出 | VMC（原始） | VMC 接收器 / 发射器 | 8.3，只做 VMC 之间的透传 |
| `vmc-tracker` | 输入 / 输出 | 追踪器 | VMC 接收器 / 发射器 | 8.3 |
| `vmc-pose` | 输入 / 输出 | 姿态 | VMC 接收器 / 发射器 | 8.3 |
| `vmb-tracker` | 输入 / 输出 | 追踪器 | VMB 接收器 / 发射器 | 9 |
| `vmb-pose` | 输入 / 输出 | 姿态 | VMB 接收器 / 发射器 | 9 |
| `vmb-face` | 输入 / 输出 | 面捕 | VMB 接收器 / 发射器 | 9 |

每个适配器的细节在它项目的 README 里；这里只写跨模块的决定。

### 8.1 SteamVR 输入

- 通过 OpenVR 以 `VRApplication_Background` 初始化；SteamVR 未运行时等待并重试，不主动启动。
- 每个设备是追踪器类型的一个条目，序列号为名字，设备类别（头显/手柄/追踪器）和显示名（例如 `VRLINKHMDQUEST3`）放在条目里；一并读取线速度和角速度。
- **回环过滤**：忽略由 VMT/VMB 驱动创建的虚拟设备（按驱动名或序列号前缀识别），避免把自己输出的设备读回来。

### 8.2 SteamVR 输出（VMT，通过 VMB 驱动）

- 接收追踪器类型，每个被路由的设备对应一个虚拟追踪器，默认作为通用追踪器；用户在输出的追踪器表里看到每个虚拟设备对应的输入设备。
- 部位分配由用户在 SteamVR 的追踪器管理中设置；本程序只分配虚拟追踪器编号和设备类型。
- VMT 不接受速度输入，SteamVR 输出不上报速度。
- 配置里 `trackers[].serial` 是设备序列号（条目名）。
- 驱动协议要点见第 15 节。

### 8.3 VMC：只按官方协议

- VMC 节点只收发 [VMC 规范](https://protocol.vmc.info/specification)里定义的消息，不往里加自定义消息，也不把 VMB 内部的命名空间映射进 VMC。
- `vmc-pose`：`Root/Pos`、`Bone/Pos`；`vmc-tracker`：`Hmd/Con/Tra Pos`（序列号是第一个参数）；`vmc`：所有非控制消息，原样存、原样转发。
- 每帧末尾的 `Blend/Apply`、`T`、`OK` 由 VMC 的 framer 提供，发射器每帧只调用一次——多个 VMC 输出发往同一个目标时不会出现交错的 `OK`/`T`。
- VMC 的 `Blend/Val`（模型自己的 blendshape）和面捕不是一回事：VMC 传的是**一个 VRM 模型当前的状态**。现在只有 VMC（原始）输出能透传它们（CLI 需要 `--route-all`）；以后的"VRM 面捕（VMC）"输出会把 UE 面捕转成 `Blend/Val`。
- 默认端口：接收 39540，发送 39539。

---

## 9. VMB 协议

VMB 协议用于 VMB 之间的通信（例如跨机器），**不借用 VMC**：速度、设备类别、显示名这类 VMC 装不下的数据都走它。

| 项 | 决定 |
|---|---|
| 传输 | OSC over UDP；复用 `VrMocapBox.Osc` 和 `OscTransport` 的接收器、发射器；可用现成的 OSC 工具抓包调试 |
| 默认端口 | 接收和发送都是 39590（39580/39581 已被 VMB 驱动占用） |
| 消息粒度 | 每个条目一条消息，只发存在的条目，缺失的不发。不做整帧二进制打包，真有性能问题再优化 |
| 帧边界 | 每种类型的消息最后发一条 `/VMB/<类型>/End i:帧序号`。接收端收到 `End` 才 `Publish()`，所以一帧被拆成多个包时仍一起生效，丢包时最多丢一帧 |
| 版本 | 发射器每拍的 framer 定期发 `/VMB/Hello s:协议版本`（当前 `"1"`）。版本不一致时接收端报告明确的错误并忽略数据 |
| 发送方标识 | 不做；多台机器发往同一个端口不做处理，是用户的配置问题 |
| 坐标空间 | Unity 左手系原样传输，不带"空间"概念 |
| 包含的类型 | 追踪器、姿态、面捕（Unified Expressions 和眼睛的标量原样按名字传，外加头部位姿）。不包含 VMC（原始），跨机器传原始 VMC 直接用 VMC |

完整的消息表（地址、参数顺序、发送时机）见 [osc-api.md](osc-api.md)；实现细节见 [Adapters.Vmb README](../src/VrMocapBox.Adapters.Vmb/README.md)。

### 9.1 跨机器转发

**不设专门的网络输入 / 输出**，统一走 VMB（或者用 VMC 传姿态）：

```
机器 1：SteamVR 输入 ──► VMB 追踪器输出 ──► VMB 发射器（目标：机器 2 的 IP:39590）
机器 2：VMB 接收器(:39590) ──► VMB 追踪器输入 ──► VMT 输出（只有被路由的设备到达 SteamVR）
                                             └──► 其他输出
```

- 每个设备约 100 字节的位姿消息（含速度约 150 字节），设备信息约每秒一次。10 个设备约 1–1.5 KB/帧，120Hz 约 180 KB/s，局域网可忽略。
- 每个 bundle 控制在约 1400 字节以内，超出拆分，避免 IP 分片。

### 9.2 机器 2 的 SteamVR 配置选项

机器 2 通常没有头显，程序提供两个可选项：

| 选项 | 实现 |
|---|---|
| 无头显运行 | 在 `steamvr.vrsettings` 中设置不要求头显（`requireHmd: false`） |
| 静态虚拟头显 | 启用 SteamVR 自带的 null 驱动 |

修改 `steamvr.vrsettings` 的规则：仅在 SteamVR **未运行**时修改，否则会被覆盖；修改前**备份**，提供"恢复原设置"；只修改需要的键，保留其他内容不变。具体键名见第 14 节第 6 项。

---

## 10. UI

### 10.1 主界面

- **输入面板**和**输出面板**：每张卡片显示状态、名称、类型徽标、速率，以及类型名、所挂的收发器别名、条目数。
- 选中端点后，详情区显示该端点的页签：状态、参数、转发（输入：按条目的路由树；输出：每个条目当前来自哪个输入，可更换）。
- 详情页**不再有 IP 和端口设置**：有协议的端点（VMC、VMB）在参数页里用一个**收发器下拉列表**选择接收器/发射器（外加"新建…"和"管理…"）；自带收发的端点不显示它。
- 接收器和发射器各有**一个独立窗口**：新增、删除、改设置和别名；查看状态（接收器：是否绑定成功、每秒包数、未知地址、防火墙提示；发射器：每秒帧数、错误、条目冲突）；查看使用者并跳转。正在使用的收发器不能删除。

### 10.2 状态与诊断

- 条目旁显示当前值的小预览（位姿数值、表情条形图）。
- 端口冲突与绑定失败的明确提示。
- 未识别的消息地址（接收器窗口）和条目冲突（发射器窗口）。

### 10.3 配置方案

整套接收器、发射器、输入、输出、路由保存为配置方案（JSON，格式见 [Core README](../src/VrMocapBox.Core/README.md)），设备以序列号标识，不依赖枚举顺序。MVP 阶段不做旧格式的迁移。

---

## 11. 项目结构与分层

各项目的职责、依赖规则、"改什么看哪里"见该项目目录下的 `README.md`（模块地图见 [development.md](development.md)）。本节只给出总体分层与依赖方向。

```
VrMocapBox.slnx
src/
  VrMocapBox.Core/              类型与帧、FrameStore、路由表、引擎、profile、收发器接口（无外部依赖）
  VrMocapBox.Osc/               OSC 编解码、bundle 拆分、UDP 收发（无外部依赖）
  VrMocapBox.OscTransport/      OSC 协议的通用接收器 / 发射器（依赖 Core、Osc）
  VrMocapBox.Adapters.Vmc/      VMC 输入与输出（官方协议）
  VrMocapBox.Adapters.Vmb/      VMB 协议的输入与输出
  VrMocapBox.Adapters.SteamVR/  OpenVR 读取（SteamVR 输入、共享 OpenVR 连接）
  VrMocapBox.Adapters.Vmt/      SteamVR 输出（VMB 驱动虚拟追踪器）、驱动安装、steamvr.vrsettings 选项
  VrMocapBox.Runtime/           应用逻辑（无 UI 依赖）：适配器注册、EngineHost、配置会话、路由/收发器/VMT 服务、设置编解码与校验
  VrMocapBox.App/               Avalonia UI（只做展示）
  VrMocapBox.Cli/               命令行（与 App 共用 Runtime）
tests/
  VrMocapBox.<项目名>.Tests/    每个有逻辑的项目一个测试项目；Runtime.Tests/ArchitectureTests.cs 检查 README 与分层
docs/
  design.md  usage.md  osc-api.md  development.md  type-model-plan.md（改造记录）
```

依赖方向（箭头 = 引用）：`App`/`Cli` → `Runtime` → `Adapters.*` → `OscTransport`/`Core`/`Osc`；`Adapters.Vmt` → `Adapters.SteamVR`（复用 OpenVR 连接）。`Core`/`Osc` 不引用任何其他项目；`OscTransport` 只引用 `Core`、`Osc`；适配器不引用 `Runtime`/`App`/`Cli`；`Runtime` 不引用 `App`/`Cli`，也不引用 UI/MVVM 包。这些规则由 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 强制。

---

## 12. 里程碑

| 阶段 | 内容 | 状态 |
|---|---|---|
| M1 | OSC 编解码；Core 的类型、帧、路由表、引擎 | 完成 |
| M2 | VMC 输入 + 输出；命令行或最简 UI 透传 | 完成 |
| M3 | 多输入按条目合并、冲突检测 | 完成 |
| M4 | SteamVR 输入 → 跨机器转发（VMB 协议，含速度） | 完成 |
| M5 | 追踪器 → SteamVR 输出（VMT）；`steamvr.vrsettings` 选项 | 完成 |
| M6 | 完整 Avalonia UI：输入/输出视图、收发器窗口、冲突对话框、配置方案 | 完成 |
| M7 | 第一个面捕适配器：iFacialMocap 输入 + 输出 | 完成（眼睛和头部偏航已用真机核对；头部俯仰、翻滚和位置未核对） |
| M8 | PaperTracker 面捕输入（OSC 输出扩展，原始参数 → UE，自带参数 JSON） | 完成（普通和同步模式、原始参数的范围和左右已抓包和真机核对；眉毛未核对） |
| M9 | VMB 面捕输入 + 输出（`/VMB/Face/*`，协议版本仍是 `"1"`） | 完成 |
| M10 | VRCFT 面捕输入（VRChat 原生面捕 `/tracking/face/v1`，不握手） | 完成（用 2026-12-09 的抓包回放核对；只有表情或只有眼追的模块组合未核对） |
| 后续 | 面捕输入和输出（VRM 面捕（VMC））、VRChat 原生面捕输出、VRChat OSC、备用源、自定义驱动、多来源空间对齐 | |

---

## 13. 待定问题

1. VRM 面捕（VMC）输出默认发 VRM 预设还是 ARKit 名（Warudo 通过 VMC 接收面捕时用哪一种需要确认）。等做第一个面捕适配器时再定。
2. 各种面捕映射表（UE → ARKit、UE → VRM 预设）的具体内容；参照 VRCFT 的实现，并在 NOTICE 中注明出处。
3. VRCFT 适配器的具体设计。
4. 虚拟追踪器的部位分配是否放进本程序。
5. 超时后是否提供"保持最后一帧"或备用源。
6. `steamvr.vrsettings` 中无头显运行与 null 驱动的键名需实机确认（见第 14 节）。
7. 跨语义类型的转换节点（例如用面捕的 `Head` 驱动姿态里的 Head 骨骼）。

---

## 14. 实现期采用的临时默认决策

默认决策可以推翻，推翻时只需改动对应模块。

| # | 事项 | 临时决定 | 影响位置 |
|---|---|---|---|
| 1 | 条目超时 | 条目超过 `EntryTimeout`（默认 1 秒）未更新就不再发送 | `Engine.BuildFrame` |
| 2 | 内部坐标系 | Unity 左手系（+Y 上，+Z 前，米） | SteamVR 输入在边界处转换（`CoordinateConversion`） |
| 3 | VMT | 使用随程序附带的 VMB 驱动（VMT 分支），`/VMT/Room/Unity`，驱动接收端口 39580、反馈端口 39581；不发送速度 | `Adapters.Vmt` |
| 4 | 部位分配 | 由用户在 SteamVR 中设置；本程序只分配虚拟追踪器编号（VMT 索引）和设备类型 | `Adapters.Vmt` |
| 5 | 速度差分 | 不做 | — |
| 6 | vrsettings 键 | 无头显：`steamvr.requireHmd=false`、`steamvr.activateMultipleDrivers=true`；Null 头显：`steamvr.forcedDriver="null"`、`steamvr.activateMultipleDrivers=true`、`driver_null.enable=true`（及缺失时写入的 `driver_null` 默认值）；均待实机确认 | `Adapters.Vmt` 的 `SteamVrSettingsEditor` |
| 7 | 帧并发 | 按帧发布：工作帧 + 锁内整帧拷贝（4.4） | `FrameStore` |

---

## 15. VMT / VMB 驱动协议要点

来源：VMT 官方文档与驱动源码（2026-12-05 调研），以及本项目附带的分支驱动（`third_party/vmb-driver.SOURCE.txt`）。实现细节见 [Adapters.Vmt 的 README](../src/VrMocapBox.Adapters.Vmt/README.md)。（驱动名 `vmb` 与第 9 节的 VMB 网络协议是两回事：前者是 SteamVR 驱动，后者是 VMB 之间的 OSC 协议。）

- 上游 VMT 许可证 MIT；上游驱动接收端口 39570、回发端口 39571。**VMB 驱动**是它的分支：驱动名 `vmb`，接收 39580、回发 39581（`127.0.0.1`），追踪器序列号 `VMB_0`..`VMB_57`，`Prop_TrackingSystemName_String` = `VrMocapBox`；上游为 `VMT_<n>` / `VirtualMotionTracker`。SteamVR 输入按两套名称/前缀都做回环过滤。
- `/VMT/Room/Unity i:index i:enable f:timeoffset fff:pos ffff:rot`：index 0–57；enable：0 关闭，1 追踪器，2/3 左/右手柄，4 基站，5/6 Index 兼容手柄，7 VIVE Tracker 兼容追踪器。设备类型在 SteamVR 启动后首次注册时固定。
- **VMT 不接受速度输入**（驱动源码把速度、角速度都置 0）。因此 SteamVR 输出无法上报速度，VMB 协议里的速度只对 VMB 之间的链路有意义。
- `Room/*` 需要先有房间矩阵（上游由 VMT Manager 校准；本程序由 `VmbDriverService` 从 OpenVR 读取并通过 `/VMT/Set/RoomMatrix/Temporary` 下发），否则驱动回报 `/VMT/Out/Unavailable`；`Raw/*` 不需要。SteamVR 输出提供 Room/Raw 两种模式。
- 驱动 → 本程序的反馈：`/VMT/Out/Alive`（含版本与 `sessionId`）、`/VMT/Out/Registered`（本会话已注册的编号与类型）、`/VMT/Out/Unavailable`。
- 无头显运行的 `steamvr.vrsettings` 键见第 14 节第 6 项。文件位于 `<SteamPath>\config\steamvr.vrsettings`，SteamPath 取自注册表 `HKCU\Software\Valve\Steam\SteamPath`。
