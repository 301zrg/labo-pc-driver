# 开发、构建与架构

> **最新架构指引**：本文为早期开发与 CLI 诊断命令备忘；当前最新全链路架构（含 `0x06` 片上硬件聚类、32 键聚合器与欧卡 2 配置写入器）请参阅 [ARCHITECTURE-AND-STATUS.md](ARCHITECTURE-AND-STATUS.md)。

本项目的源码、本地构建工具链缓存与文档均位于仓库目录内。

## 技术栈

| 用途 | 选择 |
| --- | --- |
| 桌面应用及核心逻辑 | C# / .NET 10，x64 |
| Windows 界面 | WPF |
| HID 访问 | HidSharp 2.6.4 |
| Joy-Con 通信 | 自有协议与设备会话；统一读取 IMU、IR、命令应答 |
| 游戏输出 | vJoy 原生 x64 接口，DirectInput 三轴和按钮 |
| 进程通信 | 当前用户 Windows 命名管道，逐行 JSON |
| 离线数据 | 原始二进制 HID、CSV、PGM、JSON |
| 自动验证 | xUnit，合成 HID 传输与时间控制 |

采用桌面 C# 是为了统一 Windows HID、原生 DLL 和设备诊断。红外处理先用低分辨率灰度数组；P0 不引入 OpenCV，实测确有需要后再添加。

## 模块

```mermaid
flowchart LR
  J[蓝牙 Joy-Con] --> H[JoyCon：每设备一个 HID 读取循环]
  H --> I[IMU 校准与 IR 完整帧]
  I --> U[Desktop：预览及标记]
  H --> R[Recording：原始录制]
  R --> P[Probe：离线回放]
  I --> M[Core：转向 / 踏板 / 辅助候选映射]
  M --> U
  M -. ControlSnapshot .-> O[OutputHost：独立看门狗]
  O --> V[vJoy：X / Y / Rz / 按钮]
  V --> G[ETS2 等 DirectInput 游戏]
```

虚线部分尚未接通。当前GUI支持采集、标定及三类输入候选预览，输出进程可独立启动做空运行诊断。

| 工程 | 职责 |
| --- | --- |
| `LaboPc.Core` | 多圈转向、踏板与三轴辅助倾斜跟踪、静止标定、顺序换挡、快照与过期保护 |
| `LaboPc.JoyCon` | HID 枚举、读写、命令匹配、SPI IMU 校准、IR 配置与组帧 |
| `LaboPc.Recording` | 有界记录队列、数据格式、原始报告回放 |
| `LaboPc.Output` | vJoy 检查、获取、范围映射、释放 |
| `LaboPc.OutputHost` | 独立输出进程、100 Hz 计时、150 ms 输入新鲜度检查 |
| `LaboPc.Probe` | 设备扫描、命令行采集、回放、驱动诊断 |
| `LaboPc.Desktop` | 多设备角色、IR/IMU与控制预览、标定保存、显式恢复、统一时间标记 |
| `LaboPc.Tests` | 协议、校准、缺片、录制回放、输出保护的离线测试 |

## 构建

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\setup.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Publish
```

`setup.ps1` 下载 Microsoft 官方 SDK 10.0.401 ZIP，校验固定 SHA512，解压到 `.tools/dotnet`。不替换系统 SDK。脚本支持中断后续传。

`global.json` 固定 SDK。构建脚本显式使用本地 SDK，NuGet 缓存位于 `.tools/nuget`。发布目录为 `artifacts/Probe`、`artifacts/Desktop`、`artifacts/OutputHost`，发布版本自带运行时。

源码构建后也可运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\start.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\probe.ps1 list
```

## 输出进程诊断

```powershell
.\artifacts\OutputHost\LaboPc.OutputHost.exe --duration 5 --trace
```

默认空运行，不获取 vJoy。实际输出需要显式 `--vjoy`，设备须启用 X/Y/Rz 和至少 16 个按钮，驱动与 DLL 版本匹配且设备未被占用。

`verify-output.ps1` 以隐藏方式启动限时空运行进程，通过命名管道发送中立、油门和按钮信息，随后停止发送，验证过期状态与释放值。结果写入 `artifacts/test-results`。

轴定义：X 转向，Y 油门，Rz 刹车。油门/刹车释放值为各轴最小值；ETS2 中根据其设置反转或校准。核心故障保护不会使用驱动默认的踏板中点。

当前独立输出进程能处理输入源过期和上游停止发送。如果输出进程本身被强制终止或系统出错，不能保证内核虚拟设备自动归零；实际驾驶阶段要验证此边界。

## 后续施工顺序

1. 实机验证普通 IMU 和桌面 IR。
2. 原槽录制汽车方向盘、全部候选刹车机关及踏板。
3. 判断可观测性：原钥匙是否随方向盘动，IR 是否提供连续且唯一的位置。
4. 按真实信号实现解码器、校准档保存和可信度判定，增加录制回放回归样本。
5. 添加 GUI 到输出进程的快照发送、显式启用/解除、紧急释放。
6. 实际 vJoy 与 ETS2 绑定验证、断连测试、长时间驾驶。
7. 同一只右手柄轮流验证飞机/潜艇，然后决定第三只手柄的换挡配置。

单独的重力角候选只用于观察。当前Y/Z相位和X轴gyro融合已由用户原槽的三位置及一整圈数据支持，GUI只提供预览；仍需固定底座、快速往返、长时间驾驶和故障测试。

## 辅助原槽姿态回放

`Probe aux-poses` 读取已完成的原始HID录制并使用真实IMU校准，输出所选保持段的重力、gyro、设备计时和数据间隔；不访问蓝牙，也不发送vJoy输入。所选标签必须唯一，默认比较第一个标签，可用 `--reference` 指定同一选择中的参考。每段默认分析标签后0.5–10秒，下一动作标签会截断该段。

它复用界面750 ms滚动静止采集器，报告最近一个合格窗口的真实源时间。历史窗口合格、段末窗口合格、整段通信合格分别表示不同证据；任何一个都不能单独证明刹车/换挡映射正确。原槽飞机首轮结果与后续组合验证见 `AUX-VALIDATION.zh-CN.md`。

## 辅助标定与控制回放

`aux-calibrate` 区分手动设计中心、自然松开、前推满及左右端，默认要求每段末尾通过静止窗口。显式 `--use-last-valid-window` 只生成带历史窗口证据的候选几何，不启用输出。`aux-replay` 将实际校准原始HID送入三轴倾斜跟踪和换挡状态机，报告保护、刹车踩放计数、升降挡、源时间和最终状态。

Desktop辅助标定及候选预览已实现，但到OutputHost的发布链路仍待施工。CLI采集可选 `--aux-profile` 同步观察实时计算；控制文件 `resume-aux` 要求新鲜静止且符合自然松开姿态的窗口。计算从每包末IMU样本的原始接收时间推进，控制文件检查或状态打印不会刷新输入源时间。故障锁定后没有自动恢复。

本机候选档与独立实测结果见 `AUX-VALIDATION.zh-CN.md`，使用步骤见 `FIRST-RUN.zh-CN.md`。发布包和源码桌面均通过初始化自检，52项离线测试通过；这不代表实际驾驶验收完成。

辅助v1档新增可选 `ForwardOvertravelDegrees`，缺失时默认10°；当前本机候选15°。它仅调整前推上界，保持映射和其他保护。自动测试新增配置兼容和越界锁定验证，当前56/56通过。CLI实时预览记录会保留候选档快照，支持重复复核；受控前推的首份独立通过记录及限制见辅助验证文档。


可选刹车起始过滤进一步要求左右居中才允许接通；已接通刹车可与换挡并存。当前完整构建0警告0错误、64/64测试通过，三个应用已发布、桌面自检通过。六轮左右计数与回中误刹车修正的旧数据复核见辅助验证文档；新算法独立动作、组合运动、并行输入和游戏仍待验收。

辅助起始死区现可配置0–50%，用于明确容纳纸板手动扶正偏移；上限与满量死区范围保留至少40%连续区。单独40%本机候选仅做旧数据复核，不覆盖默认档。当前完整构建0警告0错误，65/65测试通过，发布与桌面自检通过。

JoyConSession长期同步读取改为默认调度器LongRunning任务；每包记录Read开始/返回与回调完成时间到transport-timing.csv，超时行独立标明，不修改输入源时间。录制测试核对实际IR完成时间与读取行关联。65项测试通过。此项用于排查成批迟到，改善与根因仍需新硬件记录证明，详见READ-LINK-DIAGNOSTICS.zh-CN.md。


## 本地测试向导（2026-10-06）

入口：Desktop的 `--test-wizard` 或根目录“测试向导.cmd”。LocalTestWindow使用JoyConSession/SessionRecorder，单项单设备，原桌面入口保留。Core的TestPlanCatalog包含22个协议，LocalCueRunner负责本机提示和时序，InputFreshnessMonitor锁存150ms真实输入及设备计时器故障。

BatchSensorCapture逐包计算、缓存语义，HID回调不写盘。BatchRunStore复制冻结配置、记录SHA256，将提示display/end与用户确认分开保存；旧标定不匹配退为原始诊断，IR旧帧仅结构分析，不参与游戏输入。

构建 `build.ps1 -Test -Publish`。当前80项测试覆盖时序、故障锁存、短脉冲、按钮、项目通道、实际确认和冻结存储。无手柄自检：`LaboPc.Desktop.exe --test-wizard-self-check --render-wizard artifacts\test-results\test-wizard-ui.png`；该构造模式不扫描/打开手柄、不创建实机记录。

操作见 [本地测试说明](LOCAL-TEST-GUIDE.zh-CN.md)。自动插法识别、IR解码、并行测试和GUI输出发布待后续施工。

## IR相对标记离线研究（2026-10-13）

`Core/IrMarkerGeometry` 实现灰度亮斑、汽车四点参考候选及射影变换；`Recording/IrGeometryReplay` 负责项目PGM/CSV读取、时序核对、逐帧结果和诊断图。它们目前只由Probe离线命令调用，不在HID回调或游戏输出链路中运行，不引入OpenCV或新的运行依赖。

```powershell
.\artifacts\Probe\LaboPc.Probe.exe ir-geometry --recording recordings/20261005-211804-wheel-914523 --out artifacts/test-results/新的分析目录 --threshold 40
```

输出目录必须位于录制目录之外且为空/未创建，以保留旧证据。`summary.json`记录原始文件与分析程序集指纹、每帧完成时新鲜度、参数和保持段统计；`geometry.csv`保存来源/完成时间、失败状态、参考评分及相对坐标，`index.html`和SVG供人工复核。图像只为显示提高亮度，定位使用原字节。低分数表示几何误差较小，不是统计概率。原版教程仅启发机制，未复制原版或外部仓库实现。

`Desktop --ir-research` 复用现有会话、录制、时序与用户确认。2026-10-31起 `TestPlanCatalog.IrResearch` 包含原拉手、只转向、转向同时拉放、18分钟无按键观察四个计划；后三项同时加入完整目录（合计25项），`run.json`继续冻结完整计划。研究入口启动采集前检查Steam进程，提示用户完全退出；不会关闭其他软件或修改其配置。150ms保护和IR旧帧仅诊断的规则保持。自检可用 `--ir-research --test-wizard-self-check --render-wizard 输出.png`，不扫描/打开手柄。根目录入口为“IR研究.cmd”。

`ir-geometry --align-imu` 使用 `Recording/IrImuAlignment` 读取同一记录的已标定末IMU样本，复用 `StationaryImuWindow` 与 `WheelAngleTracker`（X轴gyro及Y/Z重力融合）。静止窗口初始化一次，任何跟踪故障不自动恢复；帧首/尾使用各自之前30ms内的姿态，按负融合相位为四点选择同一物理坐标方向。整帧区间内融合相位跨度与三轴gyro累计运动量取较大值，超过10°则未知；预期方向与参考边偏差超过30°也未知。这些是离线研究门限，并非原版公式或实机已验证的动态补偿。

该选项只接受右手柄 `wheel` 记录；清单增加imu.csv指纹，逐帧CSV增加姿态、运动量和IMU状态。默认命令仍运行原v1屏幕坐标假设，便于同数据对照。新的坐标方向支持同时操作研究，但不自动识别A/B，不输出按钮，不补造曝光时刻，也不把过期图像变新鲜。结果及验证见 [汽车机关诊断](CAR-CONTROLS.zh-CN.md)。
