# VrMocapBox

[English](README.md) | 简体中文

VrMocapBox（简称 VMB）在 VR 工具之间转发动作捕捉数据。它接收 VMC 发送端和
SteamVR 设备的数据，按条目（一根骨骼、一个追踪器）选择发往哪里，再发送给 VMC
接收端、另一台运行 VrMocapBox 的电脑，或作为虚拟追踪器发送到 SteamVR。

![VrMocapBox](docs/screenshots/03-output-vmt.png)

## 功能

- 数据有类型：追踪器、人形姿态、面捕（目前有 iFacialMocap 输入和输出、PaperTracker 输入、VRCFT 输入）；只有类型相同的输入和输出才能连接
- 输入：VMC（原始、追踪器、姿态）、VMB（追踪器、姿态、面捕）、SteamVR（OpenVR）设备
- 输出：VMC（原始、追踪器、姿态）、VMB（追踪器、姿态、面捕）、SteamVR 虚拟追踪器（随程序附带 VMB 驱动）
- 按条目路由，例如透传一路 VMC，只把其中几根骨骼换成另一个输入的数据
- VMC、VMB 使用共享的接收器和发射器：多个输入共用一个端口，多个输出发往同一个目标
- 图形界面和命令行工具（`vrmocapbox-cli`）
- 界面支持简体中文和英文

## 运行环境

- Windows 10 及以上，x64
- 构建需要 .NET 10 SDK

## 构建

```powershell
./build.ps1          # 自包含版本输出到 artifacts/win-x64
dotnet run --project src/VrMocapBox.App
```

## 模块

| 项目 | 职责 |
|---|---|
| `VrMocapBox.Core` | 数据类型与帧、路由表、引擎、配置方案 |
| `VrMocapBox.Osc` | OSC 编解码、UDP |
| `VrMocapBox.OscTransport` | VMC 和 VMB 共用的 OSC 接收器 / 发射器 |
| `VrMocapBox.Adapters.Vmc` | VMC 输入与输出（只按官方协议） |
| `VrMocapBox.Adapters.Vmb` | VMB 协议的输入与输出（VMB 之间通信） |
| `VrMocapBox.Adapters.SteamVR` | SteamVR（OpenVR）输入 |
| `VrMocapBox.Adapters.IFacialMocap` | iFacialMocap 面捕输入和输出 |
| `VrMocapBox.Adapters.PaperTracker` | PaperTracker 面捕输入（接收它的 OSC 输出扩展） |
| `VrMocapBox.Adapters.VrChat` | VRCFT 面捕输入（VRChat 原生面捕格式） |
| `VrMocapBox.Adapters.Vmt` | SteamVR 虚拟追踪器输出、驱动安装 |
| `VrMocapBox.Runtime` | 无 UI 的应用逻辑 |
| `VrMocapBox.App` / `VrMocapBox.Cli` | 图形界面 / 命令行 |

每个项目都有自己的 `README.md`，见[开发指南](docs/development.md)。

## 文档

- [使用说明](docs/usage.md)
- [设计](docs/design.md)
- [OSC 与协议参考](docs/osc-api.md)
- [开发指南](docs/development.md)

## 许可证

[Apache License 2.0](LICENSE)