# VMB Face Profile Exporter

使用安装器安装，或将整个 `io.dregg.vmb.face` 目录复制到 Unity 工程的 `Packages/`。直接导出 Warudo 角色时无需添加组件。使用 Pumkin、分析面捕或手动烘焙时，在角色根节点选择 **Add Component → VMB → VMB FT Exporter**。导出后在 Warudo 的 VMB Face Tracking 资源选择角色，Mapping 应显示 `(embedded)`。

## Warudo Exporter

Windows 下在安装了 VRChat Avatars SDK 3.10.7 或更高版本的 Unity 2022 工程打开 **Tools → VMB → Warudo Exporter**。支持通过官方 SDK 后台生成 Humanoid 角色的 `.warudo`，无需 Pumkin。

1. 确认自动找到的 Unity 2021.3.45f2，或用 **Select Unity.exe** 指定路径。
2. 仅支持 **Warudo SDK 0.14.5.1**。建议点击 **Initialize from SDK ZIP** 直接选择官方原版 ZIP。也可以点击 **Initialize from SDK project** 选择完整解压且已关闭的工程根目录，须保留 `Library/PackageCache`。旧版专用工程请重新初始化。
3. 工具在 `%LOCALAPPDATA%\VMB\Warudo` 下新建独立副本，检查锁定的 Git 提交、Mod Tool 包版本和 Warudo Core 单文件指纹。仅从原 Library 提取对应的 Mod Tool 作为内嵌包。首次导出时 Unity 可能需要联网获取其他依赖，并自动创建导出设置。成功后 **Settings** 自动折叠，需要检查时展开并使用 **Check setup**。重新初始化会保留旧目录。
4. 保存源资源，关闭专用打包工程。将场景中带 VRChat 描述符的角色根节点拖入 **Avatar**，填写名称、作者和 **Version**（三段数字，默认 `1.0.0`）。可将 Project 中的 PNG 或 JPEG 贴图拖入 **Icon**，使用原图文件。切换角色会重置版本和图标。通过 **Output → Browse…** 选择目录，默认在“文档”下的 `Warudo Mods`，下次沿用上次选择。点击 **Export Warudo Mod**，同名文件需确认后才会在构建成功时替换。安装了受支持的 NDMF 时会在副本上构建一次，否则直接提取静态角色。仅检查迁移结果时可点击 **Advanced → Stage Warudo Task**。
5. 保持 Unity 2022 打开，避免触发源工程脚本重编译。Unity 2021 自动导入、合并 FX 和 Additive、校验面捕目标、烘焙并回读 Profile，最后调用 UMod。窗口显示当前阶段。点击 **View Unity 2021 log** 查看本次后台日志，**Show last successful export** 定位最近一次成功的文件。每个 SDK 工程在下次后台构建启动时清理旧日志和状态文件。导出成功后删除本次构建副本。复制到输出目录失败时，窗口会显示已验证的构建副本路径，该文件保留供手动恢复。后台进程超时为 30 分钟。
6. 源工程在阶段切换时检查取消请求，NDMF 执行期间需等到返回。后台运行时点击 **Cancel export** 可终止本次 Unity 2021。关闭窗口不会取消任务，重新打开可继续查看。源工程脚本重载或退出时会尝试终止后台任务。取消、超时或失败后，等后台退出再点击 **Export Warudo Mod** 重新导出。若提示工程占用，请先关闭占用专用副本的 Unity 或等待其他导出结束。
7. NDMF 和源端迁移错误请查看 Unity 2022 Console。后台启动、迁移校验、Profile 烘焙及 SDK 打包错误请查看本次 Unity 2021 日志。失败或取消不会更新最近成功的文件。

工具保留控制器的激活参数默认值。需要额外激活参数的角色请在运行时配置。Mustar 建议在 Warudo 插件中开启 **Eye Bone Tracking**。

任务存放在专用工程的 `Assets/VmbInput`。每次成功暂存都会替换整个目录，请勿在其中存放自己的文件。隐藏文件 `.vmb-task.json` 记录任务 ID、角色、控制器路径和子资源 ID、目标统计、依赖 GUID 与跳过的脚本。`.profile.json` 保存面捕配置。若 GUID 与专用工程其他资源冲突，暂存会报错并保留原任务。

请只使用可信源工程。导出会移除副本上的 MonoBehaviour，跳过普通脚本和 DLL。引用 UPM 版 lilToon 时，工具会将整个包（含编辑器脚本）复制到专用工程的 Packages，后续任务复用同版本包。不同版本请另行初始化工程。暂存阶段不合并 Additive，不修改面捕激活参数。

## Inspector 诊断

不依赖 Pumkin。仅分析或导出 JSON 时可以用 Package Manager 的 **Add package from disk**。Pumkin 1.6.2 打包会直接读取 `Packages/io.dregg.vmb.face/BuildIncluded` 下的脚本，指向外部目录的 file 依赖会引发 CS2001。请将包复制到项目 Packages 目录，或在 Windows 开发环境用目录联接指向仓库中的包目录。只保留一种安装方式。

目录联接与仓库共享文件。不要在 Unity 项目的包目录中删除或覆盖源码。

**Source** 统计源配置请求的参数和当前可绑定的形态键。点击 **Analyze** 可在 NDMF 1.15.3 及以上版本用临时副本进行构建，读取构建时生成的映射。没有可用的 NDMF 时仅刷新源配置。分析不会导出角色或替换手动 Bake 的输入。展开 **Warnings** 查看缺失输入或目标，展开 **Details and eye tracking** 查看跳过的未激活网格与视线状态。构建工具可能生成 Animator 参数，因此只在最终 prefab 检查 Float。

**Last Bake** 显示本次 Unity 会话中所有角色共用的最近一次烘焙报告。请核对时间和 prefab 路径。Embedded 表示已回读验证 Profile，完整打包结果仍需查看导出工具。手动选择外部 JSON 时只校验配置及嵌入内容，不检查目标绑定。

## 独立导出 JSON

**Analyze** 和 Pumkin 自动导出优先读取原生 FT。启用原生 FT 但没有有效目标时显示 `No valid FT mappings.`。仅在未启用原生 FT 时，检查 Expression Parameters、FX 和根 Animator。发现至少两个不同的已知 `FT/v2/` 参数时显示 `Legacy VRCFT detected. Unsupported.`，否则显示 `No face tracking detected.`。参数名仅用于推测，可能漏掉自定义命名。Pumkin 会继续导出模型，并在 Console 和 **Last Bake** 中记录跳过 Profile 的原因。

点击 **Export Profile** 即可重新分析并保存 Profile v1，默认文件名取自角色名，无需先点 Analyze。该按钮需要 VRChat Avatars SDK 3.10.7 或更新版本。没有有效目标时不会写入文件。

在 Warudo 的 **Face Profile** 下打开配置文件夹，将 JSON 保存到该目录后选择它。角色已有内嵌 Profile 时，Warudo 优先使用内嵌配置。独立导出保留 Descriptor 请求的 Animator 参数，无法核对最终角色中的 FX 和 Mesh 路径。导出工具若重命名或移除了目标，需检查 Warudo 绑定报告。

## Pumkin 自动导出

1. 启用 VRChat Avatar Descriptor 原生面捕。Inspector 显示请求的 Animator 参数数、当前可绑定的形态键数及眼骨状态。修改模型后可点 **Analyze**。最终数量取决于构建后的角色。
2. 需要 Animator 参数时可点击 **Enable FX Assignment**，开启 Pumkin 的 **Assign FX Controller to Avatar Animator**。关闭表情重命名，正常导出。**无需点击 Bake Profile**。未挂载根组件时跳过。自动流程只写导出副本，不修改场景中的原角色。
3. 在 Console 检查 `[VMB] Exported` 和 Pumkin 构建结果。工程根目录 `VmbProfiles/<角色对象名>.json` 为备用配置，同名 .txt 记录缺失或跳过的目标。相同名称再次导出会覆盖原文件。

默认跳过未激活的 Mesh。角色依赖运行时激活的网格时，可在组件勾选 **Include Inactive Meshes**。实测 Unity 2022.3.22f1、VRChat Avatars SDK 3.10.7、NDMF 1.15.3 和 Pumkin 1.6.2。

## 官方 SDK 手动烘焙

1. 准备好 Mod 目录下的 `Character.prefab`，保存并退出 Prefab 编辑模式。建议先保存工程，首次烘焙会触发 Unity 脚本编译。
2. 在组件点击 **Bake Profile**（有 VRChat SDK 时位于 **Advanced**），选择 Assets 下直接包含 Character.prefab 的目录。有原生 Descriptor 时，按源角色的相对 Mesh 路径与目标 Prefab 核对参数和形态键。检查 Console 中的跳过项再确认。没有可用的 Descriptor 时，选择已有的 VMB Profile v1 JSON，此路径校验配置格式，目标匹配由 Warudo 检查。
3. 等待 Console 出现 `[VMB] Baked profile into` 后再用官方 SDK 打包。保留同目录下的 `VmbProfile_<Prefab GUID>.cs` 和 .meta。再次烘焙会更新目标 Prefab 上的同一组件。移除源组件不会撤销已经写入的副本。
4. 在 Unity 2021.3.45f2 的官方 SDK 工程中，无需 Pumkin、NDMF 或 VRChat SDK 即可使用 JSON 路径。其他 Editor 工具可调用 `VrMocapBox.Integrations.ManualBake.Bake("Assets/MyMod", json)`。第一次生成脚本时异步完成，不可紧接调用就开始打包。

## 提取时机

- 在 Pumkin 导出会话的 NDMF Transforming 阶段，排在 Modular Avatar 之后、Pumkin 之前。记录原生 Descriptor 的行为、集合与渲染器引用。Pumkin 随后可能在同阶段移除 Descriptor。
- 在 Optimizing 阶段取得渲染器的相对路径。在 Pumkin 后处理结束并同步导入 Character.prefab 时核对最终 Animator Float、Mesh 和形态键。仅保留有效绑定。依赖 Pumkin 的会话标记、插件名与保存顺序，升级后需复测。
- Profile 写入导出副本并在工程根目录留档。编辑器程序集与 Warudo 接收器共用 Editor/Shared 中的纯 C# 源码，运行时不依赖 VRChat SDK。

## Profile v1

每份配置最多 2048 条规则、1 MiB。每条规则有唯一的目标，省略 mesh 表示 Animator Float，指定相对路径表示形态键，点号表示根 Mesh。形态键按归一化数值乘 100 写入。

- 每项从 VMB 键取值，缺失时取零。direction 为 ±1 时提取有符号视线或瞳孔的一侧，限制为 0 到 1。随后按 invert 计算 1 减输入，再乘 weight。
- combine 缺省时求和，也支持 Max、Min 和 Multiply。合并后加 offset，按可选 min、max 限幅。断流按全零输入求值，包括反转。普通转发限制在 0 到 1，自定义转发保留 −1 到 1。
- Forward to Animator 的 Custom 公式支持十进制常量、原生面捕输入、括号、负号、加减乘除和嵌套的 `abs(x)`、`min(a,b)`、`max(a,b)`、`clamp(x,lo,hi)`。例如 `clamp(max(MouthCornerPullLeft, MouthCornerPullRight) * (1 - JawOpen), 0, 1)`。输入名称区分大小写。
- Unity 将公式编译为后缀运算序列 program。每个 input 按顺序消耗一个 term。接收器加载时检查操作、输入数和栈深，运行时复用计算栈。单条公式最多 1024 字符、256 个词法单元、256 条指令和 32 层栈，全角色最多 2048 条指令。断流时恢复所有输入取零时的结果。除零或非有限中间结果按零处理，这一边界行为尚未与 VRChat 客户端对照。
- VMB 的面捕帧不含 Voice 和 Viseme_*。引用这些输入的公式整条跳过并记录诊断。不会重现 VRChat 菜单、校准或 Animator 状态触发的集合切换。
- 直接映射读取前 16 个指定 Mesh。按同名形态键分别绑定，取倍率和集合权重作用后的最大贡献。Apply Blend Set Weight 按每帧追踪输入覆盖集合初始权重，初始为零也能激活。重复的有效权重规则保留第一条并报告。
- Apply to Blendshape 与普通映射取最大贡献，再应用 Limit Blendshape 下限和上限。可选集合权重 w 将下限缩放为 w × min，上限缩放为 1 − w × (1 − max)。上下限冲突时上限优先。这些冲突和插值策略尚未与 VRChat 客户端逐帧核对。动态规则展开到各 Mesh 的 program，仍受上述指令限制。
- Eye Look 开启时，Bone Rotation 和 Both 按相对正视的四个角度近似驱动 Humanoid 眼骨，左右取较小值。Face Tracking 默认交给映射和 Animator，有效限位保存在 optionalEyeBones。若视线失效，在 Warudo 接收器中把 Eye Bone Tracking 设为 On 即可。Bone Rotation 跳过集合中的 EyeLook 方向映射，传统眼皮骨骼或形态键模式跳过集合的 EyeClosed 映射。上述筛选不移除转发参数。

## 回归

在独立测试工程中将 Tests~/ProfileSmoke.cs 临时复制到本包 Editor 目录，使用 Unity 批处理参数 `-executeMethod VrMocapBox.Integrations.ProfileSmoke.Run` 检查双 Mesh、集合和单项倍率、缺失目标及不支持的行为。完成后移出该测试脚本。接收器测试项目支持 `--profile <JSON路径>`，验证序列化结果及输入键名。
