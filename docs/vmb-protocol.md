# VMB 协议（版本 `"1"`）

VMB 协议是 VrMocapBox 自己的协议，用于两个 VrMocapBox 之间通信，例如跨机器转发追踪器。它和 VMC 分开，因为 VMC 装不下速度、设备类别、显示名这些信息（见 [design.md](design.md) 7.2 节）。实现在 [Adapters.Vmb](../src/VrMocapBox.Adapters.Vmb/README.md)。

## 约定

- **传输**：OSC 1.0 over UDP。默认端口：接收和发送都是 39590（39580、39581 是 VMB 驱动在用的端口）。可以用任何 OSC 工具抓包调试。
- **坐标**：位置和旋转都用 Unity 左手系，单位米；旋转是四元数，参数顺序 `x y z w`。协议不带“空间”的概念，也没有发送方标识；多台机器发往同一个端口不做处理。
- **一个条目一条消息**：只发存在的条目，缺失的条目不发。
- **帧边界**：每种类型的一帧以这个类型的 `End` 消息结尾。接收端收到 `End` 时才让这一帧生效，所以一帧被拆成几个数据报时，仍然一起生效；丢包时最多丢一帧。
- **打包**：发送端把消息装进不超过 1400 字节的 bundle，避免 IP 分片。
- **数值**：所有浮点参数必须是有限数，否则整条消息视为畸形。参数个数不对的消息也是畸形的。
- **版本**：发送端定期发 `/VMB/Hello`。接收端在收到第一个 Hello 之前照常解析；收到版本不同的 Hello 后报告错误、忽略数据消息，直到再收到版本相同的 Hello。

## 消息

| 地址 | 参数 | 说明 |
|---|---|---|
| `/VMB/Hello` | `s:版本` | 第一拍发一次，之后至少每秒一次。当前版本是 `"1"` |
| `/VMB/Tra/Pos` | `s:序列号` `f f f` `f f f f` `i:状态` [`f f f:速度` `f f f:角速度`] | 状态：0 Ok、1 Lost、2 Invalid。有速度时带 6 个速度参数（没有角速度时补 0），所以一共 9 个或 15 个参数 |
| `/VMB/Tra/Info` | `s:序列号` `i:设备类别` `s:显示名` | 设备类别：0 Unknown、1 Hmd、2 Controller、3 Tracker、4 TrackingReference。空字符串表示没有显示名。一个序列号第一次出现时立即发，之后每个序列号最多每秒一次 |
| `/VMB/Tra/End` | `i:帧序号` | 这一拍至少发了一个条目时才发。帧序号每个输出各自递增，从 0 开始 |
| `/VMB/Pose/Root` | `f f f` `f f f f` | 根节点位姿 |
| `/VMB/Pose/Bone` | `s:骨骼名` `f f f` `f f f f` | 骨骼名是 Unity `HumanBodyBones` 的名字，例如 `Hips`、`LeftHand` |
| `/VMB/Pose/End` | `i:帧序号` | 同 `Tra/End` |
| `/VMB/Face/Val` | `s:条目名` `f:值` | 每个存在的面捕标量一条。条目名是 Unified Expressions 表情名，或者 `EyeLeftX`…`PupilDiameterRight`（见 [design.md](design.md) 4.3 节）。值原样传，不截断 |
| `/VMB/Face/Head` | `f f f` `f f f f` | 头部位姿（相对追踪中立位置的偏移），只在有头部数据时发 |
| `/VMB/Face/End` | `i:帧序号` | 同 `Tra/End` |

接收端遇到不认识的骨骼名或面捕条目名时，丢弃这一条并计数，不算畸形。

## 带宽

每个设备的位姿消息约 100 字节（带速度约 150 字节）。10 个设备每帧约 1–1.5 KB，120 Hz 时约 180 KB/s，在局域网里可以忽略。面捕一帧的全部标量约 4 KB，会被拆成几个数据报。

## 修改协议

改动消息格式时，要同时：

1. 改 `src/VrMocapBox.Adapters.Vmb/VmbAddresses.cs`；格式不兼容时递增 `Version`。
2. 更新本文。
3. 补上 `tests/VrMocapBox.Adapters.Vmb.Tests` 里的测试。
