# VrMocapBox

[English](README.md) | 简体中文

VrMocapBox（简称 VMB）在 VR 工具之间转发动作捕捉数据。它接收 VMC 发送端、
SteamVR 设备和面捕应用的身体姿态、追踪器和面捕数据，按条目（一根骨骼、一个
追踪器、一个表情）选择发往哪里，再发送给 VMC 接收端、面捕接收程序、另一台运行
VrMocapBox 的电脑，或作为虚拟追踪器发送到 SteamVR。

![VrMocapBox](docs/screenshots/01-source-routing.png)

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

## 文档

- [使用说明](docs/usage.md)：上手和常见场景
- [Warudo 集成架构](docs/warudo.md) · 普通角色导出、可选的 Native 与 VRCFT 面捕配置、输入校准
- [参考](docs/reference.md)：界面、命令行、配置文件、防火墙
- [设计](docs/design.md)
- [VMB 协议](docs/vmb-protocol.md)
- [开发指南](docs/development.md)：构建、模块地图、分层、约定
- [路线图](docs/roadmap.md)

`src/` 下每个项目都有自己的 `README.md`。

## 许可证

[Apache License 2.0](LICENSE)
