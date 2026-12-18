# 开发指南

## 构建与测试

需要 .NET 10 SDK。

```powershell
dotnet build VrMocapBox.slnx
dotnet test VrMocapBox.slnx
dotnet run --project src/VrMocapBox.App                    # 图形界面
dotnet run --project src/VrMocapBox.App -- --smoke-test    # 冒烟测试
dotnet run --project src/VrMocapBox.App -- --screenshots docs/screenshots   # 重新生成文档截图
.\build.ps1                                                # 测试 + 发布到 artifacts\win-x64
```

`build.ps1` 的可选参数：`-FrameworkDependent`（依赖本机的 .NET 10 运行时，体积小）、`-SkipTests`、`-Runtime`、`-Configuration`。

## 模块地图

每个项目目录下都有 `README.md`，写明职责、依赖规则和“要改什么 → 看哪里”。找代码从那里开始。

| 项目 | 职责 |
|---|---|
| [`VrMocapBox.Core`](../src/VrMocapBox.Core/README.md) | 数据类型与帧、`FrameStore`、路由表、引擎、配置方案；扩展点（`IAdapterFactory`、`IReceiver`/`ITransmitter`/`IProtocol` 等）定义在这里 |
| [`VrMocapBox.Osc`](../src/VrMocapBox.Osc/README.md) | OSC 编解码、bundle 打包、UDP 收发 |
| [`VrMocapBox.OscTransport`](../src/VrMocapBox.OscTransport/README.md) | OSC 协议通用的接收器和发射器：一个端口多个输入、一个目标多个输出、每帧收尾、条目冲突检测 |
| [`VrMocapBox.Adapters.Vmc`](../src/VrMocapBox.Adapters.Vmc/README.md) | VMC 输入和输出（`vmc`、`vmc-tracker`、`vmc-pose`、`vmc-face`），只用官方协议 |
| [`VrMocapBox.Adapters.Vmb`](../src/VrMocapBox.Adapters.Vmb/README.md) | VMB 协议的输入和输出（`vmb-tracker`、`vmb-pose`、`vmb-face`） |
| [`VrMocapBox.Adapters.SteamVR`](../src/VrMocapBox.Adapters.SteamVR/README.md) | SteamVR（OpenVR）输入，共享的 OpenVR 连接 |
| [`VrMocapBox.Adapters.Vmt`](../src/VrMocapBox.Adapters.Vmt/README.md) | SteamVR 输出（VMB 驱动的虚拟追踪器）、驱动安装、`steamvr.vrsettings` 编辑 |
| [`VrMocapBox.Adapters.IFacialMocap`](../src/VrMocapBox.Adapters.IFacialMocap/README.md) | iFacialMocap 面捕输入和输出 |
| [`VrMocapBox.Adapters.PaperTracker`](../src/VrMocapBox.Adapters.PaperTracker/README.md) | PaperTracker 面捕输入 |
| [`VrMocapBox.Adapters.VrChat`](../src/VrMocapBox.Adapters.VrChat/README.md) | VRChat 原生 OSC 格式：VRCFT 面捕输入 |
| [`VrMocapBox.Runtime`](../src/VrMocapBox.Runtime/README.md) | 和界面无关的应用逻辑：适配器注册、`EngineHost`、配置会话、路由 / 收发器 / VMT 服务、设置校验 |
| [`VrMocapBox.App`](../src/VrMocapBox.App/README.md) | Avalonia 图形界面，只做展示 |
| [`VrMocapBox.Cli`](../src/VrMocapBox.Cli/README.md) | 命令行 `vrmocapbox-cli` |

## 分层

```
            App                Cli
             └──────┬───────────┘
                    ▼
                 Runtime                       唯一知道“有哪些适配器”的地方
                    │
                    ▼
   Adapters.Vmc  Adapters.Vmb                  多类型协议，挂在接收器 / 发射器上
          └──────┬──────┘
                 ▼
            OscTransport

   Adapters.SteamVR ◄── Adapters.Vmt           自带收发
   Adapters.IFacialMocap  Adapters.PaperTracker  Adapters.VrChat

                 ▼ 所有适配器只引用这两个叶子中需要的
            Core        Osc                    互不引用
```

- 引用只能自上而下。`Core` 和 `Osc` 互不引用，也不引用任何其他项目。
- `OscTransport` 只引用 `Core`、`Osc`。
- 适配器只引用 `Core`、`Osc`、`OscTransport` 中需要的，并且互不引用；唯一的例外是 `Adapters.Vmt` 复用 `Adapters.SteamVR` 的 OpenVR 连接。
- `Runtime` 不引用 `App`、`Cli`，也不引用 Avalonia、CommunityToolkit 等界面包。`App`、`Cli` 会直接用到 `Adapters.Vmt`、`Adapters.SteamVR` 的少数类型（设置对话框、`vrsettings`/`driver` 命令）。

这些规则由 `tests/VrMocapBox.Runtime.Tests/ArchitectureTests.cs` 在 `dotnet test` 中检查。

## 新增一种输入或输出

完整步骤见 [Core README](../src/VrMocapBox.Core/README.md#如何添加新的源输出完整步骤)。有两种写法：

- **自带收发**（单一类型的协议，或者不走网络）：参考 `Adapters.SteamVR`（输入）和 `Adapters.Vmt`（输出）。
- **挂在接收器 / 发射器上**（一个协议承载多种类型）：参考 `Adapters.Vmc`。

新端点不写界面代码也能用：详情页根据设置字段的描述自动生成。需要专门的界面时，在 `App` 里加一个界面模块（见 [App README](../src/VrMocapBox.App/README.md)）。

## 多语言

界面和命令行的文字都放在各项目的 `Locales/<语言>.json` 里：扁平 JSON，必须有 `_language` 键；key 形如 `vmc.field.port`，前缀是项目名。文件以嵌入资源打包，运行时由 `Core` 的 `Loc` 按语言查找。

- 现有语言是 `zh-CN` 和 `en-US`，两个文件的 key 必须完全一致（`LocaleFilesTests` 检查）。
- 代码里的文字一律通过各项目的 `L.T/F/N` 或 XAML 的 `{l:Tr key}` 取用，不要写死。
- 数据不翻译：骨骼名、OSC 地址、设备序列号保持原样。

## 文档放在哪里

| 内容 | 位置 |
|---|---|
| 用户怎样使用 | `docs/usage.md`（上手和场景）、`docs/reference.md`（完整参考） |
| 跨模块的设计、VrMocapBox 自己定的协议 | `docs/design.md`、`docs/vmb-protocol.md` |
| 进度、待核对和待定的事项 | `docs/roadmap.md` |
| 一个项目的职责、依赖、约定 | 这个项目的 `README.md` |
| 对外部程序或协议的调查、抓包记录 | 对应适配器目录下的 `<名字>.md`，例如 `Adapters.VrChat/VRCFT.md`、`Adapters.PaperTracker/PaperTracker.md`、`Adapters.Vmt/VMT.md` |

同一件事只写在一个地方，其他地方链接过去。

## 约定

适用于人和 AI：

- **文档跟着代码走**：改动一个项目的职责、公开接口、扩展点或文件布局时，在**同一次改动**里更新它的 `README.md`，尤其是“要改什么 → 看哪里”表。新项目必须带 `README.md`（测试会检查）。设计变了就改 `design.md`，事项有了结论就从 `roadmap.md` 删掉。
- **遵守分层**：不要为了省事加违反上面规则的项目引用。
- **改行为就补测试**：`dotnet build` 不引入新警告，`dotnet test` 必须全部通过。
- 代码注释和 XML 注释用英文；换行用 LF。
- 不使用 `CLAUDE.md` / `AGENTS.md`，给 AI 的指引就是各项目的 README 和 `docs/`。

## 提交信息

采用 [Conventional Commits](https://www.conventionalcommits.org/)。发布时的 changelog 由 git-cliff 从提交信息生成，所以 type 决定一条提交会不会出现在 changelog 里、出现在哪一组。

```
<type>(<scope>)!: <summary>

[body]

[BREAKING CHANGE: <说明>]
```

- **summary**：英文祈使句，小写开头，不加句号，不超过 72 字符。例如 `feat(vmc): add Perfect Sync face output`。
- **scope**：可选，填项目或适配器的短名：`core`、`runtime`、`app`、`cli`、`osc`、`osc-transport`、`vmc`、`vmb`、`vmt`、`steamvr`、`vrchat`、`ifacialmocap`、`papertracker`。改动跨多个模块时省略。
- **`!`** 或 `BREAKING CHANGE:` 脚注：不兼容的变更（协议、配置格式、公开接口），在 changelog 里单独列出。
- **body**：可选，说明为什么改，不重复 diff 里能看到的内容。

| type | 用途 | changelog 分组 |
|---|---|---|
| `feat` | 新功能、新的输入或输出 | Added |
| `fix` | 修复 bug | Fixed |
| `perf` | 性能改进 | Changed |
| `refactor` | 重构，行为不变 | Changed |
| `deps` | 升级或替换依赖 | Dependencies |
| `docs` | 文档、README、roadmap | 不出现 |
| `test` | 测试 | 不出现 |
| `build` | 构建脚本、项目文件 | 不出现 |
| `ci` | GitHub Actions 工作流 | 不出现 |
| `chore` | 其他杂项 | 不出现 |

功能分支里的每个提交都按上面的规则写。合并时保留 `Merge <分支>: <说明>` 形式的 merge 提交；生成 changelog 时会跳过 merge 提交，避免同一项改动出现两次。

采用这套规范之前的提交（`v0.0.1-alpha` 及之后几次）不改写历史，由 git-cliff 配置里的兜底规则按开头的动词（`Add`、`Fix`、`Upgrade` 等）归组。

## 发行

GitHub Release 推荐使用 `release-YYYY.MM.DD.N`，月、日补零，当日序号从 1 开始。仍支持旧格式 `release-YYYY.MM.N`，月内序号无需补零。两种格式按各段数字比较，例如 `release-2026.12.18` < `release-2026.12.18.1` < `release-2026.12.19.1`。旧 `v*` 标签只用于历史记录。推送合法的新发行标签会**直接公开正式版**。当前流程不处理预发布标签。日常 push 和 PR 运行 [CI](../.github/workflows/ci.yml)，产物带 `-dev`，无需 Unity。

### 准备组件

在仓库根目录使用 PowerShell 7.4+。只更新发生变化的组件，保持其余预构建文件原样。重新导出 ZIP 也会改变文件哈希。

- **VMB**　同步修改 [Directory.Build.props](../Directory.Build.props) 的 `VersionPrefix` 和 [release.json](../release.json) 的 `components.vmb.version`。源码、内置驱动和本体构建配置变化时递增版本。用 `./build.ps1 -Official` 验证正式版。
- **Warudo**　同步修改 `VmbFaceTracking.cs` 的 Version 和 `BuildReceiver.cs` 的 ModVersion，按照 [Mod 构建说明](../integrations/warudo/VmbFaceTracking/README.md) 使用独立 SDK 工程。
- **Unity**　修改 `integrations/unity/io.dregg.vmb.face/package.json` 的 version。按 [Unity 构建说明](../integrations/unity/README.md) 导出安装器和 ZIP。
- **共享代码**　修改两个组件共用的 Editor/Shared 源码时，核对双方构建输入并同步更新产物。0.2.0 的清单使用 `faceProfile = 2` 和 `vmbProtocol = 1`。接收器仍兼容 v1 角色和外部 JSON。

以下示例同时更新两个本地组件。单独更新时只运行对应构建命令，并只传对应的入库参数。禁止使用测试包或探针。

```powershell
$sdk = "$HOME/Warudo/VmbModBuild"
./integrations/warudo/VmbFaceTracking/Build.ps1 -Sdk $sdk
./integrations/unity/BuildUnityPackage.ps1

# 用上面的原始产物实机验收，验收后不再重建
./scripts/Prebuilt.ps1 -WarudoSdk $sdk -StageUnity
```

[Prebuilt.ps1](../scripts/Prebuilt.ps1) 将验收产物复制到 `prebuilt/`，写入版本和 SHA-256。无参数执行仅校验。Steam Workshop 单独手动上传同一份 Mod，首次取得物品 ID 后填入 `components.warudo.workshopId`，下载表会自动增加订阅链接。

### 发布前检查

1. 运行 `./scripts/Prebuilt.ps1` 和 `./build.ps1`。确认源码、清单和预构建文件均已提交，主分支 CI 通过。
2. 用 `git-cliff --unreleased` 预览说明。使用 `fix(warudo): ...`、`feat(unity): ...` 等提交范围区分组件。
3. 确认目标提交和发行序号后创建标签，例如 `git tag release-2026.12.18.1`，再执行 `git push origin release-2026.12.18.1`。等待本次发布结束再推送下一个标签。
4. [Release 工作流](../.github/workflows/release.yml) 对比上次正式发行。首次或本体升级时构建正式 ZIP，否则下载上次的 ZIP 并与 GitHub 提供的附件摘要核对 SHA-256。复用失败会中止，避免同版本重新构建。FT 直接使用仓库内的验收文件。检查 GitHub 下载表和四个附件，并检查 Workshop 订阅安装。

仅在本地预览首次发行时，可在正式构建后运行以下命令。输出目录须不存在，示例不会推送标签或发布。

```powershell
./scripts/PrepareRelease.ps1 -Tag release-2026.12.18.1 -Repository SteelDrEgg/VrMocapBox -UseLocalBuild
```
