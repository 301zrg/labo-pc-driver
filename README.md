# Labo PC Driver — Nintendo Labo Toy-Con 03 (Vehicle Kit) for PC & Euro Truck Simulator 2

<p align="center">
  <a href="https://github.com/301zrg/labo-pc-driver/actions/workflows/ci-and-release.yml"><img src="https://github.com/301zrg/labo-pc-driver/actions/workflows/ci-and-release.yml/badge.svg" alt="CI & Release"/></a>
  <a href="https://github.com/301zrg/labo-pc-driver/releases"><img src="https://img.shields.io/github/v/release/301zrg/labo-pc-driver?label=Download%20Portable%20ZIP" alt="Latest Release"/></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MITNC--1.0-orange.svg" alt="MITNC-1.0 License"/></a>
</p>

<p align="center">
  <b>用原装 Nintendo Labo 03 驾驶套件 + Switch 初代 Joy-Con，在 Windows 电脑上沉浸式开欧卡 2！</b><br/>
  <i>Turn your original Nintendo Labo Toy-Con 03 cardboard wheel, pedal & plane stick into a full 900° + 32-button PC driving cockpit — zero hardware modding required.</i>
</p>

<p align="center">
  <a href="#-中文说明-chinese-guide">🇨🇳 中文说明 (快速上手)</a> •
  <a href="#-english-guide">🇬🇧 English Guide</a> •
  <a href="docs/ETS2-PLAY-GUIDE.zh-CN.md">📖 欧卡2完整键位表</a> •
  <a href="docs/ARCHITECTURE-AND-STATUS.md">🏗️ 系统架构与进度</a> •
  <a href="#-必要声明--disclaimers">⚖️ 声明 / Disclaimers</a>
</p>

---

> 🤖 **AI 主导开发声明 / AI-Led Development Disclosure**
>
> - **中文**：本项目由 **AI 主导开发（AI-Led Development）**，人类作者负责真机纸板装配、实车路测反馈与体验决策。当前完整可玩版本的核心架构与代码（包括 Joy-Con `320×240` 片上硬件聚类红外管线、汽车纸板 `A–F` 全机关防误触解码、飞机射击键扳机识别、左拨杆刹停兼摁住倒车、32 键欧卡 2 全中控映射与一键配置写入器）由 **`Gemini Carbon`（思考强度：`Medium`）** 主导完成；早期 P0 传感器通信与离线录制回放基线由 **GPT / Codex** 与 **Claude** 参与探索。
> - **English**: This is an **AI-led open-source project**, guided by human hardware testing and gameplay feedback. The production driving pipeline—including on-chip `320×240` Joy-Con MCU IR clustering (`0x06`), crosstalk-free Car `A–F` & Plane trigger optical decoders, hold-to-reverse braking, 32-button cockpit aggregation, and the 1-click Euro Truck Simulator 2 profile installer—was architected and implemented by **`Gemini Carbon` (Thinking Effort: `Medium`)**, building upon early P0 sensor/replay baseline exploration with **GPT / Codex** and **Claude**.

---

## 🇨🇳 中文说明 (Chinese Guide)

### ✨ 这是什么？不用改纸板也能开卡车吗？

是的！**不需要拆改纸板、不需要把 Joy-Con 绑在方向盘外圈、不需要任何额外传感器**：直接按原版 Labo 03 的玩法，把初代 Switch Joy-Con 塞进**原装纸板钥匙**并插进**汽车方向盘、脚踏板和飞机摇杆原插槽**，通过电脑蓝牙连接后，本软件就能把它们合成为一个拥有 **3 根高精度线性轴 + 32 个按键** 的虚拟方向盘控制器（基于 `vJoy`），在 **《欧洲卡车模拟 2》(Euro Truck Simulator 2)** 等 PC 驾驶游戏中即插即玩！

#### 核心功能亮点
- 🛞 **900° 多圈丝滑方向盘 (`wheel`)**：原槽重力相位 + 陀螺仪融合，支持钥匙正反两面盲插，游戏内同时长按 `R + ZR` 1.2 秒即可**免切屏一键重归中**。
- 🦶 **原装脚踏板线性油门 (`pedal`)**：两点姿态标定 + 超行程平滑限幅，重踩到底或松脚皮筋回弹绝不卡死跳错。
- 🔦 **40Hz 片上硬件聚类识别汽车全部纸板机关 (`A–F`)**：直接调用右 Joy-Con 相机芯片内置的 `320×240` 硬件聚类模式（`0x06`），打方向盘 **0 误触**：
  - **`A` 左侧独立拨杆** → **行车刹停 + 摁住自动转倒车**（下拨瞬时 100% 满刹并切油门，停稳后继续摁住自动挂倒挡倒车，拨回单帧 `~25ms` 瞬松）；
  - **`B` 右侧拉手** → **拉一下引擎点火 / 再拉熄火**；
  - **`C / D` 左右上拨杆** → **左 / 右转向灯**；
  - **`E / F` 左右方形旋钮** → **雨刷升降档 / 车灯与远光灯切换**（四态格雷码识别 + 贴纸容错）。
- 🕹️ **右手边“卡车中控台” (`aux` 第 3 只手柄，兼容 2 手柄充电模式)**：
  - 扣动**飞机食指前扳机（射击键）** → **升降提升桥 (`U`)**；
  - 飞机钥匙裸露在外的 **`A / B / X / Y / R / ZR / + / Home` 与拇指摇杆** 全部激活 → **驻车手刹、加油交货回车确认、挂车脱钩、双闪、定速巡航及加减速、发动机制动、左右转头看路口与后视镜**，开车全程几乎不用碰键盘鼠标！
  - 针对老旧变形前倾的飞机纸板，默认采用**免摇杆挂挡的简易自动挡模式**（无需校准飞机姿态，零误触）；同时也保留了调优后的飞机摇杆左右拨换挡模式供随时切换。
- 🎨 **两只右手柄秒区分 & 中英文双语界面**：自动读取手柄外壳颜色与 MAC 尾号，连接后自动亮 **1号灯(`wheel`) / 2号灯(`pedal`) / 3号灯(`aux`)**，支持 **“闪灯震动识别”** 与 **“一键连齐手柄”**；控制台自动识别系统语言并在右上角支持 **`中文 / English` 一键实时切换**。
- ⚡ **一键写入欧卡 2 配置**：自动备份存档 `controls.sii` 与 `config_local.cfg`，一键配好三轴、32 个按键、转向自动跟随视角，并彻底隔离 Steam Input 抢键干扰。

---

### 🚀 普通玩家 5 分钟快速上手（无需安装编程环境）

#### 第一步：准备硬件与 `vJoy` 驱动（仅首次需 2 分钟）
1. **硬件**：Windows 10 / 11 (64位) 带蓝牙的电脑 + **Nintendo Labo Toy-Con 03 驾驶套件** + **2 只或 3 只初代 Switch Joy-Con**（1 左 + 1 右即可玩 **2手柄模式**；1 左 + 2 右可开启完整 **3手柄中控台模式**）。*(注：Switch 主机请保持休眠或关闭蓝牙防抢连)*。
2. **安装 vJoy 虚拟驱动**：
   - 下载并安装 [BrunnerInnovation/vJoy v2.2.2.0](https://github.com/BrunnerInnovation/vJoy/releases/tag/v2.2.2.0)。
   - 打开开始菜单里的 **`Configure vJoy`**（或稍后点本软件右上角按钮打开）：确认勾选 **`X`、`Y`、`Rz`** 轴，将 **`Number of Buttons` 改为 `32`**，点击右下角 **`Apply`**。
3. **Steam 防休眠建议**：在 Steam 库右键 **Euro Truck Simulator 2 → 属性 → 控制器 → 选择“禁用 Steam 输入”**；并在 `Steam 设置 → 控制器` 中把“闲置关闭控制器时间”设为 **“从不”**。

#### 第二步：下载运行与蓝牙配对
1. 前往本仓库右侧 **[Releases 页面](../../releases)** 下载最新免安装压缩包 `LaboPcDriver-v0.2.0-win-x64.zip`，解压到任意文件夹。
2. 打开 Windows **蓝牙设置 → 添加设备**，分别长按每只 Joy-Con 滑轨侧面的小圆点 **SYNC 配对键**直到指示灯跑马闪烁，将 `Joy-Con (L)` 和 `Joy-Con (R)` 配对连接上电脑。
3. 双击解压目录里的 **`launch.cmd`** 启动控制台！

#### 第三步：连接标定、一键写入欧卡 2 并上路！
1. **连手柄**：点击 **“扫描手柄”**。如果分不清两只右手柄谁在方向盘里，选中后点 **“闪灯震动识别”** 看哪只手柄震动，分别作为 `wheel`（方向盘右）、`pedal`（踏板左）、`aux`（飞机右）连接——连过一次后软件会永久记住它们，下次直接点 **“一键连齐手柄”** 即可！
2. **首次标定踏板**（只需做一次，自动保存）：在列表点击选中 `pedal` 行，松开踏板点 **“记录松开”**，踩到底保持半秒点 **“记录踩满”**，松脚后再点 **“恢复踏板”**。
3. **一键写入欧卡 2 配置**：**先确保欧卡 2 已关闭**，切换到软件第 2 页 **`2. 欧卡2 键位映射表`**，点击绿色 **“一键写入欧卡2配置”**。
4. **启用开车**：回到第 1 页，扶正方向盘点 **“方向盘以当前位置归中 (wheel)”**，确认左拨杆 `A` 朝上松开，点击绿色 **“启用驾驶输出 (Arm)”** —— 启动欧卡 2，拉一下右侧拉手 `B` 点火，踩踏板出发！

---

### 🎮 默认 3 轴 + 32 键一览表（支持界面自由改键）

| 位置 | 实物操作 | 默认欧卡 2 功能 | 通道 |
| --- | --- | --- | :---: |
| **核心三轴** | 汽车方向盘 / 脚踏板 / **左拨杆 `A` 下拨** | 900°转向 / 线性油门 / **刹停 + 摁住自动转倒车（拨回即停）** | `X / Y / Rz` |
| **汽车纸板** | **右拉手 `B`** / 左上拨杆 `C` / 右上拨杆 `D` | **引擎点火·熄火(`E`)** / 左转向灯(`[`) / 右转向灯(`]`) | `B11 / B2 / B3` |
| **汽车纸板** | 左旋钮 `E` 正·反 / 右旋钮 `F` 正·反 | 雨刷升(`P`)·降 / 车灯模式循环(`L`)·远光灯(`K`) | `B5·B9 / B6·B10` |
| **飞机摇杆本体** | **食指前扳机 (射击键)** *(左右倾换挡在保留模式可选)* | **升降提升桥 (`U`)** | `B15` (`B7·B8`) |
| **飞机裸露钥匙**<br>*(右手边中控台)* | **`B`(下) / `A`(右) / `X`(上) / `Y`(左)** | **驻车手刹(`Space`) / 回车确认互动(`Enter`) / 挂车脱钩(`T`) / 双闪(`F`)** | `B16–B19` |
| **飞机裸露钥匙** | **顶键`R` / 肩键`ZR` / `+`号键 / `Home`键** | **定速巡航(`C`) / 发动机制动(`B`) / 导航缩放(`F5`) / 差速锁(`V`)** | `B13, B20–B22` |
| **飞机裸露摇杆** | **左推 / 右推 / 按下(`R3`) / 上推·下推** | **左看路口 / 右看右后视镜 / 视角回正 / 巡航 `+5`·`-5 km/h`** | `B23–B27` |
| **汽车方向盘钥匙** | 顶键`R` / 肩键`ZR` / `X` / `Y` / `A` / `B` / `+` | 电喇叭(`H`) / 视角回正 / 气喇叭(`N`) / 闪远光(`J`) / 仪表翻页(`I`) / 切视角(`9`) / 暂停(`Esc`) | `B1, B12, B28–B32` |
| **脚踏板左手柄** | 肩键 `ZL` / 减号键 `-` | 世界大地图(`M`) / 车顶警示旋转灯(`O`) | `B14 / B4` |

> 💡 **更多详细技巧**（2手柄模式切换、游戏内免切屏重归中、3秒倒计时手动绑键助手等）请查看 [《欧卡 2 完整配置与游玩指南》](docs/ETS2-PLAY-GUIDE.zh-CN.md)。

---

## 🇬🇧 English Guide

### ✨ Overview

**Labo PC Driver** turns your original **Nintendo Labo Toy-Con 03: Vehicle Kit** cardboard assemblies (Car Steering Wheel, Pedal, and Plane Joystick) paired with **original Nintendo Switch Joy-Cons** over standard Windows Bluetooth into a responsive **900° 3-axis + 32-button DirectInput virtual wheel & cabin button-box** (via `vJoy`) for **Euro Truck Simulator 2 (ETS2)** and other PC driving simulators—**using 100% original Toy-Con keys and slots with zero physical modifications**.

#### Key Capabilities
- **900° Multi-Turn IMU + Gyro Fusion Steering (`wheel`)**: Supports inserting the Toy-Con Key either way (`0°` or `180°`) and in-game chord re-centering (hold `R + ZR` for 1.2s while stationary—no Alt-Tab needed).
- **Two-Point Calibrated Pedal Throttle (`pedal`)**: Gravity-plane projection + gyro fusion with smooth overtravel clamping so heavy stomps or rubber-band rebounds never fault out.
- **40Hz On-Chip `320×240` Hardware IR Clustering (`mcu_ir_mode = 0x06`)**: Reads sub-pixel retroreflector centroids directly from the Right Joy-Con's onboard camera processor in a single Bluetooth packet (~1 ms packet age), decoding all **6 Car cardboard mechanisms (`A–F`)** with zero steering-rotation crosstalk:
  - **Left Side Lever `A`**: Instant 100% Service Brake + **Hold-to-Reverse** in Simple Automatic mode (with 1-frame `~25ms` instant release);
  - **Right Pull-Cord `B`**: Engine Start / Stop (`E`);
  - **Top Paddles `C / D`**: Left / Right Turn Indicators;
  - **Rotary Knobs `E / F`**: 4-state Gray-code Wipers & Headlight / High-Beam controls.
- **3-Controller Full Cabin Console (with 2-Controller Fallback)**:
  - **Plane Front Trigger ("Fire" Lever)**: Tracked via low-bandwidth `20Hz` `320×240` clustering → **Lift Axle (`U`)**;
  - **Exposed Joy-Con Buttons & Thumbstick on Plane Key**: Mapped across `vJoy` **Buttons 1–32** for Parking Brake, Enter/Interact (gas stations, ferries, freight), Trailer Attach, Hazards, Cruise Control (`On/Off/+5/-5`), Engine Brake, Differential Lock, and Left/Right Intersection & Mirror Look!
  - **Cardboard-Aging Friendly**: Defaults to **Simple Automatic + Hold-Lever-A-to-Reverse** so aged/forward-sagged Plane cardboard requires zero IMU tilt calibration; sag-compensated Plane lateral gear shifting (`Real Automatic` / `Sequential`) is also retained as a 1-click option.
- **Native Bilingual UI (`English` / `中文`), Smart Joy-Con Identification & 1-Click ETS2 Installer**: Automatically launches in **English** on non-Chinese Windows systems (with a live **`🌐 Lang` switcher** in the top-right header), reads SPI `0x6050` shell colors, assigns Player LEDs `1 / 2 / 3`, provides **Flash & Rumble**, and patches ETS2 `controls.sii` & `config_local.cfg` with automatic timestamped backups.

---

### 🚀 5-Minute Quick Start (For Players — No Coding Required)

1. **Install `vJoy` (One-Time Setup)**:
   - Install [BrunnerInnovation/vJoy v2.2.2.0](https://github.com/BrunnerInnovation/vJoy/releases/tag/v2.2.2.0) on Windows 10/11 x64.
   - Open **Configure vJoy**, enable axes **`X` / `Y` / `Rz`**, set **Number of Buttons** to **`32`**, and click **Apply**.
   - *(Recommended in Steam)*: Right-click **Euro Truck Simulator 2 → Properties → Controller → Disable Steam Input**, and set Steam's idle controller power-off timeout to **Never**.
2. **Download & Pair**:
   - Download `LaboPcDriver-v0.2.0-win-x64.zip` from **[Releases](../../releases)** and extract it.
   - Pair your original `Joy-Con (L)` and `Joy-Con (R)` (1 or 2 Right Joy-Cons) in **Windows Bluetooth Settings** via the rail SYNC button, then insert them into your Labo Car, Pedal, and Plane slots.
   - Double-click **`launch.cmd`** (the UI automatically opens in **English** on English/international Windows systems, or switch anytime via **`🌐 Lang`** at the top-right).
3. **Connect, Calibrate & Drive**:
   - Click **Scan** and connect `wheel`, `pedal`, and optional `aux` (use **Flash & Rumble** to tell two Right Joy-Cons apart; next time just click **Auto-Connect All**!).
   - *First run only*: Select the `pedal` row, click **Record Released** and **Record Full Press**, then click **Resume Pedal**.
   - With ETS2 closed, open Tab 2 (**2. ETS2 Key & Button Mappings**) and click **1-Click Apply ETS2 Config** (automatically backs up your profile).
   - Return to Tab 1, hold the wheel straight and click **Center Wheel Here (wheel)**, verify Lever `A` is up, click the green **Arm Output** button, and launch Euro Truck Simulator 2!

---

## 🏗️ 项目架构与当前功能状态 / Architecture & Status

- **完整架构图、模块拆解与当前里程碑矩阵**：请参阅 **[docs/ARCHITECTURE-AND-STATUS.md](docs/ARCHITECTURE-AND-STATUS.md)**。
- **核心进程安全隔离**：WPF 界面（`LaboPc.Desktop`）负责多设备 HID 会话与光学/姿态解算，通过本机命名管道将带单调时钟源时间戳的 `ControlSnapshot` 发送给独立守护进程 `LaboPc.OutputHost`（100 Hz `OutputSafetyGate` 看门狗）。一旦无线断流或界面异常退出，看门狗自动切断油门/刹车并平缓回正方向盘；重新唤醒手柄回正后支持免切屏自动恢复。
- **当前支持度**：汽车方向盘 + `A–F` 全机关、脚踏板、飞机前扳机 + 全实体键中控、2/3 手柄热切、中英双语实时切换控制台、欧卡 2 一键配置及 **115 项自动化测试**均已落地完成；飞机摇杆倾斜换挡作为可选保留模式冻结；潜艇（Submarine）双转轮运行时解码留待后续扩展。

---

## 🛠️ 从源码构建 / Build from Source

本项目使用固定版本的本地 `.NET 10.0.401` SDK 脚本（自动下载至仓库 `.tools/` 目录并校验 SHA-512，不污染系统全局环境）：

```powershell
# 1. 下载并校验项目隔离版 .NET 10 SDK (首次运行)
powershell -NoProfile -ExecutionPolicy Bypass -File .\setup.ps1

# 2. 编译 Release、运行全部 115 项单元测试并生成自包含免安装产物 (artifacts/)
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test -Publish

# 3. 运行命名管道看门狗与桌面端中英文无手柄冒烟自检
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify-output.ps1
.\artifacts\Desktop\LaboPc.Desktop.exe --self-check --lang zh
.\artifacts\Desktop\LaboPc.Desktop.exe --self-check --lang en
```

---

## 📚 文档索引 / Documentation Index

- **[docs/ETS2-PLAY-GUIDE.zh-CN.md](docs/ETS2-PLAY-GUIDE.zh-CN.md)** — 欧卡 2 游玩指南与 32 键完整映射表
- **[docs/ARCHITECTURE-AND-STATUS.md](docs/ARCHITECTURE-AND-STATUS.md)** — 系统架构、算法管线、当前功能进度与 AI 开发说明
- **[docs/PROTOCOL.md](docs/PROTOCOL.md)** — Joy-Con HID / SPI / IR 协议与 `LABORAW1` 原始录制格式
- **[docs/REFERENCE-RESEARCH.zh-CN.md](docs/REFERENCE-RESEARCH.zh-CN.md)** — Toy-Con 03 机关物理原理与开源参考对比
- **[docs/FIRST-RUN.zh-CN.md](docs/FIRST-RUN.zh-CN.md)** / **[docs/PEDAL-CALIBRATION.zh-CN.md](docs/PEDAL-CALIBRATION.zh-CN.md)** — 首次配对、踏板两点标定与早期实验归档
- **[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)** & **[LICENSE](LICENSE)** — 第三方开源声明与 MITNC-1.0 许可证

---

## ⚖️ 必要声明 / Disclaimers

1. **非官方项目声明 (Non-Affiliation)**：本项目为独立开源爱好者与 AI 协作开发的第三方驱动工具，与 **Nintendo Co., Ltd.（任天堂）** 及 **SCS Software s.r.o.** 无任何关联、授权或背书关系。“Nintendo Switch”、“Joy-Con”、“Nintendo Labo”、“Toy-Con”均为 Nintendo 的注册商标；“Euro Truck Simulator 2”为 SCS Software 的注册商标。
2. **净室代码与合规声明 (Clean-Room & No Proprietary Assets)**：本仓库仅包含原创开源代码与文档，**不包含任何商业游戏代码、ROM 资源、固件、密钥或第三方内核驱动二进制文件**（`vJoy` 由用户独立安装）。
3. **使用安全提示 (Safe Use)**：本软件仅限虚拟驾驶游戏娱乐使用，不构成任何真实车辆控制设备。Labo 纸板组件无机械止点与力反馈，游玩时请做好底座防滑并适度用力，避免损坏纸板或导致手柄脱出。
4. **开源许可 (License)**：本项目源码基于 **[MIT + NO CLAUDE License (MITNC-1.0)](LICENSE)**（`LicenseRef-MITNC-1.0`，除 Anthropic, PBC 及其关联方外按 MIT 条款免费开放使用与二次开发）发布；第三方组件许可详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
