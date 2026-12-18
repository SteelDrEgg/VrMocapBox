# 在 Warudo 中使用 VRChat 原生面捕

VMB FT Exporter 从角色的 VRChat Avatar Descriptor 提取面捕规则，生成 Face Profile。Warudo 中的 VMB Face Tracking 根据这些规则把 VMB 发来的表情和视线写入角色的 Animator、形态键和眼骨。角色原有的 FX 控制器可以继续处理表情联动。

**已有内嵌 Profile 的 `.warudo` 角色？** 直接跳到[连接 Warudo](#连接-warudo)。只需制作角色的人安装 Unity 导出器。

## 准备角色

从 [Unity 安装包](../prebuilt/io.dregg.vmb.face.unitypackage) 下载原始文件，在角色工程中导入。等待编译完成，选择 **Install**。如果没有弹窗，打开 **Tools → VMB → Install FT Exporter**。安装、升级和卸载详见 [Unity 包说明](../integrations/unity/README.md)。

### Unity 直接导出（推荐）

在 Windows 上使用 Unity 2022 打开装有 VRChat Avatars SDK 3.10.7 或更高版本的工程。确认角色为 Humanoid，已按作者说明安装原生面捕及其依赖。此路径无需 Pumkin，也无需给角色添加组件。

1. 打开 **Tools → VMB → Warudo Exporter**，确认 Unity 2021.3.45f2 的路径。首次使用时选择 **Initialize from SDK ZIP**，打开官方 Warudo SDK 0.14.5.1 原版 ZIP。工具会创建独立的打包工程。
2. 将场景中的角色根节点拖入 **Avatar**，填写名称、作者和版本，按需选择图标和输出目录。保存源资源后点击 **Export Warudo Mod**。等待后台构建完成，期间保持 Unity 2022 打开。
3. 点击 **Show last successful export** 找到生成的 `.warudo` 文件，放入 Warudo 数据目录的 `Characters` 文件夹，然后[连接 Warudo](#连接-warudo)。

首次导出可能需要联网下载依赖。初始化、构建日志和失败恢复详见[导出器说明](../integrations/unity/io.dregg.vmb.face/README.md#warudo-exporter)。

### Pumkin 自动导出

使用这条路径时，在角色根节点添加 **VMB FT Exporter**。

1. 确认模型使用 VRChat 原生面捕。若安装器在构建时才生成配置，点击 **Analyze** 检查构建副本。源角色的 **Source** 统计可能为空。
2. 若配置依赖 Animator 参数，在 Pumkin 中开启 **Assign FX Controller to Avatar Animator**。保留原有形态键名称。
3. 正常导出，无需点击 **Bake Profile**。核对 **Last Bake** 的角色路径与结果。`Embedded` 表示已回读内嵌配置，最终打包结果以 Pumkin 为准。

已测试 VRChat Avatars SDK 3.10.7、NDMF 1.15.3 和 Pumkin 1.6.2。移除根组件即可跳过后续自动嵌入。

### Warudo 官方 SDK 手动烘焙（实验性）

在角色根节点添加 **VMB FT Exporter**，通过组件面板执行以下操作。

1. 准备好 Mod 目录下的 `Character.prefab`，保存并退出 Prefab 编辑模式。若 SDK 工程没有原生 Descriptor，先在 VRChat 工程中通过 **Export Profile** 保存该角色的 JSON。
2. 点击 **Bake Profile**，选择直接包含 `Character.prefab` 的目录。安装了 VRChat SDK 时，按钮位于 **Advanced**。按提示选择 JSON 或核对源角色与目标 prefab 的绑定。
3. 首次烘焙会触发脚本编译。等 Console 出现 `[VMB] Baked profile into` 后，再用官方 SDK 打包。保留 Mod 目录中的 `VmbProfile_<GUID>.cs` 和对应的 `.meta`。

此路径可独立于 Pumkin 使用。已验证烘焙和打包流程，完整 Humanoid 角色及多个手动烘焙的 Mod 同时加载仍待验证。详见[导出器说明](../integrations/unity/io.dregg.vmb.face/README.md)。

## 连接 Warudo

1. 在 [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3857134932) 订阅插件，或退出 Warudo 后将 [VmbFaceTracking.warudo](../prebuilt/VmbFaceTracking.warudo) 放入 Warudo 数据目录的 `Plugins`。只安装一份。
2. 打开 Warudo，加载角色，添加 **VMB Face Tracking** 资源，在 **Target Character** 选择角色。无需创建 VMC 蓝图。**Profile Status** 显示 `Ready` 和目标数时，绑定成功。`(embedded)` 表示正在使用内嵌配置。
3. 启用 **Enable Receiver**。在 VrMocapBox 中[配置面捕输入](usage.md#转发面捕)，添加 **VMB 面捕**输出（`vmb-face`），将输入路由到该输出。同机目标为 `127.0.0.1:39590`，跨机请填写 Warudo 所在电脑的局域网地址。接收器监听所有 IPv4 网卡，请在可信网络中使用。
4. 分别测试张嘴、单眼眨眼和左右视线。需要交换左右时开启 **Mirror Tracking**。保存 Warudo 场景。

### 使用外部 Profile

没有内嵌配置时，点击 **Open Profile Folder**，把与当前角色匹配的 Profile v1 JSON 放入 `VmbFaceTracking` 目录，在 **Face Profile** 中选择它。修改文件后点击 **Reload Profile**。迁移场景时请一并复制 JSON。

内嵌配置优先。内嵌内容损坏时插件会报告错误，此时需重新导出角色。升级与卸载见 [Warudo 插件说明](../integrations/warudo/VmbFaceTracking/README.md#升级卸载与重装)。

## 排查问题

| 现象 | 检查方法 |
|---|---|
| Analyze 显示 `Legacy VRCFT detected. Unsupported.` | 确认模型是否提供原生 FT 版本。传统 VRCFT 模型的参数映射不受支持。VRCFT 仍可作为 VMB 的面捕输入。 |
| 接收器没有数据 | 核对输出类型、路由和端口，检查是否有其他接收器占用同一端口。在 **Input Mapping** 分组添加要检查的参数，查看 **Raw → Mapped**。监看时可以关闭映射。 |
| 有数据但表情不动 | 查看 **Profile Status**。导出器保留模型参数默认值。Hash 需要将两个 Float 参数 `EyeTrackingActive`、`LipTrackingActive` 都设为 `1`。核对 FX 控制器、网格路径和形态键名称，检查其他蓝图是否覆盖同一目标。 |
| 眨眼正常但眼球不转 | 将 **Eye Bone Tracking** 从 **Profile** 改为 **On**，确认角色具备 Humanoid 双眼。若视线幅度过大或重复转动，改回 **Profile** 或选择 **Off**。 |
| 表情和 VRChat 内不同 | 使用模型默认值或已烘焙的校准。Warudo 不运行 VRChat 的交互校准流程，部分权重和重叠规则的计算结果也可能不同。 |
