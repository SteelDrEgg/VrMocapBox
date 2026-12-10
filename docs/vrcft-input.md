# VRCFT 输入：调查与设计

VRCFaceTracking（VRCFT）面捕输入的设计草案。VRCFT 本身不提供给第三方的接口，本文的结论来自阅读 VRCFT 源码（主分支 `4d8ca22`，2026-11-13，Apache 2.0）和 VRChat 官方文档 [OSC Face Tracking](https://creators.vrchat.com/avatars/face-tracking/osc/)，并在 2026-12-09 用安装版（`3d36379`）抓包核对过（见最后一节）。

## 1. 选哪条通道

VRCFT 往 VRChat 发数据有两条路：

| | Animator 参数（`/avatar/parameters/FT/v2/...`） | 原生面捕（`/tracking/face/v1`） |
|---|---|---|
| 内容 | v2 参数，从 UE 算出：左右平均、正负合并、加权，有损 | 102 个 UE 键，就是 UE 本身 |
| 精度 | 常被打包成几位的 bool 以省同步带宽 | 每键 8 位（字节 ÷ 255） |
| 发哪些 | 只发当前模型上有的参数，要伪造带全部参数的模型 | 固定 102 字节的一个 blob，总是全部 |

**选原生通道。** 它和本程序的面捕类型（UE，见 [type-model-plan.md](type-model-plan.md) 第 5 节）几乎一一对应。Animator 通道不接。

## 2. 线上格式

- 地址 `/tracking/face/v1`，一个 OSC blob（`,b`），正好 102 字节，每字节一个键，值 = 字节 / 255。
- VRCFT 用 bundle 发送（`OscSendService.Send` → `fti_osc.create_osc_bundle`），每个数据报一个 bundle，blob 总在里面。同一个 bundle 里还可能有 VRChat 旧的原生眼追消息 `/tracking/eye/LeftRightPitchYaw`（`,ffff`，角度）和 `/tracking/eye/EyesClosedAmount`（`,f`），只在变化时发。不认识的地址忽略。
- bundle 的时间标签是 Unix 秒，不是 OSC 规定的 NTP 时间；不使用。
- 键的顺序：0–13 是眼部值，14–101 是 VRCFT `UnifiedExpressions` 枚举的 88 个成员，顺序与 `FaceKey` 前 88 个完全相同。

VRCFT 的编码（`Params/Data/UnifiedData.cs`，`UnifiedEyeData.CopyTo` / `UnifiedTrackingData.CopyTo`），所有值先经过 VRCFT 自己的校准和平滑（Mutator），再夹到 0..1 量化：

| 字节 | 键 | VRCFT 的算法 |
|---|---|---|
| 0, 1, 2, 3 | `EyeLookOutRight`、`EyeLookInRight`、`EyeLookUpRight`、`EyeLookDownRight` | `clamp(Right.Gaze.x)`、`clamp(−x)`、`clamp(y)`、`clamp(−y)` |
| 4, 5, 6, 7 | `EyeLookOutLeft`、`EyeLookInLeft`、`EyeLookUpLeft`、`EyeLookDownLeft` | `clamp(−Left.Gaze.x)`、`clamp(x)`、`clamp(y)`、`clamp(−y)` |
| 8, 9 | `EyeClosedRight`、`EyeClosedLeft` | `1 − Openness`（Openness 默认 1，即没有眼追时为 0） |
| 10, 11 | `EyeDilationRight`、`EyeDilationLeft` | `max(w, 0)`，`w = clamp(mm / 5 − 1, ±1)`；mm ≤ 0 或无效时 `w = 0` |
| 12, 13 | `EyeConstrictRight`、`EyeConstrictLeft` | `max(−w, 0)` |
| 14–101 | 88 个 UE 表情 | `clamp(Shapes[i − 14].Weight)` |

头部（`UnifiedHeadData`）不在 blob 里。

## 3. VRCFT 的发现和发送行为

- **发送目标**固定是设置里的 `OSCAddress:OSCOutPort`，默认 `127.0.0.1:9000`（`Models/OscTarget.cs`）。OSCQuery 不改变这个目标。VRCFT 自己的接收端口默认 9001。
- **发现 VRChat**（`mDNS/MulticastDnsService.cs`、`Services/OscQueryService.cs`）：启动时 mDNS 查询 `_oscjson._tcp.local`；只认服务名以 `VRChat-Client` 或 `ChilloutVR-GameClient` 开头、且来自本机 IP 的回应。发现后：
  - 用 HTTP 读 `/avatar`（`change`、`parameters`、`avatarfullfacetracking`，`OSC/Query/OscQueryAvatarReader.cs`）；
  - 把自己的接收端口换成随机端口，并用 mDNS 发布 `VRCFT-xxxxxx` 的 `_oscjson._tcp` 和 `_osc._udp`。
- **没有 OSCQuery 时**：收到 `/avatar/change <id>` 后，到 VRChat 的 `LocalLow\VRChat\VRChat\OSC\usr_*\Avatars\*.json` 找该模型（`AvatarConfigFileParser.cs`），JSON 里的 `fullFaceTracking` 决定是否走原生。
- **何时发原生 blob**（`Services/BinaryFaceDataSender.cs`）：
  - 启动时**无条件订阅**数据更新，即一开始就发 `/tracking/face/v1`；
  - 之后每加载一个模型，按它的 `FullFaceTracking` 决定继续发或停止；
  - 没有 VRChat 时永远不会加载模型，所以**一直发**；
  - **模型状态在 VRChat 退出后保留**（2026-12-09 抓包证实，安装版 `3d36379`）：VRCFT 在 VRChat 运行时启动、读到一个不支持原生的模型，VRChat 退出一分钟后，VRCFT 仍然只发这个模型的 `FT/v2` 参数，不发 blob。要收到 blob，VRCFT 必须在这次运行中从没见过 VRChat，即关掉 VRChat 后重启 VRCFT。
- **发送时机**（`Services/SendCoordinator.cs`）：模块回报新数据时触发（等所有模块回报，最多 10 ms），没有模块就不发。速率就是模块的数据速率。
- 外部工具可以向 VRCFT 的接收端口发 `/vrcft/settings/forceRelevant <bool>`，让它发出全部 Animator 参数（包括 `FT/v2/Head*`）。

结论：**只要 VRCFT 这次运行中没见过 VRChat，VMB 不需要任何握手**，监听 VRCFT 的输出端口即可。

## 4. 适配器设计

- 新项目 `VrMocapBox.Adapters.VrChat`，这次只放 Kind 为 `vrcft` 的输入，类型面捕（`FaceType`）。以后的 VRChat 原生面捕输出放在同一个项目，共用 102 键的编解码。
- 单一类型，**自带 UDP 接收**，不挂收发器（与 PaperTracker 相同）。工厂实现 `IUdpPortClaim`（端口冲突检查、防火墙提示）。
- 设置：
  - `port`，默认 9000，即 VRCFT 的 `OSCOutPort`；
  - `face`、`eyes`（bool，默认都开）：是否提供表情、眼部条目。原生格式没有"缺失"，VRCFT 没接某类模块时那部分全是 0；关掉后对应条目不写，以免在合并时盖掉别的来源。
- 解码：每收到一个 blob（在 bundle 里或单条消息）发布一帧。长度不是 102 的 blob 丢弃。
- 映射（字节值 `b / 255`）：

| 条目 | 来源 | 开关 |
|---|---|---|
| `FaceKey` 0..87（88 个 UE 表情） | 字节 14..101 | `face`（其中 `EyeSquint*`、`EyeWide*` 归 `eyes`） |
| `EyeRightX` | `b0 − b1` | `eyes` |
| `EyeRightY` | `b2 − b3` | `eyes` |
| `EyeLeftX` | `b5 − b4` | `eyes` |
| `EyeLeftY` | `b6 − b7` | `eyes` |
| `EyeClosedRight` / `EyeClosedLeft` | `b8` / `b9` | `eyes` |
| `PupilRight` / `PupilLeft` | `b10 − b12` / `b11 − b13` | `eyes` |
| `PupilDiameter*` | 不写。可以反推 `5 × (1 + w)` mm，但分不出"没有瞳孔数据"和"正好 5 mm" | |
| `Head` | 不写（blob 里没有） | |

- 状态：速率（blob 次数 / 秒）。超过 2 秒收不到 blob 时：
  - 如果收到了 `/avatar/parameters/FT/` 开头的消息，提示"VRCFT 加载过 VRChat 模型，关掉 VRChat 后重启 VRCFT"；
  - 否则提示检查 VRCFT 的输出端口、以及 VRChat 是否在运行。

## 5. 限制与以后

- **依赖 VRCFT 的启动行为。** "启动时无条件订阅"更像实现上的巧合。如果 VRCFT 改成"只在确认模型支持原生时才发"，就要让 VMB 扮演 VRChat：用 mDNS 回应 `_oscjson._tcp`（服务名以 `VRChat-Client-` 开头），开 HTTP 服务，`/avatar` 返回一个 `avatarfullfacetracking = true`、参数为空的假模型。工作量较大，先放进 backlog。
- **不和 VRChat 同时运行。** VRChat 在运行时，VRCFT 读的是 VRChat 的真实模型，是否发原生取决于那个模型，并且端口 9000 冲突。
- **视线的比例**：已统一（2026-12-10）：面捕类型的 `Eye*X/Y` 就是 VRCFT 的 Gaze，即角度的正切（±1 = ±45°）。VRCFT 输入不换算；iFacialMocap 适配器按 `eyeLook*` 权重 × 30° 换算；PaperTracker 原样使用。
- **头部**：需要时可以用 `forceRelevant` 取 `FT/v2/Head*`，代价是 VRCFT 会发出全部参数。暂不做。

## 6. 抓包核对

工具是 [tools/vrcft-capture.py](../tools/vrcft-capture.py)（只用 Python 标准库）：关掉 VRChat 和 VMB（并在关掉 VRChat 后重启 VRCFT），运行 `python tools/vrcft-capture.py`，做动作前在终端输入动作名再回车作为标记，Ctrl+C 结束后按标记分段打印各字节的平均值。日志（`vrcft-capture-*.jsonl`）可以用 `--analyze` 重新分析。

2026-12-09 的结果（VRCFT `3d36379`，唯一的模块是 iFacialMocap，眼睛和表情都由它提供，约 67 秒）：

1. **会发 blob**：发到 `127.0.0.1:9000`，约 91 个/秒（间隔中位数 11 ms），6089 个 blob 全是 102 字节，解码零失败。前提是 VRCFT 这次运行中没见过 VRChat（第 3 节）。
2. **结构**：每个数据报一个 bundle，时间标签是 Unix 秒；blob 之外只有 `/tracking/eye/LeftRightPitchYaw` 和 `/tracking/eye/EyesClosedAmount`（第 2 节）。
3. **视线**（按半秒的中位数看时间曲线；按标记求平均不可靠，因为输入标记时人在看键盘，动作和标记对不齐）：
   - 方向：向右看时两眼 X 约 +0.25～+0.31，向左看约 −0.2～−0.3，向上看 Y 约 +0.25，向下看 Y 约 −0.15（同时 `EyeClosed*` 约 0.6）。即 X 正为向右、Y 正为向上，两只眼相同，第 4 节的公式正确。
   - 幅度：看到最右边时 X 只有约 0.3。VRCFT 把 Gaze 换算成角度用的是 `yaw = atan(X)`、`pitch = −atan(Y)`（`Types/Vector2.cs` 的 `ToYaw`/`ToPitch`），即 Gaze 是 z = 1 时方向向量的 x、y 分量（±1 = ±45°，本身不限于 ±1；blob 夹到 ±1，所以只能表示 ±45° 以内），0.3 约等于 17°。用同一 bundle 里的 `LeftRightPitchYaw` 核对过：|X| > 0.2 的 663 个样本，atan 的平均误差 0.11°，asin 是 0.39°。这个比例由模块决定（这里是 iFacialMocap 模块）。**它和 VMB 自己的 iFacialMocap 适配器不一致**：后者把 `eyeLook*` 的 0..1 直接当作 ±1，输出时按 ±1 = ±30°（`ArkitMapping.EyeMaxDegrees`）。这个不一致已经按 VRCFT 的定义统一（见第 5 节）。
   - 有几段数值完全不变（例如 18.0–21.5 秒、51.0–54.5 秒），是 iFacialMocap 跟丢脸时保持最后的值，VRCFT 照样以 91 Hz 发送。
4. **闭眼和左右**：闭左眼时字节 9（`EyeClosedLeft`）中位数 0.82、字节 8 为 0.12。iFacialMocap 发来的数据是镜像的（见 `Adapters.IFacialMocap/README.md`），VRCFT 的 iFacialMocap 模块已经对调过，blob 里的左右是用户自己的左右，VMB 不需要再对调。其他模块按 UE 约定也应如此。睁眼时约 0.07–0.09。iFacialMocap 没有瞳孔，字节 10–13 全为 0（与源码一致）；`EyeWide*` 也一直是 0（模块没有映射 `eyeWide_*`，或者没有触发）。
5. **只有某类模块时**：没测。VRCFT 只能卸载模块或关闭整个输出，无法单独停用某类。`face`/`eyes` 开关按源码行为设计（没有表情模块时表情字节全 0，没有眼追模块时 Openness 保持默认 1，即闭眼字节为 0）。

另外：这次 `CheekPuffLeft/Right` 全程是 1.00，是 iFacialMocap 模块或 VRCFT 校准的问题，不是协议的问题；VMB 会照原样转发。88 个表情里有 43 个全程为 0（舌头、鼻翼等模块不提供的键），原生格式无法区分"没有"和"0"，只能用 `face` 开关整体控制。
