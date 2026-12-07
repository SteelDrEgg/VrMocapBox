# PaperTracker 输出扩展：探索记录

PaperTracker 没有公开的协议文档。本文记录对 PaperTracker 8.0.0.1543（Windows）的抓包、程序内字符串和观察结果，供以后维护 `Adapters.PaperTracker` 参考。适配器本身的约定见 [README.md](README.md)。

## 安装与配置文件

- 程序：`%LOCALAPPDATA%\Programs\Paper_Tracker\PaperTracker.exe`（Qt 6）。主窗口不接受模拟点击，界面上的切换需要手动操作。
- 用户配置：`%APPDATA%\PaperTracker\PaperTracker\config.ini`，输出扩展在 `[OutputExtension]` 段：
  - `profileOrder` 列出各输出配置；每个配置分 `<名字>__face` 和 `<名字>__eye` 两部分。
  - 每部分有 `enabled`、`host`、`port`（默认 9100）、`prefix`（默认 `/papertracker`）、`sendMode`（`plain` / `sync`）、`fps`（默认 60）、`parameterJsonPath`、`selectedParameterIds`（如 `face.basic.jawOpen`、`eye.basic.EyeLidLeft`）、`parameterMappings`（Qt 序列化的"源参数 → OSC 地址"表）。
  - 界面上不能手动挑参数，只能选一个参数 JSON；选中后上面三项由 PaperTracker 自动填写。
- 另外还有 VRChat 桥（`[Integration]`，发到 9000）和 VRCFT 模块（`vrcft/paper_face`，`127.0.0.1:20425`），与输出扩展无关。

## 参数库

- 共 216 个源参数，ID 是 `<face|eye>.<basic|v2|legacy>.<名字>`（程序里只有这三种模板）。每个参数在程序的翻译表里有说明（`OutputExtension/ParameterDescription/<名字>`，含中英日韩俄）。
  - **原始**（`basic`）：模型的直接输出。
    - 面捕：ARKit 风格的小写名。面捕模型有 33 个输出通道（程序里有这张表，还有逐通道的校准偏移 `jawOpenOffset` 等）：`cheekPuff*`、`cheekSuck*`、`jawOpen`、`jawForward`、`jawLeft`、`jawRight`、`mouthFunnel`、`mouthPucker`、`mouthLeft`、`mouthRight`、`mouthClose`、`mouthRoll*`、`mouthShrug*`、`mouthSmile*`、`mouthFrown*`、`mouthUpperUp*`、`mouthLowerDown*`、`mouthPress*`、`tongueOut/Up/Down/Left/Right/Roll`。参数库里再加上 `noseSneerLeft/Right`，共 35 个。
    - 眼追：UE 名，16 个：`EyeLid*`、`EyeLeftX/Y`、`EyeRightX/Y`、`EyeWide*`、`EyeSquint*`、`BrowLowerer*`、`BrowInnerUp*`、`BrowOuterUp*`。
    - 说明表里还有 `mouthDimple*`、`mouthStretch*`、`PupilDilation` 和 6 个舌头形状（`tongueBendDown`、`tongueCurlUp`、`tongueSquish`、`tongueFlat`、`tongueTwistLeft/Right`），但 8.0 的模型不输出，导入时显示"未支持"。
  - **v2**：VRCFT v2 参数，全部从原始参数算出。说明里的分类：直接取原始值（BridgeDirect）、左右或多个值平均（BridgeAverage）、正负合并（BridgeSigned，如 `JawX`、`SmileSad*`）、加权和触发范围（BridgeWeighted，如 `BrowUp* = 外 60% + 内 40%`、`EyeLid* = 睁眼 75% + 瞪眼 25%`）、没有数据时始终输出 0（BridgeUnavailable，如 `MouthTightener*`）。
  - **legacy**：VRCFT v1（SRanipal）格式的派生值，如 `LeftEyeLidExpanded`。
- v2 和 legacy 没有原始参数以外的信息，反而丢了一部分（左右平均、正负抵消、睁眼和瞪眼混在一起），所以适配器**只接原始参数**。

## 参数 JSON 的匹配规则

- 格式是 VRChat Avatar OSC JSON（`parameters[].input.address`、`type`），只导入 `Float` 参数。
- 按地址匹配（程序里的模板是 `/v2/%1`、`%1.v2.%2`、`%1.basic.%2`、`%1.legacy.%2`，已用两份 JSON 核对）：
  - 地址含 `/v2/` 的匹配 v2 参数：VRChat 的 `metaman_local_avatar.json`（`/avatar/parameters/FT/v2/<名字>`）选中的全是 `face.v2.*` / `eye.v2.*`。
  - 否则按最后一段匹配原始参数：`vmb_papertracker.json`（`/avatar/parameters/PT/<名字>`）选中的全是 `face.basic.*` / `eye.basic.*`。
- 同一个 JSON 同时用于面捕和眼追两部分，各自只取属于自己的参数（导入提示"面捕 35 项，眼追 16 项"）。名单里有、但 PaperTracker 不提供的参数显示为"未支持"。
- 映射出来的 OSC 地址就是 JSON 里的地址。

## 线上格式

两种模式的地址都是映射表里的输出地址，**OSC 前缀不会加上去**。面捕和眼追各用一个 UDP 源端口，各发各的。

### 普通模式（`plain`）

- 每个参数一个 UDP 数据报：一条 OSC 消息，类型 `,f`，一个 float。
- 一帧 = 一批连续到达的数据报，没有帧边界标记。

### 同步模式（`sync`）

- 每帧是一个或多个 OSC bundle（时间标签 1 = 立即）。
- bundle 的第一条是元数据 `/pt/meta/face/sync` 或 `/pt/meta/eye/sync`，参数全是 int64（`,h…`）：
  - 面捕（6 个）：序号、分块序号、分块总数、时间戳（Unix 微秒）、相机帧号、0。
  - 眼追（8 个）：序号、分块序号、分块总数、时间戳、左眼帧号、左眼时间、右眼帧号、右眼时间。
  - 序号是面捕和眼追共用的递增计数。
- 后面是和普通模式一样的参数消息。一帧放不进一个数据报时分成几块：42 个 v2 参数时，面捕分 2 块（约 1192 + 308 字节），眼追 1 块（约 996 字节）。

## 原始参数的数值与方向（真机核对）

- 追踪时按设置的频率发送（60 Hz，51 个参数每秒各 60 次）；没有追踪时约 5 Hz。
- 取值都是 0..1，视线是 ±1（向右看为正）。`EyeLeftY` 和 `EyeRightY` 总是相同，左右眼的 X 略有不同。
- `EyeLid*` 是睁眼程度：闭眼 0，睁眼 1，没有 VRCFT 的 0.75。闭眼时 `EyeSquint*` 约 0.18。皱眉时 `EyeLid*` 降到约 0.75–0.85。
- `EyeWide*` 要在 PaperTracker 里打开瞪眼输出（以前是校准的一部分，算法更新后要单独打开），打开后接近 0 / 1 两值。
- 眉毛 6 个参数在三次采集中一直是 0（PaperTracker 里眉毛是 beta 功能），**未核对**。
- `Left` 是用户自己的左边，**不是镜像**（iFacialMocap 是镜像的）：
  - 闭左眼：`EyeLidLeft` 为 0、`EyeSquintLeft` 约 0.18，右眼不变。
  - 手指按着下巴把下巴推向左肩：`jawLeft` 0.4–0.64，`jawRight` 始终为 0。
  - 嘴向左：`mouthLeft` 约 0.55–0.65（同时 `jawLeft` 约 0.3）。
  - 舌头向左：`tongueLeft` 约 0.97；向右：`tongueRight` 约 1.0。
- 舌头：伸出时 `tongueOut` 约 0.95；舌尖向上 `tongueUp` 约 0.99，向下 `tongueDown` 约 0.7–0.84；舌头平伸时 `tongueDown` 也有 0.8 左右。卷舌只采到一点（`tongueRoll` 0.34，同时 `mouthPucker` 0.99）。
- 睁大眼和皱眉时 `mouthFrownLeft/Right` 会一起升到 0.5–0.9，这是模型的串扰，不是接收端的问题。

## v2 参数的数值（早期核对，适配器已不使用）

- 没有追踪时值全为 0，`EyeLid*` 为 0.75（VRCFT 的"睁眼、不瞪眼"）。
- 向右看时 `EyeLeftX`/`EyeRightX` 为正（约 +0.77）；下颌、嘴向右时 `JawX`、`MouthX` 为正，两者一起动；闭左眼时 `EyeLidLeft` 降到 0；左嘴角笑时 `SmileSadLeft` 高于 `SmileSadRight`、`MouthX` 为负。
- 中立表情下 `SmileSad*` 约 −0.3 到 −0.6，`EyeY` 约 −0.6，这是 PaperTracker 自己的校准结果。

## 怎么再抓一次

1. 在 PaperTracker 的输出扩展里把 Host 设为 `127.0.0.1`、端口 9100，面捕和眼追的参数 JSON 都选 `vmb_papertracker.json`。
2. 关掉占用 9100 的 VMB 输入（或整个 VMB）。
3. 用任意 UDP 监听程序收包，按 OSC 1.0 解码（注意 bundle 和 `h` 类型）。按时间每 0.5 秒记录一次所有参数的最新值，配合一张动作时间表，就能看出每个动作对应哪个参数。
4. 选了哪些源参数可以直接看 `config.ini` 的 `selectedParameterIds`。
