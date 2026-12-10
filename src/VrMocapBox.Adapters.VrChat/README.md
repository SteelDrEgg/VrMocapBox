# VrMocapBox.Adapters.VrChat

VRChat 原生 OSC 格式的适配器。目前只有 VRCFT（VRCFaceTracking）的**输入**，Kind 是 `vrcft`，类型是面捕（`FaceType`）：接收 VRCFT 发给 VRChat 的原生面捕数据（`/tracking/face/v1`）。单一类型，**自带 UDP 接收**，不挂收发器。以后的 VRChat 原生面捕输出也放在这里，共用 `NativeFace`。

调查、抓包和设计的完整记录见 [docs/vrcft-input.md](../../docs/vrcft-input.md)。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| `VrcftSource`：监听 UDP 端口，解码 OSC（单条消息或 bundle），每个原生 blob 发布一帧；只收到 `/avatar/parameters/FT/…` 时在状态里提示 | 和 VRCFT / VRChat 握手（mDNS、OSCQuery）；Animator 参数（`FT/v2/…`）；头部 |
| `NativeFace`：102 字节 blob → Unified Expressions、视线、闭眼、瞳孔 | 瞳孔直径（blob 里只有归一化值） |

## 依赖 / 禁止依赖

- 依赖 `Core` 和 `Osc`（只用 `OscParser` 解码）。**禁止**引用其他适配器、`OscTransport`、`Runtime`、`App`、`Cli`（`ArchitectureTests` 检查）。
- `InternalsVisibleTo`：`VrMocapBox.Adapters.VrChat.Tests`。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| blob 的字节布局和对应的条目 | `NativeFace.cs` |
| 接收、状态文字、速率 | `VrcftSource.cs` |
| 设置字段 | `VrcftAdapterFactory.cs`（文字在 `Locales/*.json` 的 `vrcft.*`） |

## 对外接口 / 约定

- 注册：`VrChatAdapters.Register(registry)`（`Runtime` 的 `RuntimeAdapters.CreateRegistry`）。工厂实现 `IUdpPortClaim`。
- **设置**：`{ "port": 9000, "face": true, "eyes": true }`。`port` 是 VRCFT 的 OSC 输出端口。`face`/`eyes` 决定写不写表情 / 眼部条目：原生格式没有"缺失"，VRCFT 没有某类模块时那部分全是 0，关掉后不写，以免盖掉别的来源。`EyeSquint*`、`EyeWide*` 归 `eyes`。
- **前提**：VRCFT 这次运行中没见过 VRChat（否则按 VRChat 的模型决定，常常不发 blob），VRChat 也不能同时运行（同一个端口）。
- **映射**（值 = 字节 / 255）：字节 14–101 → `FaceKey` 0–87；`EyeRightX = b0 − b1`、`EyeRightY = b2 − b3`、`EyeLeftX = b5 − b4`、`EyeLeftY = b6 − b7`；`EyeClosedRight/Left = b8/b9`；`PupilRight/Left = b10 − b12 / b11 − b13`。视线就是 VRCFT 的 Gaze（角度的正切），不换算；blob 夹到 ±1，所以只能表示 ±45° 以内。左右是用户自己的左右，不对调。
- **帧**：每个 blob 一帧，时间戳是收到数据报的时刻。长度不是 102 的 blob 和其他地址忽略（同一 bundle 里的 `/tracking/eye/*` 也忽略）。
- **状态**：速率 = blob 数 / 秒。2 秒没有 blob 时回到等待状态；这期间收到过 `FT/` 参数时提示关掉 VRChat 后重启 VRCFT。
- 测试：`tests/VrMocapBox.Adapters.VrChat.Tests`（字节映射、开关、bundle、长度不对、Animator 提示、设置容错、本机回环接收）。
