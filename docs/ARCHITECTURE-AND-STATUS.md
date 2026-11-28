# 系统架构、核心算法与当前功能进度 / Architecture & Feature Status

> **AI 主导开发说明 / AI-Led Development Disclosure**
> - 本项目采用 **AI 主导开发（AI-Led Development）** 模式，由人类维护者提供真实硬件装配、实机测试反馈与产品方向决策。
> - 当前核心驾驶版本（`320×240` 片上硬件聚类红外管线、汽车全机关 `A–F` 防串扰解码、飞机前扳机识别、左拨杆刹停兼摁住倒车逻辑、32 键欧卡 2 全驾驶舱映射与一键配置安装器、跨进程容错恢复及开源整理）由 **`Gemini Carbon`（思考强度 / Thinking Effort: `Medium`）** 主导设计与实现。
> - 早期 P0 阶段（HID/SPI 协议通信、传感器录制回放框架、踏板与辅助轴离线诊断基线）由 **GPT / Codex** 与 **Claude** 协作探索。

---

## 1. 全链路数据流架构 / End-to-End Pipeline Architecture

```mermaid
flowchart LR
    subgraph Hardware["原槽硬件层 (Original Labo Toy-Con 03 Slots)"]
        W["wheel: 右 Joy-Con #1\n汽车方向盘原槽\n(IMU 66Hz + 0x06 聚类IR ~40Hz)"]
        P["pedal: 左 Joy-Con\n脚踏板原槽\n(IMU 66Hz)"]
        A["aux: 右 Joy-Con #2 (可选)\n飞机摇杆原槽\n(实体键/摇杆 + 0x06 聚类IR ~20Hz)"]
    end

    subgraph JoyConLayer["LaboPc.JoyCon (协议与设备层)"]
        HID["每设备独立 LongRunning HID 读循环\nSPI 0x6020/0x8026 校准 + 0x6050 外壳颜色\n玩家指示灯角色编码 + 闪灯震动识别"]
        CLUS["IrClusterAssembler (0x06 片上320×240聚类)\n& IrFrameAssembler (0x07 灰度兼容)"]
    end

    subgraph CoreLayer["LaboPc.Core (几何解码与控制聚合层)"]
        WT["WheelAngleTracker\nY/Z重力相位 + X轴陀螺仪 900°跨圈融合"]
        PT["PedalAngleTracker\n两点静态平面标定 + 超行程平滑限幅"]
        CD["CarMechanismDecoder\nIMU对齐四点射影 (u,v) + A–F 全机关防串扰解码"]
        TD["PlaneTriggerDecoder\nT型基准自适应 + 前扳机位移/面积检测"]
        AGG["DrivingControllerAggregator\n2/3手柄模式 + 左拨杆刹兼倒车 + 32键状态机"]
    end

    subgraph Isolation["跨进程安全隔离层 (LaboPc.OutputHost)"]
        PIPE["Windows 命名管道 JSON 快照流"]
        GATE["OutputSafetyGate (100Hz 独立看门狗)\n源时间戳校验 / 制动切油门 / 断流回中自动恢复"]
        VJOY["LaboPc.Output -> vJoy (X / Y / Rz + 32 Buttons)"]
    end

    ETS2["Euro Truck Simulator 2\n(Ets2ConfigInstaller 一键备份写入 controls.sii & config_local.cfg)"]

    W --> HID
    P --> HID
    A --> HID
    HID --> CLUS
    HID --> WT
    HID --> PT
    CLUS --> CD
    CLUS --> TD
    WT --> CD
    WT --> AGG
    PT --> AGG
    CD --> AGG
    TD --> AGG
    HID --> AGG
    AGG --> PIPE --> GATE --> VJOY --> ETS2
```

---

## 2. 解决方案工程结构 / Solution Modules (`LaboPc.sln`)

| 工程 / Project | 目标框架 | 核心职责 / Responsibility |
| --- | --- | --- |
| `src/LaboPc.JoyCon` | `net10.0` | 初代左右 Joy-Con 蓝牙 HID 枚举、单设备串行命令队列与独占读取线程、SPI 工厂/用户 IMU 校准与外壳颜色读取、`mcu_ir_mode = 0x06`（`320×240` 片上硬件聚类）与 `0x07`（灰度分片传输）初始化及 CRC-8 校验 |
| `src/LaboPc.Core` | `net10.0` | `900°` 转向融合、两点踏板解算、四点射影归一化汽车 `A–F` 全机关解码、飞机前扳机解码、飞机前倾自适应倾斜跟踪、32 键主控聚合器、安全门控状态机、欧卡 2 `controls.sii` / `config_local.cfg` 自动备份写入器 |
| `src/LaboPc.Output` | `net10.0` | `vJoyInterface.dll` x64 P/Invoke 封装、驱动版本与 32 键能力自检、轴范围归一化写入 |
| `src/LaboPc.OutputHost` | `net10.0` | 独立守护进程（100 Hz 周期看门狗）：即使主界面卡顿或崩溃，超时后自动切断油门/刹车并平缓回正转向轴 |
| `src/LaboPc.Desktop` | `net10.0-windows` (WPF) | 面向普通玩家的中英双语图形控制台：系统语言自动适配 + 右上角 `中文 / English` 实时切换、角色与外壳颜色自动记忆、闪灯震动识别、红外聚类实时预览、姿态快捷归中、32 键可视化映射表、手动绑键倒计时助手、一键写入欧卡 2 配置 |
| `src/LaboPc.Recording` | `net10.0` | `LABORAW1` 原始二进制 HID 录制、PGM 图像导出、传输时序诊断与离线确定性回放 |
| `src/LaboPc.Probe` | `net10.0` | 命令行诊断瑞士军刀：`list`、`vjoy-info`、`ir-cluster-probe`、`apply-ets2`、`capture`、`replay`、`ir-geometry` 等 |
| `tests/LaboPc.Tests` | `net10.0` (xUnit) | **115 项**自动化回归测试：覆盖协议 CRC、丢片重组、SPI 校准、真实硬件录像回放零误触校验、`320×240` 硬件聚类、左拨杆残影面积检测、32 键聚合、双语文案与欧卡 2 配置补丁 |

---

## 3. 关键工程技术亮点 / Key Technical Highlights

### 3.1 `0x06` 片上 `320×240` 硬件聚类取代低清分片传图
- 传统 `40×30` 灰度图需 4 个蓝牙包往返拼接且 8×8 像素合并易粘连；本项目直接启用 Joy-Con 内置 MCU 的 `320×240` 硬件连通域聚类引擎（寄存器 `0x0020` 亮度门限 + `0x0021..0x0026` 像素面积滤波），**单个 `0x31` HID 包即回传最多 16 个反光贴亮斑的亚像素质心、面积、峰值与包围盒**。
- 实测单手柄达 **38–43 fps**，三手柄并发（`wheel` 40Hz 聚类 + `pedal` 66Hz IMU + `aux` 20Hz 聚类）下 `wheel` 稳定 **31+ fps**、0 丢帧。

### 3.2 消除打方向盘串扰的四层防误触管线
1. **曝光时刻 IMU 相位对齐**：按红外包到达前 `~20 ms` 的历史 IMU 姿态角旋转反光贴坐标，抵消旋转曝光滞后。
2. **四点射影单位正方形映射 `(u, v)`**：用中央 4 块基准反光贴建立仿射/射影坐标系，抵消钥匙在插槽内的机械旷量。
3. **30° 俯仰视差死区与纯切向投影**：右拉手 `B` 扣除全轮角视差漂移带（`u < -0.46` 才起算行程）；左右拨杆 `C/D` 仅取面积加权质心的纯切向分量，使径向旋钮 `E/F` 转动零串扰。
4. **角速度门控 + 相对面积比例检测**：快速打盘（`>50 °/s`）冻结机关边沿跳变；左拨杆 `A` 按相对初始贴片面积跌破 `52%` 触发、回升超 `65%` **单帧（`~25ms`）瞬时释放刹车**，杜绝拖刹与误触发。

### 3.3 纸板老化变形兼容与“左拨杆刹停兼摁住倒车”
- 针对多年使用后飞机纸板操纵杆自然前倾、底座十字槽前端变窄限制左倾行程的真实痛点，默认采用 **“简易自动挡 + 左拨杆 `A` 刹车兼倒车”**：
  - 下拨 `A` 立即 `100%` 刹停并切油门；
  - 持续摁住 `A` 不放满 `1.25s`（及高速刹停备用的 `2.85s`）时，自动插入 `130 ms` 松刹重触发脉冲，无缝衔接欧卡 2 简易自动挡的“停稳松刹再踩即挂倒挡”机制，实现**一杆下拨刹停、摁住直接倒车**。
  - 飞机套件免除 IMU 姿态校准，专职承担**食指射击键（升降提升桥）+ 裸露钥匙全实体键中控台 + 拇指摇杆左右看后视镜**。

---

## 4. 当前功能完成度矩阵 / Current Feature Progress Matrix

| 模块 / 功能项 | 当前状态 | 说明 |
| --- | :---: | --- |
| **汽车方向盘 900° 多圈转向 (`wheel`)** | ✅ 已完成并实测 | Y/Z 重力相位 + X 轴陀螺仪融合，支持双面插入与游戏内 `R+ZR` 长按免切屏重归中 |
| **原装脚踏板线性油门 (`pedal`)** | ✅ 已完成并实测 | 两点重力平面标定、两端独立死区、急踩/回弹超行程平滑限幅防锁死 |
| **汽车纸板全机关 `A–F` 实时解码** | ✅ 已完成并实测 | `A` 左拨杆刹停兼倒车、`B` 右拉手点火熄火、`C/D` 左右转向灯、`E/F` 四态格雷码雨刷/车灯旋钮（含贴纸容错） |
| **飞机前扳机（食指射击键）红外识别** | ✅ 已完成并实测 | `20Hz` 单包 `320×240` 聚类自动校准，默认绑定升降提升桥 (`liftaxle`) |
| **三手柄全裸露按键 + 摇杆 32 键映射** | ✅ 已完成并实测 | 跑满 `vJoy` 1–32 号按钮，摇杆带自动中心学习与主轴防串扰门限 |
| **两只右手柄辨识与角色自动记忆** | ✅ 已完成并实测 | 读取 SPI `0x6050` 外壳颜色、连接自动分配 1/2/3 号指示灯、支持“闪灯震动识别”与“一键连齐手柄” |
| **中英双语实时切换控制台 (`中文 / English`)** | ✅ 已完成并实测 | 首次启动按操作系统语言自动选择中文或英文，右上角下拉框支持不重连一键实时切换全界面与 33 项键位说明 |
| **3 手柄模式 & 2 手柄充电备用模式** | ✅ 已完成并实测 | 界面下拉框随时切换，刹车与核心驾驶肌肉记忆完全一致 |
| **欧卡 2 一键配置备份与自动写入** | ✅ 已完成并实测 | 自动识别本机 `vJoy` DirectInput 实例 GUID，剥离 Steam Input (`semantical.*`) 抢键干扰，运行中进程防覆盖保护 |
| **独立看门狗进程 (`OutputHost`) 与断流自愈** | ✅ 已完成并实测 | 100 Hz 监控，蓝牙短抖动平滑桥接，超时归零后回正松踏板免切屏自动恢复 |
| **飞机摇杆倾斜升降挡（真实自动挡/手动挡）** | ❄️ 保留可选（已冻结） | 已适配前倾解耦与左倾 `~5.3°` 非对称灵敏度，因旧纸板物理槽壁限制不再作为默认主力，保留在下拉框供选用 |
| **潜艇组件 (`Submarine` 双转轮 + IR按钮)** | ⏳ 规划留白 | 采集向导已预留条目，运行时解码尚未接入（当前 3 手柄已由汽车+踏板+飞机占满） |
| **其他驾驶游戏预设模板（ATS / 神力科莎等）** | ⏳ 欢迎社区贡献 | 标准 `vJoy` 3 轴 + 32 键 DirectInput 输出在任意支持手柄/方向盘的 PC 游戏中均可手动绑定 |

---

## 5. 必要声明 / Legal, Clean-Room & Safety Disclaimers

1. **非官方社区项目 / Non-Affiliation**：本项目为玩家与 AI 协作编写的非官方开源硬件桥接工具，与任天堂株式会社（Nintendo Co., Ltd.）及 SCS Software s.r.o. 不存在任何隶属、授权或背书关系。“Nintendo Switch”、“Joy-Con”、“Nintendo Labo”、“Toy-Con”为 Nintendo 的商标；“Euro Truck Simulator 2”为 SCS Software 的商标。
2. **净室实现与第三方驱动说明 / Clean-Room & Third-Party Drivers**：本仓库仅包含原创 C# 源码、测试与文档，**不包含任何商业游戏 ROM、提取资产、加密密钥或第三方内核驱动二进制文件**。`vJoy` 虚拟控制器驱动需由用户自行从官方渠道安装。
3. **物理操作与使用安全 / Safe Use Notice**：本项目仅限电子游戏娱乐模拟使用。Labo 纸板方向盘与踏板无物理力反馈及硬质机械止点，游玩时请用防滑垫固定纸板底座并柔和操作，切勿猛烈拧拽以免损坏纸板或甩出 Joy-Con。
