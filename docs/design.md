# VrMocapBox 设计文档

> 状态：草案 v0.1（2026-12-05）
> 本文记录已确定的设计决策。标注 **【待定】** 的条目仍需讨论或实测验证。

---

## 1. 概述

VrMocapBox（简写 **VMB**，即 Vr Mocap Box）是一个轻量的 Windows 桌面程序，用于连接 VR 生态（SteamVR）与动捕生态（VMC 协议、VRChat OSC、各品牌面捕/动捕设备、Warudo 等），把多个来源的数据**按通道整合后转发**到一个或多个输出。

典型场景：

- 面捕（FT）来自某品牌的私有 OSC，手指来自动捕手套（VMC），身体来自 FBT（VMC），合并为一路 VMC 发给 Warudo。
- 机器 1 上的 SteamVR 设备位姿（头显、手柄、追踪器）通过网络发送到机器 2，在机器 2 的 SteamVR 中创建虚拟追踪器。

### 1.1 目标

- 以**源（Source）→ 通道 → 输出（Output）**为核心的直观路由模型。
- 精确到单个通道的来源选择（例如“手的位置来自 FBT，手指来自手套”）。
- 冲突可见、可控：已被占用的通道高亮，用户选择替换或不传。
- 轻量：纯 .NET，无游戏引擎依赖，可常驻后台。

### 1.2 非目标

- **不做 IK / humanoid 转换**：不把追踪器位姿解算为骨骼旋转（这部分由下游软件负责，例如机器 2 上读取 SteamVR 的软件）。
- **不做滤波、平滑**：只转发，数据保持原样（坐标系转换除外）。
- **不做跟随位姿的虚拟头显**：机器 2 只提供“无头显运行”和“静态虚拟头显”两个可选项。
- 暂不写自定义 OpenVR 驱动（C++），虚拟设备由 VMT 提供。

---

## 2. 技术栈

| 部分 | 选择 | 备注 |
|---|---|---|
| 运行时 | .NET 10（LTS），C# | |
| UI | Avalonia（MVVM） | 自定义 `Control` 绘制状态视图 |
| SteamVR 读取 | OpenVR 官方 `openvr_api.cs` + `openvr_api.dll` | 以 `VRApplication_Background` 初始化，不主动启动 SteamVR |
| SteamVR 虚拟设备 | Virtual Motion Tracker（VMT）驱动 | 通过 OSC 控制。**【待定】** 确认许可证与协议细节 |
| OSC | 自研精简编解码器 | 便于控制内存分配、bundle 拆分 |
| 配置 | JSON（`System.Text.Json`） | |
| 测试 | xUnit | 编解码与坐标转换必须有单元测试 |

---

## 3. 核心概念

```
            ┌────────── 路由表 ──────────┐
Source ──▶  │ (输出, 通道) → 源           │ ──▶ Output
Source ──▶  │                             │ ──▶ Output
            └─────────────────────────────┘
```

| 概念 | 说明 |
|---|---|
| **适配器（Adapter）** | 某种设备或协议的实现，负责把外部数据**解码为通道**，或把通道**编码为外部协议**。例如 VMC 适配器、SteamVR 适配器、某品牌 FT 适配器。 |
| **源（Source）** | 适配器的一个实例，例如“端口 39540 上的 VMC 源（手套）”。产出一组通道。 |
| **输出（Output）** | 适配器的一个实例，例如“发往 192.168.1.20:39539 的 VMC 输出”。声明自己接受哪些通道类型。 |
| **通道（Channel）** | 最小的路由单位：一根骨骼、一个设备的位姿、一个表情参数。有路径、类型和元数据。 |
| **路由表（Routing Table）** | 全局唯一的数据结构：`(输出, 通道路径) → 源`。所有 UI 视图都是它的投影。 |

### 3.1 关键原则

1. **单一数据源**：路由表是唯一事实来源。“从源看”和“从输出看”只是同一张表的两个视图，编辑任一视图都写同一张表。
2. **解码与重新编码**：源只产出通道数据；输出按自己的协议重新编码。协议层的控制消息（如 VMC 的 `Blend/Apply`、`OK`、`T`）**不透传**，由输出自行生成。
3. **一个通道在一个输出上只有一个源**：冲突时由用户明确选择。

---

## 4. 数据类型系统

通道类型按**数据的性质**划分，而不是按协议划分。

| 类型 | 含义 | 内容 | 产生它的协议 |
|---|---|---|---|
| `TrackedPose` | 空间中的绝对位姿 | 位置、旋转；可选线速度、角速度；追踪状态 | SteamVR 设备；VMC `Hmd/Con/Tra/Pos`；VMC `Root/Pos` |
| `BoneLocal` | 人形骨骼相对父骨骼的局部位姿 | 局部位置、局部旋转 | VMC `Bone/Pos` |
| `Scalar` | 单个浮点参数 | `float` | VMC `Blend/Val`；FT 参数；VRChat OSC 参数 |

### 4.1 连接规则

- 类型相同：可以连接。坐标系差异不属于类型转换，由源和输出在边界处理（见第 8 节）。
- 类型不同：仅当注册了对应的**转换器（Converter）**时可以连接，否则 UI 中显示为灰色、不可选。
- `BoneLocal → TrackedPose` **不允许**：需要骨骼长度和完整父子链做 FK，超出转发范围。
- 同类型的重命名映射（例如 FT 私有参数名 → ARKit 表情名）不是转换器，而是适配器或映射表的职责。

### 4.2 扩展性

- 类型与转换器在代码中定义，通过注册表登记；适配器作者可以新增。
- 用户在运行时不能定义新类型。
- 当前预计不需要任何跨类型转换器，但保留该机制。

### 4.3 实现要点

- 每种类型的值用 `readonly struct` 表示，按类型分开存储，避免装箱。
- 通道描述符：

```csharp
public sealed record ChannelDescriptor(
    ChannelPath Path,          // 例如 "Body/LeftHand"、"Device/LHR-1234ABCD"、"Face/JawOpen"
    ChannelType Type,          // TrackedPose / BoneLocal / Scalar
    ChannelMetadata Metadata); // 序列号、设备类别、显示名等

public readonly struct TrackedPose
{
    public Vector3 Position;
    public Quaternion Rotation;
    public Vector3? Velocity;
    public Vector3? AngularVelocity;
    public TrackingState State;
}
```

---

## 5. 通道命名

通道路径是稳定的字符串标识，用于路由表和配置文件。UI 的分组树与通道路径**分离**：路径用于标识，分组用于展示。

### 5.1 命名空间

| 前缀 | 类型 | 示例 | 说明 |
|---|---|---|---|
| `Body/` | `BoneLocal` | `Body/Hips`、`Body/LeftIndexProximal` | 采用 Unity `HumanBodyBones` 名称（与 VMC 一致） |
| `Root` | `TrackedPose` | `Root` | 模型根位姿（VMC `Root/Pos`） |
| `Device/` | `TrackedPose` | `Device/LHR-1234ABCD` | 以设备序列号标识 |
| `Face/` | `Scalar` | `Face/JawOpen`、`Face/EyeBlinkLeft` | 见 5.2 |
| `Param/` | `Scalar` | `Param/...` | 其他自由参数（例如 VRChat avatar 参数） |

### 5.2 表情命名 【待定】

VMC 的表情名依赖于模型（VRM 预设或 ARKit 52 “Perfect Sync”）。初步方案：

- FT 适配器统一输出 **ARKit 52** 名称。
- VMC 源接收到的表情名原样保留。
- 后续视需要支持 VRCFT Unified Expressions，或提供名称映射表。

### 5.3 UI 分组树

```
Body
 ├─ Root / Hips / Spine / Chest / UpperChest / Neck / Head
 ├─ LeftArm ─ Shoulder / UpperArm / LowerArm / Hand
 │            └─ Fingers ─ Thumb(1..3) / Index(1..3) / Middle / Ring / Little
 ├─ RightArm ...
 ├─ LeftLeg ─ UpperLeg / LowerLeg / Foot / Toes
 └─ RightLeg ...
Face
 ├─ Eyes ─ ...
 ├─ Brows ─ ...
 └─ Mouth / Jaw / Cheek / Tongue ─ ...
Devices
 └─ （按序列号列出，附设备类别与显示名）
Params
```

冲突处理与批量选择都在分组节点上进行，可展开到单个通道。

---

## 6. 路由与冲突处理

### 6.1 操作方式

- **从源出发**：选择“把这个源的哪些通道发到哪个输出”。
- **从输出出发**：查看该输出的每个通道当前来自哪个源，并可修改。

### 6.2 冲突

添加路由时，若目标输出上的某些通道已有其他源：

1. 弹出冲突对话框，显示分组树，已占用的节点高亮，并标出当前的源。
2. 用户可以选择：
   - **全部替换**：新源接管所有冲突通道；
   - **全部跳过**：保留原来的源；
   - **手动编辑**：在树上逐组或逐通道选择“替换”或“不传”。

示例：FBT 和手套都发 VMC 骨骼。对 `Body/LeftArm` 选择 FBT，对 `Body/LeftArm/Fingers` 选择手套。由于 VMC 骨骼是局部旋转，手指会跟随 FBT 的手部位置。

### 6.3 特殊规则

- **`Root` 和 `Body/Hips` 在同一输出上只能有一个源**，在 UI 中单独标出提示。否则身体会跳动。
- 多个 `Body/` 源合并时，假设它们都基于 VRM 规范化骨骼（T-Pose 时局部旋转为单位旋转）。

### 6.4 源超时 【待定】

源停止发送后，对其负责的通道如何处理，候选方案：

- A. 停止发送这些通道（默认倾向）；
- B. 保持最后一帧继续发送；
- C. 切换到备用源（后续功能，每个通道可设一个备用源）。

---

## 7. 数据流管线

```
Receiver(端口) ─▶ Source(解码) ─▶ 通道快照表 ─▶ Router(tick) ─▶ Output(编码) ─▶ Transmitter(目标地址)
```

- 底层按数据流节点实现，但**图的形状固定**；UI 不做自由连线的节点编辑器。
- 以后需要的处理节点（如表情名映射、坐标偏移）插在 Source 与快照表之间。

### 7.1 线程模型

| 组件 | 线程 | 说明 |
|---|---|---|
| Receiver / Source | 每个源一个接收循环（或异步） | 解码后写入快照表（最新值 + 时间戳 + 源） |
| SteamVR Source | 独立轮询线程 | 以设定频率调用 `GetDeviceToAbsoluteTrackingPose` |
| Router + Output | 每个输出一个固定频率的 tick | 按路由表读取快照，编码发送 |
| UI | UI 线程 | 约 30Hz 读取快照，用于状态显示 |

- 输出以**固定频率**发送（每个输出可配置，例如 60/90/120Hz），不是“收到一包转发一包”，以避免多源频率不一致导致的抖动和突发。
- 快照表的读写需保证单个值的完整性（例如每个源一个锁，或序列锁）。具体方案实现时决定。
- Windows 定时器精度：使用高精度可等待定时器，避免默认 15.6ms 的精度。

---

## 8. 坐标系

| 系统 | 手性 | 上方向 | 前方向 | 单位 |
|---|---|---|---|---|
| OpenVR / SteamVR | 右手系 | +Y | −Z | 米 |
| VMC（Unity） | 左手系 | +Y | +Z | 米 |

- **内部统一使用一种表示**（**【待定】** 倾向使用 Unity 左手系，因为大部分数据是 VMC）。
- 转换只在源和输出的边界发生。
- 转换函数必须有单元测试，覆盖位置、旋转、速度、角速度。

---

## 9. 适配器

### 9.1 VMC 源

- 用户指定监听端口，**一个源一个端口**。
- 程序检查：端口是否被本程序其他源占用、能否成功绑定（被其他程序占用时给出明确错误）。
- 解码的消息：

| 地址 | 产出 |
|---|---|
| `/VMC/Ext/Root/Pos` | `Root`（`TrackedPose`） |
| `/VMC/Ext/Bone/Pos` | `Body/*`（`BoneLocal`） |
| `/VMC/Ext/Blend/Val` | `Face/*`（`Scalar`） |
| `/VMC/Ext/Hmd/Pos`、`/VMC/Ext/Con/Pos`、`/VMC/Ext/Tra/Pos` | `Device/*`（`TrackedPose`） |
| `/VMB/Tra/Vel`（自定义扩展，见第 10 节） | 补充 `Device/*` 的速度 |
| `/VMC/Ext/Blend/Apply`、`/VMC/Ext/OK`、`/VMC/Ext/T` 等 | 不产出通道，仅用于状态判断 |

### 9.2 VMC 输出

- 用户指定目标地址和端口，可创建多个。
- 每个 tick 编码为 OSC bundle，**每个 bundle 控制在约 1400 字节以内**，超出则拆分，以避免 IP 分片。
- 自行生成协议控制消息：`/VMC/Ext/OK`、`/VMC/Ext/T`、`/VMC/Ext/Blend/Apply`。
- 发送 `Device/*` 时同时发送速度扩展消息（若有速度数据）。

### 9.3 SteamVR 源

- 通过 OpenVR 以 `VRApplication_Background` 初始化；SteamVR 未运行时等待并重试，不主动启动。
- 每个设备产出一个 `Device/<序列号>` 通道，元数据包含设备类别（头显/手柄/追踪器）、显示名（例如 `VRLINKHMDQUEST3`）。
- 一并读取线速度和角速度。
- **回环过滤**：忽略由 VMT 创建的虚拟设备（按驱动名或序列号前缀识别），避免把自己输出的设备读回来。

### 9.4 SteamVR 输出（通过 VMT 虚拟追踪器）

- 把 `Device/*` 通道映射为 VMT 的虚拟追踪器，默认全部作为**通用追踪器**。
- 用户可在输出视图中看到每个虚拟设备对应的源设备（例如“`VRLINKHMDQUEST3`（头显）→ 虚拟追踪器 #0”）。
- 部位分配由用户在 SteamVR 的追踪器管理中设置，或在本程序中配置 **【待定】**。
- 速度：VMT 不接受速度输入（见第 16 节），SteamVR 输出不上报速度。

### 9.5 VRChat OSC 输出 【后续】

- `Device/*` → `/tracking/trackers/N/position|rotation`、`/tracking/trackers/head/...`。
- `Param/*` → avatar 参数。

### 9.6 品牌设备适配器

- 每种设备一个适配器，负责把私有协议解码为标准通道。
- 示例：某品牌 FT 私有 OSC → `Face/*`（ARKit 52 名称）。

---

## 10. 跨机器转发

**不设专门的网络源 / 网络输出**，统一走 VMC：

```
机器 1：SteamVR 源 ──▶ VMC 输出（目标：机器 2 的 IP:端口）
机器 2：VMC 源（端口） ──▶ SteamVR 输出（VMT，只有被路由的 Device/* 到达 SteamVR）
                       └─▶ VMC 输出（例如发给本机的 Warudo）
```

### 10.1 速度扩展消息

VMC 设备消息不含速度，使用自定义地址补充：

```
/VMB/Tra/Vel  s:serial  f:vx f:vy f:vz  f:avx f:avy f:avz
```

- 坐标系与 VMC 一致（Unity 左手系）。
- 使用自有前缀 `/VMB/`（项目简写 VMB），避免与 VMC 将来的官方消息冲突；其他 VMC 接收端会忽略未知地址。
- 接收方若没收到该消息，则不上报速度。**【待定】** 是否用相邻两帧差分估算。

### 10.1.1 设备信息扩展消息

VMC 设备消息只有序列号，丢失了设备类别和显示名（如 `VRLINKHMDQUEST3`），用自定义地址补充：

```
/VMB/Dev/Info  s:serial  i:deviceClass  s:displayName
```

- `deviceClass` 为 Core 的 `DeviceClass` 枚举整数值（0 Unknown、1 Hmd、2 Controller、3 Tracker、4 TrackingReference）。
- VMC 输出对每个发送的 `Device/*` 通道：第一次出现时立即发送，之后约每秒一次（与位姿消息一起受约 1400 字节拆包限制）。
- 接收方（VMC 源）用它更新对应通道的元数据；不识别该消息的接收端会忽略未知地址。

### 10.2 带宽估算

- 每个设备约 80 字节位姿消息 + 约 70 字节速度消息（设备信息约每秒一次，可忽略）。
- 10 个设备约 1.5 KB/帧，120Hz 约 180 KB/s，局域网可忽略。

### 10.3 机器 2 的 SteamVR 配置选项

机器 2 通常没有头显，程序提供两个可选项：

| 选项 | 实现 |
|---|---|
| 无头显运行 | 在 `steamvr.vrsettings` 中设置不要求头显（`requireHmd: false`） |
| 静态虚拟头显 | 启用 SteamVR 自带的 null 驱动 |

修改 `steamvr.vrsettings` 的规则：

- 仅在 SteamVR **未运行**时修改，否则会被覆盖；
- 修改前**备份**，提供“恢复原设置”按钮；
- 只修改需要的键，保留其他内容不变。

**【待定】** 两个选项涉及的具体键名需实测确认。

---

## 11. UI

### 11.1 主界面

- **源列表**：每个源显示类型、端口/设备、在线状态、实际接收帧率。
- **输出列表**：每个输出显示目标地址、发送频率、通道数量。
- 选中源：显示其通道，以及每个通道被路由到哪些输出。
- 选中输出：显示分组树，每个通道的当前来源，可修改。

### 11.2 状态与诊断

- 通道旁显示当前值的小预览（位姿数值、表情条形图）。
- 端口冲突与绑定失败的明确提示。
- 未识别的消息地址计数（便于调试新设备）。

### 11.3 配置方案

- 整套源、输出、路由表保存为配置方案（JSON），可切换。
- 设备以序列号标识，不依赖枚举顺序。

---

## 12. 项目结构与分层

各项目的职责、依赖规则、“改什么看哪里”见该项目目录下的 `README.md`（模块地图见 [development.md](development.md)）。本节只给出总体分层与依赖方向。

```
VrMocapBox.slnx
src/
  VrMocapBox.Core/              类型系统、通道、路由表、引擎、profile（无外部依赖）
  VrMocapBox.Osc/               OSC 编解码、bundle 拆分、UDP 收发（无外部依赖）
  VrMocapBox.Adapters.Vmc/      VMC 源与输出、速度/设备信息扩展
  VrMocapBox.Adapters.SteamVR/  OpenVR 读取（SteamVR 源、共享 OpenVR 连接）
  VrMocapBox.Adapters.Vmt/      SteamVR 输出（VMB 驱动虚拟追踪器）、驱动安装、steamvr.vrsettings 选项
  VrMocapBox.Runtime/           应用逻辑（无 UI 依赖）：适配器注册、EngineHost、配置会话、路由/VMT 服务、端点设置编解码与校验
  VrMocapBox.App/               Avalonia UI（只做展示）
  VrMocapBox.Cli/               命令行（与 App 共用 Runtime）
tests/
  VrMocapBox.<项目名>.Tests/    每个有逻辑的项目一个测试项目；Runtime.Tests/ArchitectureTests.cs 检查 README 与分层
docs/
  design.md  usage.md  osc-api.md
```

依赖方向（箭头 = 引用）：`App`/`Cli` → `Runtime` → `Adapters.*` → `Core`/`Osc`；`Adapters.Vmt` → `Adapters.SteamVR`（复用 OpenVR 连接）。`Core`/`Osc` 不引用任何其他项目；适配器不引用 `Runtime`/`App`/`Cli`；`Runtime` 不引用 `App`/`Cli`，也不引用 UI/MVVM 包。这些规则由 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 强制。

---

## 13. 里程碑

| 阶段 | 内容 | 验收 |
|---|---|---|
| M1 | OSC 编解码；Core 的类型、通道、路由表、管线 | 单元测试通过 |
| M2 | VMC 源 + VMC 输出；命令行或最简 UI 透传 | 一路 VMC 透传到 Warudo 正常 |
| M3 | 多源按通道合并、冲突检测 | 身体来自 FBT、手指来自手套，合并正确 |
| M4 | SteamVR 源 → VMC 输出（含速度扩展） | 另一台机器能收到设备位姿 |
| M5 | VMC 源 → SteamVR 输出（VMT）；`steamvr.vrsettings` 选项 | 机器 2 的 SteamVR 中出现虚拟追踪器并正确跟随 |
| M6 | 完整 Avalonia UI：源/输出视图、冲突对话框、配置方案 | 端到端完成 1.0 场景 |
| 后续 | VRChat OSC、品牌 FT 适配器、备用源、自定义驱动 | |

---

## 14. 待定问题汇总

1. 表情通道采用的标准名称集合（ARKit 52 / Unified Expressions / 原样保留）。
2. 源超时后通道的处理方式。
3. 内部坐标系选择。
4. VMT 的许可证、OSC 协议细节。
5. 虚拟追踪器的部位分配在哪里进行。
6. 速度扩展缺失时是否差分估算。
7. `steamvr.vrsettings` 中无头显运行与 null 驱动的具体键名。
8. 快照表的并发方案。

---

## 15. 实现期采用的临时默认决策

对应第 14 节的【待定】项。默认决策可以推翻，推翻时只需改动对应模块。

| # | 待定项 | 临时决定 | 影响位置 |
|---|---|---|---|
| 1 | 表情命名 | 原样保留源的名称，不做映射 | VMC 源 |
| 2 | 源超时 | 方案 A：通道超过 `ChannelTimeout`（默认 1 秒）未更新，就不再发送 | `Engine.BuildFrame` |
| 3 | 内部坐标系 | Unity 左手系（+Y 上，+Z 前，米） | SteamVR 源在边界处转换（`CoordinateConversion`） |
| 4 | VMT | 使用随程序附带的 VMB 驱动（VMT 分支），`/VMT/Room/Unity`，驱动接收端口 39580、反馈端口 39581；不发送速度 | `Adapters.Vmt` |
| 5 | 部位分配 | 由用户在 SteamVR 中设置；本程序只分配虚拟追踪器编号（VMT 索引）和设备类型 | `Adapters.Vmt` |
| 6 | 速度差分 | 不做 | — |
| 7 | vrsettings 键 | 无头显：`steamvr.requireHmd=false`、`steamvr.activateMultipleDrivers=true`；Null 头显：`steamvr.forcedDriver="null"`、`steamvr.activateMultipleDrivers=true`、`driver_null.enable=true`（及缺失时写入的 `driver_null` 默认值）；均待实机确认 | `Adapters.Vmt` 的 `SteamVrSettingsEditor` |
| 8 | 快照表并发 | 每个槽位一把锁（`lock`），值是小结构体，复制开销可忽略 | `ChannelStore` |

---

## 16. VMT / VMB 驱动协议要点

来源：VMT 官方文档与驱动源码（2026-12-05 调研），以及本项目附带的分支驱动（`third_party/vmb-driver.SOURCE.txt`）。实现细节见 [Adapters.Vmt 的 README](../src/VrMocapBox.Adapters.Vmt/README.md)。

- 上游 VMT 许可证 MIT；上游驱动接收端口 39570、回发端口 39571。**VMB 驱动**是它的分支：驱动名 `vmb`，接收 39580、回发 39581（`127.0.0.1`），追踪器序列号 `VMB_0`..`VMB_57`，`Prop_TrackingSystemName_String` = `VrMocapBox`；上游为 `VMT_<n>` / `VirtualMotionTracker`。SteamVR 源按两套名称/前缀都做回环过滤。
- `/VMT/Room/Unity i:index i:enable f:timeoffset fff:pos ffff:rot`：index 0–57；enable：0 关闭，1 追踪器，2/3 左/右手柄，4 基站，5/6 Index 兼容手柄，7 VIVE Tracker 兼容追踪器。设备类型在 SteamVR 启动后首次注册时固定。
- **VMT 不接受速度输入**（驱动源码把速度、角速度都置 0）。因此 SteamVR 输出无法上报速度，速度扩展只对 VMC 链路有意义。
- `Room/*` 需要先有房间矩阵（上游由 VMT Manager 校准；本程序由 `VmbDriverService` 从 OpenVR 读取并通过 `/VMT/Set/RoomMatrix/Temporary` 下发），否则驱动回报 `/VMT/Out/Unavailable`；`Raw/*` 不需要。SteamVR 输出提供 Room/Raw 两种模式。
- 驱动 → 本程序的反馈：`/VMT/Out/Alive`（含版本与 `sessionId`）、`/VMT/Out/Registered`（本会话已注册的编号与类型）、`/VMT/Out/Unavailable`。
- 无头显运行的 `steamvr.vrsettings` 键见第 15 节第 7 项。文件位于 `<SteamPath>\config\steamvr.vrsettings`，SteamPath 取自注册表 `HKCU\Software\Valve\Steam\SteamPath`。
