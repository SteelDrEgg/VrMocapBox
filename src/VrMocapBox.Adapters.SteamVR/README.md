# VrMocapBox.Adapters.SteamVR

从运行中的 SteamVR（OpenVR）读取设备位姿的**源**（Kind `steamvr`，仅源），以及供其他项目复用的、进程级共享的 OpenVR 连接。内含随仓库原样放入的 Valve OpenVR 绑定（`OpenVR/`，说明见 [OpenVR/README.txt](OpenVR/README.txt)）。

## 职责 / 不负责

| 职责 | 不负责 |
|---|---|
| `SteamVrSource`：轮询设备位姿 → 追踪器类型（每个设备序列号一个条目，含速度），转换到 Unity 左手系 | 向 SteamVR 输出虚拟追踪器——在 `Adapters.Vmt` |
| `OpenVrSharedCore` / `OpenVrRuntime`：进程级引用计数的 OpenVR 连接（以后台应用身份连接，绝不拉起 SteamVR） | 房间矩阵的下发、驱动安装——`Adapters.Vmt`（它通过 `IOpenVrRuntime` 复用这里的连接） |
| `IOpenVrRuntime` 抽象：不暴露 Valve 类型，便于用假运行时测试 | 编辑 `steamvr.vrsettings`——`Adapters.Vmt` 的 `SteamVrSettingsEditor` |
| 位姿数学与过滤（`SteamVrMath`：矩阵→四元数、虚拟设备识别） | 路由、调度——`Core` |

## 依赖 / 禁止依赖

- 依赖：`Core`；第三方：`OpenVR/openvr_api.cs` 与 `openvr_api.dll`（vendored，tag v2.15.6）。
- **禁止**引用 `Osc`（不需要）、`Runtime`、`App`、`Cli`。其他适配器可以引用本项目（目前只有 `Adapters.Vmt`），本项目不得引用其他适配器。违反会被 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 拦截。
- `InternalsVisibleTo`：`VrMocapBox.Adapters.SteamVR.Tests`（测试 `OpenVrSharedCore` 内部）。

## 要改什么 → 看哪里

| 想改的事 | 文件 / 类型 |
|---|---|
| 轮询、重试、退出事件（`VREvent_Quit`/`DriverRequestedQuit`）、设备激活/停用、序列号复查 | `SteamVrSource.cs`（`Run`、`WaitRetry` 等） |
| 设置项（`rateHz`、`excludeVirtual`、`includeTrackingReferences`、`retryIntervalSeconds`）与取值范围 | `SteamVrSource.cs` 顶部 `SteamVrSettings`；界面字段 `SteamVrAdapterFactory.SettingsFields`（只暴露前两项；标签是 locale key，文字在 `Locales/*.json` 的 `steamvr.field.*`） |
| 哪些设备被过滤（Invalid/DisplayRedirect、TrackingReference、虚拟设备） | `SteamVrSource.cs` 的设备过滤逻辑；虚拟设备判定与名称/前缀常量 `SteamVrMath.cs`（`IsVirtualDevice`） |
| 矩阵 → 位姿/四元数（Shepperd 法）、`Ok/Lost` 判定、坐标转换调用 | `SteamVrMath.cs`（`MatrixToPose`、`MatrixToQuaternion`、`ToUnityPose`）；转换本体在 `Core.CoordinateConversion` |
| OpenVR 连接生命周期、引用计数、事件分发、全局锁 | `OpenVrSharedCore.cs`（含内部 `IOpenVrBackend`） |
| 新增一个 OpenVR 调用 | `SteamVrAbstractions.cs`（`IOpenVrRuntime`）→ `OpenVrRuntime.cs` → `OpenVrSharedCore.cs`（内部后端）；同时更新测试里的假运行时 |
| 升级 OpenVR SDK | 替换 `OpenVR/` 下文件并更新其 `README.txt`；`OpenVR/.editorconfig` 设 `generated_code=true`，csproj 有少量 `NoWarn` |
| 注册 | `SteamVrAdapterFactory.cs` 的 `SteamVrAdapters.Register` |

## 对外接口 / 约定

- `SteamVrAdapters.Register(registry)`，由 `Runtime` 的 `RuntimeAdapters.CreateRegistry` 调用。
- **设置**：`{ "rateHz": 60, "excludeVirtual": true, "includeTrackingReferences": false, "retryIntervalSeconds": 3 }`（`rateHz` 夹在 1–1000，重试间隔 0.01–60 秒）。
- **`IOpenVrRuntime`**：所有 OpenVR 调用都经由它。真实实现 `OpenVrRuntime` 以 `VRApplication_Background` 初始化（SteamVR 未运行时失败，不会拉起 SteamVR），位姿用 Standing 空间、预测 0 秒；每个实例至多持有共享连接的一个引用，最后一个释放时才 `Shutdown`，事件按持有者各一个队列扇出，所有 OpenVR 调用用同一把锁串行。
- **一个进程只允许一个使用真实运行时的 `SteamVrSource` 运行**：第二个 `Start()` 被拒绝，状态 Error「只能有一个 SteamVR 源」；第一个停止后可再启动；注入的测试运行时不受限。（连接本身是引用计数共享的，所以 `Adapters.Vmt` 的房间矩阵读取可以与源并存；限制只针对源。）
- **线程**：`SteamVrSource` 在专用线程中用 `HighResolutionTimer` 轮询；未初始化时按间隔重试，状态 Starting + "Waiting for SteamVR..."；缺 dll/未安装运行时 → Error 并以较慢间隔重试（未安装 ≥2 秒，缺 dll 10 秒）；线程内任何未预期异常只更新状态并重试，绝不逃逸/终止线程。`GetPoses` 抛异常 → Shutdown 并重连；`VREvent_Quit`/`DriverRequestedQuit` → `AcknowledgeQuit` + Shutdown，等待后重连；每 2 秒复查序列号。
- **条目**：追踪器类型，条目名是设备序列号（为空用 `device<index>`），显示名 = 型号（空则序列号），设备类别来自 OpenVR。每次轮询写入 `FrameStore<TrackerFrame>.Working` 后 `Publish()` 一次。`bPoseIsValid && Running_OK` → Ok，否则 Lost；位姿无效时沿用上一次有效位姿（无则单位位姿）并标 Lost。速度/角速度一并写入，经 `CoordinateConversion.OpenVrToUnity` 转为 Unity 左手系。
- **过滤**：TrackingReference 默认不含；`excludeVirtual` 时跳过 VMT/VMB 虚拟追踪器（`TrackingSystemName` 为 `VirtualMotionTracker`/`VrMocapBox` 或序列号前缀 `VMT_`/`VMB_`），避免回环。
- 测试：`tests/VrMocapBox.Adapters.SteamVR.Tests`（`SteamVrMathTests`、`SteamVrSourceTests` 用假运行时覆盖完整流水线/重试/退出重连、`OpenVrSharedCoreTests`）。真实 OpenVR 没有在无 SteamVR 环境下实测。
- 新增适配器的步骤见 [Core README](../VrMocapBox.Core/README.md#如何添加新的源输出完整步骤)。
