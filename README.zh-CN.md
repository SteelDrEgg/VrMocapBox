# VrMocapBox

[English](README.md) | 简体中文

VrMocapBox（简称 VMB）在 VR 工具之间转发动作捕捉数据。它接收 VMC 发送端和
SteamVR 设备的姿态，按通道选择发往哪里，再发送给 VMC 接收端，或作为虚拟追踪器
发送到 SteamVR。

![VrMocapBox](docs/screenshots/03-output-vmt.png)

## 功能

- 输入源：VMC（OSC）、SteamVR（OpenVR）设备
- 输出：VMC（OSC）、SteamVR 虚拟追踪器（随程序附带 VMB 驱动）
- 任意输入源和输出之间按通道路由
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

- [使用说明](docs/usage.md)
- [设计](docs/design.md)
- [OSC 扩展地址](docs/osc-api.md)
- [开发指南](docs/development.md)

## 许可证

[Apache License 2.0](LICENSE)