# Unity 发布包

本目录维护 Warudo Exporter 的 UPM 源码和安装器。Unity 2022 在角色工程中处理构建副本，Unity 2021.3.45f2 在独立的 Warudo SDK 0.14.5.1 工程中打包。普通导出不依赖面捕组件。参见[导出流程与诊断](io.dregg.vmb.face/README.md#warudo-exporter)和[跨组件设计](../../docs/warudo.md)。

## Unity 自定义包

运行 `./integrations/unity/BuildUnityPackage.ps1` 生成 `artifacts/unity/io.dregg.vmb.face-0.2.1.unitypackage`。默认使用 Unity 2021.3.45f2，可用 `-Unity` 指定编辑器路径。

双击安装包，点击 **Import**，等待 Unity 编译后选择 **Install**。也可通过 **Tools → VMB → Install FT Exporter** 安装。安装器将同版本 ZIP 解压至 `Packages/io.dregg.vmb.face`。安装器和 ZIP 两种安装方式只选一种。

### 升级与卸载

旧测试工程如有 `Assets/VmbFaceInstaller`，Unity 可能按 GUID 在旧位置更新脚本。要迁移到新目录，请在 Unity 中先移除旧安装器文件夹，等待编译完成后再导入新版。此操作保留 `Packages/io.dregg.vmb.face` 中的插件。

- **升级**　导入新版 `.unitypackage`，允许更新安装器脚本，选择 **Upgrade**。无需移除 Avatar 上的组件。同版本和更高版本保持原样。
- **卸载**　先从场景和 prefab 中移除 **VMB FT Exporter** 组件并保存，避免出现 Missing Script。再选择 **Tools → VMB → Uninstall FT Exporter**，确认后等待 Unity 完成编译。最后可删除 `Assets/VMB/FTInstaller`。如果菜单不存在，重新导入安装器即可。
- **临时备份**　升级时将旧包复制到工程的 `Temp/VmbFace-*/previous/`，在原目录更新文件。写入失败时自动回滚，升级成功或回滚成功后清理临时目录。若回滚也失败，请在关闭 Unity 前按 Console 提示复制旧包。卸载直接删除插件包。已有的 `VmbFaceBackups/` 保持原样。
- **开发安装**　目录联接和外部 UPM 依赖需沿用原安装方式管理。不要删除目录联接中的源码。

Pumkin 1.6.2 配合 uMod 时，直接将带 asmdef 的载体源码放在 Assets 下可能导致打包跳过脚本。请保留安装器选择的 Packages 路径。

### 升级测试包

运行 `./integrations/unity/BuildUnityPackage.ps1 -Test009` 生成仅供升级测试的 `0.0.9`。它使用当前源码，只修改安装器和 ZIP 中的版本号。请在未安装插件的项目中先安装测试包，再导入正式版。如果没有自动弹窗，使用 **Tools → VMB → Install FT Exporter** 触发版本检查。

## UPM 压缩包

在仓库根目录运行 `./integrations/unity/Build.ps1`。脚本从 `package.json` 读取包名和版本，生成 `artifacts/unity/io.dregg.vmb.face-0.2.1.zip`。

将压缩包解压到 Unity 工程的 `Packages/io.dregg.vmb.face/`，确认 `package.json` 直接位于该目录。若该目录是开发用的目录联接，请勿覆盖。具体操作见[自动导出和手动烘焙说明](io.dregg.vmb.face/README.md)。
