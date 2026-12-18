# VMB Face Tracking · Warudo

本目录维护 VMB 协议 v1 接收器、角色绑定和输入校准。插件 Mod 与开发用 [Playground](https://docs.warudo.app/docs/scripting/playground) 共用运行时代码。导出与接收之间的契约见 [Warudo 集成架构](../../../docs/warudo.md)。

## 插件 Mod

关闭 Warudo，备份场景。若已安装开发版，将 `Playground/VmbFaceTracking.cs` 移出 Playground。将 `VmbFaceTracking.warudo` 放入 Warudo 数据目录的 `Plugins`，重启后添加 VMB Face Tracking。插件和 Asset 沿用原 ID，两版不能同时安装。开发版的 UDP Probe 测试节点不随包发布。已有 `VmbFaceTracking/*.json` 可继续使用。

### 输入校准（0.2.0）

在 **Input Mapping** 分组的 **Input Mappings** 列表中添加需要调整的 UE 参数，打开 **Enable Input Mapping**。每项可独立关闭，配置随场景保存。**Raw → Mapped** 显示镜像前的原值和校准结果，缺少输入时显示「—」。只想监看时，保持全局开关关闭即可。

- 例如张嘴时 JawOpen 最大只到 0.7，可把 Source Max 设为 0.7，保留 Target Max 为 1。输入 0.35 就会输出 0.5，超过 0.7 时输出 1。
- 视线和归一化瞳孔可分别调整中心两侧的范围。正视时将当前读数填入 Source Center，Target Center 保持 0。Source Min 必须小于中心，Source Max 必须大于中心。视线端点允许超过 ±1。毫米单位的瞳孔直径不参与映射。
- 重复启用同一参数或输入范围无效时，该参数保留原值，预览栏显示原因。校准在 Mirror Tracking 之前执行，Native、VRCFT 与眼骨共用结果。

### 升级、卸载与重装

从早期测试版迁移时，先退出 Warudo，将 `Plugins/VmbReceiver.warudo` 或 `Playground/VmbReceiver.cs` 移出数据目录，再安装新版。将数据目录下的 `VmbReceiver` 文件夹改名为 `VmbFaceTracking`。若新目录已存在，先备份两边的 JSON，再合并并核对同名文件。

1. 保存场景并退出 Warudo。将场景和原插件备份到数据目录外。
2. 升级时用新版替换 `Plugins/VmbFaceTracking.warudo`。卸载时将这个文件移出 Plugins。保留数据目录下的 `VmbFaceTracking/*.json`。
3. 插件缺失期间避免覆盖保存含接收器的场景，否则可能丢失资源配置。重装时放回插件，启动 Warudo 并打开原场景，核对角色、镜像、眼骨模式和 Face Profile。

### 从源码构建

准备独立、已关闭的 Warudo SDK 0.12.0 工程，使用 Unity 2021.3.45f2。在本目录运行以下命令。

```powershell
./Build.ps1 -Sdk "$HOME/Warudo/VmbModBuild"
```

脚本写入工程内的 Assets/VmbFaceTracking 和 Assets/Editor/BuildReceiver.cs。输出位于工程的 Output/VmbFaceTracking.warudo，日志为 BuildReceiver.log。不要在角色制作工程或已复制 Playground 源码的工程运行。

升级测试可加 `-Test009`，将 Mod 和插件版本都设为 0.0.9。测试包使用当前源码和相同的输出路径，另存后去掉该参数重新构建正式包。

此版本 uMod 编译时引用合并版 UnityEngine，SDK 的 CharacterAsset.Animator 引用分模块的 UnityEngine.AnimationModule。构建器用 Unity 自带的 Mono.Cecil 临时调整 Library/ScriptAssemblies 中 Warudo.Plugins.Core 的编译引用，在 finally 中恢复。若 Unity 意外退出，请在专用工程重新生成 Library。插件运行时使用 JsonUtility 读取载体，通过 PersistentDataManager 访问外部配置。

`-EmbedProbe` 生成独立 ID 的 VmbEmbedTest.warudo，依赖专用测试角色和配置，仓库不提供测试角色。只安装在测试环境，观察 Player.log 中六次 Embedded PASS 后移走测试包。若同名 Mod 热更新后未出现插件注册日志，重启 Warudo 复核。

**Mirror Tracking** 默认关闭。开启后左右表情、下颌、舌头和双眼互换，水平视线反向。该设置随接收器保存，对内嵌和外部 Profile 均生效。Input Mapping 预览显示镜像前的数据。

## Playground 安装和使用

从仓库根目录用 PowerShell 执行以下命令。非默认安装可用 `-Data` 指向 Warudo 菜单打开的数据目录。

```powershell
$root = 'integrations/warudo/VmbFaceTracking'
& "$root/Install.ps1"
```

安装脚本将运行时代码合并到 `Playground/VmbFaceTracking.cs`，复制样例到 `VmbFaceTracking/EggSalt.json`，重复安装会更新这两个文件。自定义配置请另存为其他文件名。Playground 会一起重新编译其他脚本。不要同时安装相同 ID 的插件。

1. 在 Warudo 中加载通过 VMB Unity 包导出的角色。添加 **VMB Face Tracking** 资源，已有资源可直接复用。
2. 在 Target Character 选择角色。内嵌配置自动生效，Profile Status 显示 (embedded)。没有内嵌配置时，在 Face Profile 选择与角色匹配的 JSON。点击下方的 Open Profile Folder 可打开配置目录，编辑配置后点击 Reload Profile。配置错误或缺少目标时整份配置暂停驱动，接收和监视仍可用。
3. 开启 Enable Receiver，默认端口 39590。VMB 将面捕输入路由到 `vmb-face` 输出，同机发往 127.0.0.1，跨机发往 Warudo 主机的局域网 IPv4 地址。接收器监听所有 IPv4 网卡，协议没有认证，请仅在可信网络使用。一个端口只配一个发送端。
4. 顶部提示框只显示当前接收状态。在 Input Mapping 中选择参数后，Raw → Mapped 每 200 ms 刷新一次。关闭接收或删除资源会释放端口。
5. 保存自己的场景以保留角色和配置选择。配置文件单独存放，迁移场景时一并复制。

## 驱动与限制

在 Target Character 下用 **Eye Bone Tracking** 即时切换。Profile 跟随配置，On 额外驱动 Humanoid 双眼，Off 释放接收器对眼骨的控制。三种模式都保留 Animator 参数和形态键。设置随接收器保存，切换角色后仍然生效。

On 优先使用 eyeBones 或 optionalEyeBones。旧配置两者都缺失时采用水平 30°、垂直 25° 的默认限位，Profile Status 显示 Eye bones: default limits。缺少 Humanoid 双眼时只跳过眼骨，其他表情继续工作。

接收器兼容 v1 的 Native 规则和 [Unity 导出器](../../unity/io.dregg.vmb.face/README.md) 生成的 v2 配置。VRCFT 模式按 parameters 绑定 Animator Float 和 Bool，保留角色 FX 的解码逻辑。安装脚本保留用户另存的 JSON。

- [协议 v1](../../../docs/vmb-protocol.md) 的 OSC 消息可跨数据报。仅在 Face/End 提交，忽略 Head。首个 Hello 前正常接收，版本错误后等待版本 1。未提交的数据 250 ms 后丢弃。500 ms 无有效标量帧时复位已驱动的目标，收到下一帧自动恢复。
- 每帧重新计算。缺键不沿用旧值，对线性公式贡献为零。显式零在预览中显示为 0。协议仅在 End 携带序号，没有每个分片的编号，无法保证识别所有丢失或乱序。不要混发多个来源。
- [样例](Profiles/EggSalt.json) 中每个目标的值为 offset 加各项加权和。offset 默认 0，也是断流中性值。weight 默认 1。direction 默认 0 保留符号，1 或 -1 取对应方向并限制到 0–1。例如 EyeLeftX 为负时用 -1 提取左眼向外。JawLeft 已是独立通道。
- 无 mesh 的规则写角色 Animator 的 Float。带 mesh 的规则按 Animator 下的相对路径查找 SkinnedMeshRenderer，权重乘 100。使用 OnPostUpdate 写 Animator，OnPostLateUpdate 写形态键。其他后执行的同键驱动仍可能覆盖，请避免重复配置同一目标。
- 只接管 Animator 已声明的 Bool。视线、闭眼、眯眼或睁大通道激活 `UserEyeTracking`，眉毛、口鼻等非眼部 UE 通道激活 `UserFaceTracking`。显式零有效，只有瞳孔数据时不激活。无对应输入、断流或解除绑定时恢复接管前的值。通道存在仅用于近似可用性，无法判断设备置信度或 VRChat 权限。
- EggSalt 样例覆盖张嘴、下颌左移、左右微笑轴、双眼眼睑和眯眼、水平及垂直视线、瞳孔收缩。可选的 eyeBones 使用水平和垂直视线的反正切角度，在 OnPostLateUpdate 对归一化 Humanoid 眼骨设置局部旋转。左右独立，以绑定时的旋转为中心，缺失双轴或断流时释放并回正。若其他模型的 FX 已经转动眼骨，可省略 eyeBones。其他模型需另备匹配配置。原有 VMB UDP Probe 仅用于独立诊断，不参与面捕。

## 构建和复测

使用独立的 Warudo SDK 0.12.0 Modding Project 和 Unity 2021.3.45f2。SDK、模型和工程缓存留在仓库外。源码单向复制。普通 Playground 安装不需要 Unity。

```powershell
$sdk = "$HOME/Warudo/VmbFaceTrackingSDK"
& "$root/Install.ps1" -Sdk $sdk -Smoke
$unity = 'C:/Program Files/Unity/Hub/Editor/2021.3.45f2/Editor/Unity.exe'
$build = Start-Process $unity -WindowStyle Hidden -Wait -PassThru -ArgumentList "-batchmode -quit -projectPath `"$sdk`" -logFile `"$sdk/Compile.log`""
if ($build.ExitCode -ne 0) { throw "检查 $sdk/Compile.log" }

# 使用项目自身的 VmbFaceOutput、VmbFramer、OscBundleBuilder，无需 Unity。
dotnet run --project "$root/Tests/ReceiverTests.csproj"
# 可选。向指定的独立本机测试端口发送动作、错误版本、稀疏帧、断流和恢复序列。
dotnet run --project "$root/Tests/ReceiverTests.csproj" -- --send 39591
```

### 内嵌配置与诊断

角色根节点上的 `VmbFaceTracking` 或手动生成的 `VmbProfile_*` 组件通过 `ProfileJson` 提供配置。接收器优先读取内嵌数据，缺失时读取外部 JSON。内嵌数据损坏时会报告错误。切换角色、Animator、控制器或配置文件，以及手动重载时会重新解析。

开发用的 [场景测试](AssetSmoke.cs)、[眼骨测试](EyeProbe.cs) 和 [内嵌配置测试](EmbedProbe.cs) 依赖特定角色或测试场景。仅在独立测试环境中使用。普通插件不会创建测试场景或记录面捕数值。
