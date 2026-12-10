# 开发指南

项目简写：**VMB**（Vr Mocap Box）。VMB 之间的通信协议使用 `/VMB/` 前缀的 OSC 地址（见 [osc-api.md](osc-api.md)）；VMC 只按官方协议，不加自定义消息。

## 模块地图

每个项目目录下都有 `README.md`，写明职责、依赖规则，以及“要改什么 → 看哪里”。找代码从这里开始。

| 项目 | 一句话职责 | 文档 |
|---|---|---|
| `VrMocapBox.Core` | 数据类型与帧（追踪器、姿态、面捕）、`FrameStore`、路由表、引擎（四种节点、两种调度）、profile；扩展点（`IAdapterFactory`、`IReceiver`/`ITransmitter`/`IProtocol` 等）定义在这里 | [README](../src/VrMocapBox.Core/README.md) |
| `VrMocapBox.Osc` | OSC 编解码、bundle 打包、UDP 收发 | [README](../src/VrMocapBox.Osc/README.md) |
| `VrMocapBox.OscTransport` | OSC 协议的通用接收器 / 发射器（一个端口多个输入、一个目标多个输出、每帧收尾、条目冲突检测） | [README](../src/VrMocapBox.OscTransport/README.md) |
| `VrMocapBox.Adapters.Vmc` | VMC 输入与输出（`vmc`、`vmc-tracker`、`vmc-pose`），只按官方协议 | [README](../src/VrMocapBox.Adapters.Vmc/README.md) |
| `VrMocapBox.Adapters.Vmb` | VMB 协议（VMB 之间通信）的输入与输出（`vmb-tracker`、`vmb-pose`、`vmb-face`） | [README](../src/VrMocapBox.Adapters.Vmb/README.md) |
| `VrMocapBox.Adapters.SteamVR` | SteamVR（OpenVR）输入，共享 OpenVR 连接 | [README](../src/VrMocapBox.Adapters.SteamVR/README.md) |
| `VrMocapBox.Adapters.IFacialMocap` | iFacialMocap 面捕输入和输出（自带 UDP 收发，ARKit 52 ↔ UE） | [README](../src/VrMocapBox.Adapters.IFacialMocap/README.md) |
| `VrMocapBox.Adapters.PaperTracker` | PaperTracker 面捕输入（自带 UDP 接收，原始参数 → UE） | [README](../src/VrMocapBox.Adapters.PaperTracker/README.md) |
| `VrMocapBox.Adapters.VrChat` | VRChat 原生 OSC 格式：VRCFT 面捕输入（自带 UDP 接收，原生面捕 blob → UE） | [README](../src/VrMocapBox.Adapters.VrChat/README.md) |
| `VrMocapBox.Adapters.Vmt` | SteamVR 输出（VMB 驱动虚拟追踪器）、驱动安装与服务、`steamvr.vrsettings` 编辑 | [README](../src/VrMocapBox.Adapters.Vmt/README.md) |
| `VrMocapBox.Runtime` | 无 UI 的应用逻辑：适配器注册、`EngineHost`、配置会话、路由 / 收发器 / VMT 服务、设置校验 | [README](../src/VrMocapBox.Runtime/README.md) |
| `VrMocapBox.App` | Avalonia 图形界面（自定义标题栏外壳、按端点类型可扩展的详情页模块、接收器 / 发射器窗口、截图/冒烟模式；只做展示） | [README](../src/VrMocapBox.App/README.md) |
| `VrMocapBox.Cli` | 命令行 `vrmocapbox-cli` | [README](../src/VrMocapBox.Cli/README.md) |

### 分层

```
  App (Avalonia，只做展示)                 Cli (命令行)
              │                                 │
              └──────────►  Runtime  ◄──────────┘     应用逻辑；唯一知道“有哪些适配器”
                               │
        ┌──────────────┬───────┴───────┬──────────────────┐
        ▼              ▼               ▼                  ▼
  Adapters.Vmc   Adapters.Vmb   Adapters.SteamVR ◄─── Adapters.Vmt   Adapters.IFacialMocap   Adapters.PaperTracker   Adapters.VrChat
        │              │               │                  │
        └──────┬───────┘               │                  │
               ▼                       │                  │
          OscTransport                 │                  │
               │                       │                  │
               └───────────┬───────────┴──────────────────┘
                           ▼
                     Core        Osc          ← 互不引用的叶子（OscTransport 和适配器只用其中需要的）
```

箭头 = 项目引用，只能自上而下。`Core` 与 `Osc` 是互不引用的叶子；`OscTransport` 只依赖 `Core`/`Osc`；适配器只依赖 `Core`/`Osc`/`OscTransport`（`Adapters.PaperTracker`、`Adapters.VrChat` 只用 `Core`/`Osc`），且互不引用（`Adapters.Vmt` 例外：复用 `Adapters.SteamVR` 的 OpenVR 连接）；`Runtime` 不引用 `App`/`Cli`，也不引用 Avalonia / `CommunityToolkit` 包。这些规则由 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 在 `dotnet test` 中强制检查（`App`/`Cli` 还会直接引用 `Adapters.Vmt`/`Adapters.SteamVR` 的少数类型，用于设置对话框和 `vrsettings`/`driver` 命令）。

## 多语言

界面和命令行文字都放在各项目的 `Locales/<语言>.json`（扁平 JSON，必须有 `_language`；key 形如 `vmc.field.port`，前缀是项目名），以嵌入资源打包，由 `Core` 的 `Loc` 在运行时按语言查询；首批语言为 `zh-CN`、`en-US`，两个文件的 key 必须完全一致（`LocaleFilesTests` 检查）。代码里的文字一律通过 `L.T/F/N`（各项目的 `L` 类）或 XAML 的 `{l:Tr key}` 取用，不要写死。界面里在"选项 → 语言"切换，命令行用 `--lang`。在 exe 旁放 `locales/*.json` 即可覆盖翻译或新增语言，无需重新编译。约定详见 [Core README](../src/VrMocapBox.Core/README.md#如何添加新的源输出完整步骤)。

## 开发约定

适用于人类和 AI 贡献者：

- **文档跟着代码走。** 改动某个项目的职责、公开 API、扩展点或文件布局时，必须在**同一次改动**里更新该项目的 `README.md`（尤其是“要改什么 → 看哪里”表）。新增项目必须带 `README.md`（测试会检查）。
- **跨模块的设计留在 `docs/`**：整体设计、分层、协议、使用说明放 `docs/`；只属于某个模块的实现细节放那个项目的 `README.md`，不要在两处重复。
- **遵守分层**：不要为了省事新增违反上图的项目引用；新增适配器的完整步骤（自带收发的和挂在收发器上的两种）见 [Core README](../src/VrMocapBox.Core/README.md#如何添加新的源输出完整步骤)。
- 改行为就补测试；`dotnet build` 不应引入新警告，`dotnet test` 必须全绿。
- 不使用 `CLAUDE.md` / `AGENTS.md`；给 AI 的指引就是上面的项目 README 和 `docs/`。
