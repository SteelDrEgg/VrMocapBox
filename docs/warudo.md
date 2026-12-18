# Warudo 集成架构

Unity 导出器和 Warudo 接收器可以独立使用。前者负责将 Windows 上带 VRChat Avatar Descriptor 的 Humanoid 角色打包成 .warudo。后者读取角色的 Face Profile，把 [VMB 协议 v1](vmb-protocol.md) 的面捕帧转换为动画输入。

## 构建时的数据流

1. [Unity 导出器](../integrations/unity/io.dregg.vmb.face/README.md) 在 Unity 2022 中处理场景副本。安装受支持的 NDMF 时先构建副本，以便读取 Modular Avatar 等工具生成的参数。
2. 根节点没有启用 VMB FT Exporter 组件时，直接导出跳过面捕分析、Profile 和载体生成。这类角色加载时无需 VMB 插件。升级到 0.2.0 后，重新导出带面捕的角色需要显式启用该组件。
3. 组件的 Auto 模式优先使用已启用的 Native 配置，否则检查 VRCFT。两种配置并存时可显式指定一种。原生配置已启用但无效时报告错误，避免悄悄更换驱动方式。
4. Unity 2021 后台工程使用 Warudo SDK 0.14.5.1 迁移资产、合并 FX 与 Additive。启用面捕时还要核对最终绑定、嵌入并回读 Profile。没有有效目标时直接导出失败。

## Face Profile 契约

[共享校验器](../integrations/unity/io.dregg.vmb.face/Editor/Shared/FaceProfile.cs) 供导出器和接收器共用。Profile 描述角色能力，输入设备和网络协议独立于角色。Auto 只在导出时生效。

| version | mode | 目标字段 | 接收器行为 |
|---|---|---|---|
| 1 | 省略 | rules | 沿用旧版 Native 求值，旧角色和 JSON 无需转换 |
| 2 | native | rules | 按规则写 Animator Float 或指定 Mesh 的形态键 |
| 2 | vrcft | parameters | 将统一表情输入转换为声明的 Float 和 Binary 参数 |

每份配置使用一种目标字段，目标数为 1–2048。未知版本、模式不匹配、混用两类目标或目标重复都会导致校验失败。eyeBones 和 optionalEyeBones 保存眼骨限位。新导出的 v2 角色需要 Warudo 插件 0.2.0。Profile 升级不改变 VMB 的 OSC 地址或协议版本。

接收器优先读取角色内嵌的 ProfileJson，仅在缺少内嵌配置时读取所选外部 JSON。损坏的内嵌配置会报告错误，以免误用其他角色的绑定。切换角色、控制器或配置后重新绑定。

## 运行时的数据流

VMB 面捕帧 → Input Mapping → Mirror Tracking → 当前 Profile 的驱动器 → Animator、形态键和可选眼骨。

- **输入校准**随接收器场景保存，默认关闭。同一角色换设备时无需重导。Raw → Mapped 展示镜像前的值，即使全局关闭也能预览。
- **Native** 根据规则计算目标值。形态键使用相对路径定位渲染器，归一化结果乘 100。公式、集合权重和限幅见 [Native 规则](../integrations/unity/io.dregg.vmb.face/README.md#native-规则v1-和-v2)。
- **VRCFT** 从构建后的 Expression Parameters 记录支持的参数名、类型和默认值，再与最终 Animator 核对。接收器只写清单中的输入，由角色 FX 负责解码、平滑和组合修正。这里的 VRCFT 指角色使用的参数约定，VMB 的输入来源可以是其他设备。

首次绑定 VRCFT 角色时，接收器等 Animator 初始化后再跨一帧执行一次 `Animator.Rebind()`，避免 Warudo 加载角色后出现 Direct Blend Tree 输出异常。重新绑定会重置动画状态。同一 Animator 和控制器连续使用期间，重载 Profile、切换镜像和恢复数据流都不会再次触发。Native 路径跳过此步骤。

兼容范围限于本工具导出的角色。接收器不会扫描第三方 Animator 推测参数，也不完整模拟 VRChat 菜单和 Parameter Driver。依赖运行时切换的角色需要单独检查激活参数与 FX 初始状态。

## 构建与验证

- [Unity 包和安装器](../integrations/unity/README.md) 共用一份 ZIP，安装器将其嵌入脚本。
- [Warudo 插件](../integrations/warudo/VmbFaceTracking/README.md) 使用独立的 SDK 0.12.0 工程。该文档还记录帧提交、断流复位和测试命令。
- [发行流程](development.md#发行) 校验组件版本、共享源码、安装器和预构建文件。
