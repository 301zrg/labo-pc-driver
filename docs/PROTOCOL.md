# Joy-Con 协议与录制格式

本页记录当前实现依据及边界。协议离线验证不代表特定 Joy-Con 固件和蓝牙适配器已经实测通过。

## 参考来源

- [CTCaer/jc_toolkit](https://github.com/CTCaer/jc_toolkit/tree/9d0cc455aebd07930b557840b47cb26df9eb4a1f)，参考提交 `9d0cc455aebd07930b557840b47cb26df9eb4a1f`，MIT。主要参考 `jctool/jctool.cpp` 的 `ir_sensor`、`get_raw_ir_image` 和命令结构。
- [Joy-Con 蓝牙 HID 子命令](https://github.com/dekuNukem/Nintendo_Switch_Reverse_Engineering/blob/master/bluetooth_hid_subcommands_notes.md)：身份、报告模式、SPI 读取、IMU 量程及 MCU 应答。
- [IMU 标定说明](https://github.com/dekuNukem/Nintendo_Switch_Reverse_Engineering/blob/master/imu_sensor_notes.md)：加速度和陀螺仪单位换算。
- [Yamakaky/joy](https://github.com/Yamakaky/joy)：交叉核对通信流程，其图像缺片 TODO 未作为本项目组帧策略。
- [vJoy 原生接口](https://github.com/BrunnerInnovation/vJoy/blob/master/apps/common/vJoyInterface.h)：查询与逐轴输出。软件不捆绑或安装驱动。

CTCaer 的改编处见 [第三方许可](../THIRD-PARTY-NOTICES.md)。

## HID 报告

所有偏移包含 byte 0 的 Report ID。设备筛选 VID `057E`、PID `2006`（L）或 `2007`（R）。

输入 `0x30`/`0x31` 的三个 IMU 样本位于 13、25、37，每个 12 字节，是六个 little-endian Int16。样本按包内先后保存；相对 -10/-5/0 ms 是名义采样次序，不是可靠的绝对采样时间。

普通按钮数据位于 3..5。摇杆为 12-bit 原始值，左位于 6..8，右位于 9..11；本版本不把原始摇杆当作已标定的轴。

输出 Report ID `0x01`：计数器 byte 1 的低四位、8 字节中性振动负载、subcommand byte 10、参数 byte 11 起。HidSharp 写入长度按 HID 描述符补零。

每个设备只有一个读取循环：命令应答匹配、普通输入与 IR 分发都使用该循环，不再开启竞争的读取者。命令应答超时会重试；初始化或记录错误会报告并停止可用状态。

## IMU

读取 factory SPI `0x6020` 的 24 字节，以及 user SPI `0x8026` 的 26 字节。仅用户数据 magic `B2 A1` 存在时采用用户标定。异常分母退回 `default-unverified`，不会把默认参数标为已验证。

加速度比例为 `4 / (sensitivity - origin)`；gyro 为 `(raw - offset) * 936 / (sensitivity - offset)`。加速度 origin 是比例参考，不直接当零点偏置减掉。

初始化明确启用 IMU，并设置 `0x41 [03 00 01 01]`：±2000 °/s、±8 g、208 Hz gyro、100 Hz 加速度抗混叠带宽，以匹配换算公式。

## IR

初始使用 40×30、曝光 100 μs、增益 1、LED 强度 8。支持 80×60、160×120、320×240；GUI 提供前三档。每片 300 字节，完整帧分别需要 4、16、64、256 片。

流程：输入报告切到 `0x31`，MCU resume，查询 standby，设置 IR MCU 模式并确认，再设置 image transfer，分两组写相机寄存器，启动 ACK 拉流。

注意 MCU 配置 `0x21` 的应答子命令可能是 `0x20`。实现接受匹配的 `0x20/0x21` 并检查 MCU 负载类别；不能仅用“应答必须原样回显 0x21”判断。寄存器配置还发送 IR 状态请求，对应 CTCaer 的初始化行为。

MCU 配置 CRC 位于 byte 48，计算 byte 12..47。IR ACK/重传 CRC 位于 byte 47，计算 byte 11..46，byte 48 为 `FF`。CRC-8 多项式 `07`，初始 0。`123456789` 校验值为 `F4`。

IR 输入：Report `31`，类型 byte 49 为 `03`，片号 byte 52，图像位于 59..358。只有从片 0 开始、按序完整到末片才发布一帧；缺片丢弃整帧，重复片不会覆盖已保存像素。图像无显式可用的逐帧 ID，乱序时不跨循环拼接。

组帧 10 秒上限只用于剔除停止的半帧，允许高分辨率诊断。驾驶是否可用另看帧年龄、可信度和真实延迟，不能把 10 秒当成可接受输入时延。

本版本的缺片策略优先保持证据正确性；真实蓝牙严重丢包时可能帧率不足，需要在实机记录基础上调整重传流程。

## 原始记录 v1

`hid.bin`：

```text
8 bytes ASCII "LABORAW1"
重复：
  Int64 little-endian  主机时间 us
  1 byte               0 输入，1 输出
  Int32 little-endian  报告长度
  bytes                原始报告（包含 Report ID）
```

允许长度 1..1024，截断记录明确报错。IR 回放需用记录中的相同分辨率。

时间来自 Windows performance counter。多个进程共享该计时基准；不是 UTC，也不是相机曝光时刻。输出时间在 HID 写入完成后记录。多个设备动作标记采用相同时间，但无线设备并未硬件同步。

`manifest.json` 保存 role、身份、IR 参数、实际 IMU 校准、记录完成状态、原始报告及帧统计。PGM 是 P5、8-bit 灰度、行序与原相机数据一致。

## 输出快照

命名管道默认 `LaboPc.Output`，仅当前用户连接，每行 JSON 对应 `ControlSnapshot`：

```json
{"SessionId":"00000000-0000-0000-0000-000000000001","Sequence":1,"SentUs":123456,"Armed":false,"Steering":0,"Throttle":0,"Brake":0,"SteeringSourceUs":123456,"ThrottleSourceUs":123456,"BrakeSourceUs":123456,"HeldButtons":0,"Events":[]}
```

例子时间仅示意，实际必须用同一主机 performance counter。三条输入源时间独立于心跳；重复心跳不能让失效油门数据变成新鲜数据。

启动/会话切换/过期后，需要先解除输出，再于轴回中、踏板释放时启用。150 ms 过期会释放油门、刹车和按钮，转向在 250 ms 内回中。按钮事件按递增 ID 去重，脉冲 100 ms；拉杆持续保持不会反复换挡。
