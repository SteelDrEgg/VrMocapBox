# VrMocapBox.Adapters.IFacialMocap

iFacialMocap（iOS 面捕应用）的**输入**和**输出**，Kind 都是 `ifacialmocap`，类型是面捕（`FaceType`）。单一类型的网络协议，**自带 UDP 收发**，不挂收发器。协议见 <https://www.ifacialmocap.com/for-developer/>。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| `IfmProtocol`：解析和生成 iFacialMocap 文本数据包（V1 `name-value`，V2 `name&value` 都能解析；输出写 V1），头部换算 | TCP 模式、录制回放、Facemotion3d v3 协议 |
| `ArkitMapping`：ARKit 52 ↔ Unified Expressions，眨眼、视线 | 其他面捕协议（PaperTracker、VRCFT、VRM 面捕）——各自的适配器 |
| `IfmSource`：监听 UDP 端口，没收到数据时每 2 秒向手机发一次启动消息 | 路由、调度——`Core` |
| `IfmOutput`（`IScheduledOutput`）：按频率把面捕帧发到设置的地址 | 回应接收程序发来的启动消息（输出不监听） |

## 依赖 / 禁止依赖

- 只依赖 `Core`。**禁止**引用其他适配器、`Runtime`、`App`、`Cli`（`ArchitectureTests` 检查）。
- `InternalsVisibleTo`：`VrMocapBox.Adapters.IFacialMocap.Tests`。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 数据包格式、启动消息、端口常量 | `IfmProtocol.cs` |
| 头部坐标轴 / 欧拉角换算（两个函数互为逆运算） | `IfmProtocol.HeadToUnity` / `HeadFromUnity` |
| ARKit ↔ UE 对应表、视线拆分、眼睛角度 | `ArkitMapping.cs`（`Shapes`、`EyeMaxDegrees`） |
| 启动消息重发、状态文字、速率 | `IfmSource.cs` |
| 发送、目标地址解析 | `IfmOutput.cs` |
| 设置字段 | `IfmAdapterFactory.cs`（文字在 `Locales/*.json` 的 `ifm.*`） |

## 对外接口 / 约定

- 注册：`IfmAdapters.Register(registry)`（`Runtime` 的 `RuntimeAdapters.CreateRegistry`），输入和输出各一个工厂。输入工厂实现 `IUdpPortClaim`（端口冲突检查、防火墙提示）。
- **输入设置**：`{ "phoneAddress": "192.168.1.7", "port": 49983 }`。`phoneAddress` 可以留空（只监听，别的程序已经让手机开始发送时用）。启动消息总是发到手机的 49983 端口；手机总是发回电脑的 49983 端口，`port` 只在别的程序发到其他端口时才需要改。
- **输出设置**：`{ "address": "127.0.0.1", "port": 49983, "rateHz": 60 }`。像手机一样直接发送，不等启动消息；接收程序（VSeeFace、Warudo 等）里把 iPhone 地址填成运行 VMB 的电脑。和接收程序在同一台电脑时，VMB 的 iFacialMocap 输入不能同时监听 49983。
- **映射**（参照 VRCFaceTracking 对 ARKit 源的对应关系）：输入时一个 ARKit 值写到它对应的所有 UE 条目（例如 `mouthSmile_L` → `MouthCornerPullLeft`、`MouthCornerSlantLeft`）；输出时取对应 UE 条目里**存在的**那些的平均值，全部缺失就不写这个 ARKit 值，所以 ARKit → UE → ARKit 不丢失。`eyeBlink_*` ↔ `EyeClosed*`；`eyeLook*` ↔ `Eye*X/Y`（右为正、上为正；左眼向内看 = 向右）：`eyeLook*` 的权重差（±1）乘以 `EyeMaxDegrees`（30°）得到角度，存成角度的正切（面捕类型的视线定义）；输出时反过来算，超过 30° 时权重饱和为 1。
- **左右镜像**：应用发来的是镜像数据，`_L` 是用户的右边（真机核对：闭左眼时 `eyeBlink_R` 变大，向右看时 `eyeLookOut_L` 变大）。`IfmProtocol` 在收发时把 `_L`↔`_R`、`jawLeft`↔`jawRight`、`mouthLeft`↔`mouthRight` 对调，映射表本身按 ARKit 的本人左右写。
- **头部**：`head#` 的欧拉角和 Unity 一致（度，Z-X-Y 顺序）：真机核对了眼睛（X 正 = 向下，Y 正 = 向用户右边）和头部偏航（向左转 = Y 为负）；头部俯仰、翻滚和位置按同一约定处理，**还没核对**。输入和输出互为逆运算。
- **眼睛角度**：输入不使用 `rightEye#`/`leftEye#`（视线从 `eyeLook*` 得到）；输出写 `atan(视线)` 的角度，X 正 = 向下，Y 正 = 向右（已用真机核对）。真机抓包里权重 0.78–0.87 对应 28–31°，约 35°/1.0，比 `EyeMaxDegrees` 的 30° 略大。
- **缺失**：输出跳过不存在的条目；帧里一个条目都没有时不发送。头部和眼睛段落总是写出（没有数据时写 0），因为接收程序按固定段落解析。
- 测试：`tests/VrMocapBox.Adapters.IFacialMocap.Tests`（解析、映射往返、设置容错、本机回环收发、启动消息）。
