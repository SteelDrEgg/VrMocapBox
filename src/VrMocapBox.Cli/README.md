# VrMocapBox.Cli

命令行入口 `vrmocapbox-cli`（程序集名 `vrmocapbox-cli`，`Exe`）。与 App 共用 `Runtime`，所以加载配置、路由观察者、驱动服务的行为与图形界面一致。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| 解析命令行，调用 Runtime/适配器的公开 API | 应用逻辑（加载、路由、校验）——`Runtime` |
| `run`：载入 profile、启动、每秒打印状态表、`--route-all`、`--duration`、Ctrl+C 停止 | 界面 |
| 全局选项 `--lang <代码>`（`Program.ApplyLanguage`），所有输出文字取自 `Locales/*.json`（`cli.*`） | |
| `example`：写出示例配置（`Examples.cs`） | 适配器协议细节 |
| `vrsettings` / `driver`：对 `SteamVrSettingsEditor`、`VmbDriverInstaller`、`OpenVrRoomMatrixProvider` 的命令行包装 | |

## 依赖 / 禁止依赖

- 依赖：`Core`、`Runtime`、`Adapters.SteamVR`、`Adapters.Vmt`（`vrsettings`/`driver` 子命令直接用到其类型）；无第三方包。
- **禁止**引用 `App`（以及 Avalonia/MVVM 包）；不得被其他 `src/` 项目引用。适配器清单不要在这里重复，统一经 `RuntimeServices`/`RuntimeAdapters`。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 新增/修改子命令、用法文本 | `Program.cs`（`Usage`、`Main` 的 switch、`Run`/`Example`/`VrSettings`/`Driver`） |
| `run` 的状态表格式（接收器、输入、发射器、输出四段；输入/输出显示所挂的收发器，接收器显示未识别消息，发射器显示条目冲突）、退出/停止流程 | `Program.PrintStatus`、`Program.Run` |
| `--route-all` 的自动路由规则 | `Program.cs` 里的 `AutoRouter`（把每个输入已产生的条目按条目路由到所有同类型、且该条目尚无路由的输出，并监听新出现的条目；类型不同的不连） |
| 示例配置内容（`passthrough`、`merge`、`steamvr-to-vmc`、`vmc-to-vmt`、`vmb-bridge`） | `Examples.cs`（`Examples.Kinds`、`Create`）；`samples/*.json` 是它们的输出，改了要同步重新生成 |
| `vrsettings` 子命令（`status`/`no-hmd`/`null-hmd`/`restore`） | `Program.VrSettings` → `Adapters.Vmt.SteamVrSettingsEditor` |
| `driver` 子命令（`status`/`install`/`uninstall`/`roommatrix`） | `Program.Driver` → `Adapters.Vmt.VmbDriverInstaller`、`OpenVrRoomMatrixProvider` |

## 对外接口 / 约定

- 用法：`vrmocapbox-cli run <profile.json> [--route-all] [--duration <秒>]`、`example <passthrough|merge|steamvr-to-vmc|vmc-to-vmt|vmb-bridge|all> [路径]`、`vrsettings <status|no-hmd|null-hmd|restore>`、`driver <status|install|uninstall|roommatrix>`；详细说明见 [docs/usage.md](../../docs/usage.md)。
- 退出码：成功 0；参数错误/异常 1（错误写 stderr）；无参数时打印用法并返回 1。
- `run` 使用 `new RuntimeServices()`（驱动服务按需创建：配置里没有 SteamVR 输出时不占用反馈端口）和 `new EngineHost(services)`；`host.Load(config)` 的警告写 stderr；`Engine.Faulted`（输出或发射器启动失败）打印到 stderr；`--route-all` 加的路由同样经 `EngineHost` 通知路由观察者。
- 控制台输出统一 UTF-8。输出语言由全局选项 `--lang <代码>`（`zh-CN` 或 `en-US`，可放在命令行任意位置）决定；不给时按系统界面语言：`CultureInfo.CurrentUICulture` 以 `zh` 开头用 `zh-CN`，否则 `en-US`。帮助/用法文字也随之切换（命令语法本身不翻译）。文案在 `Locales/zh-CN.json`/`en-US.json`，中文措辞与 App 保持一致。
- 本项目没有单独的测试项目；业务行为由 `Runtime.Tests` 与各适配器测试覆盖，这里应保持“薄”。
- 示例配置用新的配置格式（`receivers`/`transmitters`、端点的 `transceiver`、按条目的 `routes`）。`passthrough` 把 VMC（原始）输入原样转到输出，只预先路由了 `Root` 和各骨骼，其余消息（表情等）用 `--route-all` 一并转发；`steamvr-to-vmc`、`vmc-to-vmt`、`vmb-bridge` 的追踪器路由同样靠 `--route-all` 在运行时建立；`merge` 演示身体和手指分别来自两个 VMC 姿态输入、合并到一个 VMC 姿态输出。
