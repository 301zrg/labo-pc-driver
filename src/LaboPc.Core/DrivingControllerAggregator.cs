using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LaboPc.Core;

public enum ControllerSetupMode { ThreeController = 3, TwoController = 2 }

public enum TwoControllerBrakeMode
{
    CarPullAnalog = 0,
    KeyboardOrButton = 1,
    CarSideLeverHold = 2,
    AuxPlaneAnalog = 3
}

public enum Ets2TransmissionOption
{
    SimpleAutomatic = 0,
    RealAutomatic = 1,
    Sequential = 2
}

public enum ButtonBindBehavior { Hold = 0, PulseOnPress = 1, PulseOnBothEdges = 2 }

public readonly record struct JoyStickState(ushort X, ushort Y);

public sealed record LogicalBinding(
    string ActionId,
    string DisplayName,
    string Ets2Function,
    int VJoyButton,
    ButtonBindBehavior Behavior,
    XboxControlTarget XboxTarget = XboxControlTarget.None);

public sealed record BuiltInPresetInfo(
    string Id,
    string ZhName,
    string EnName,
    OutputBackendKind OutputBackend,
    GameIntegrationKind GameIntegration);

public sealed class ControllerMappingProfile
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public int Version { get; set; } = 2;
    public string ProfileId { get; set; } = "ets2";
    public string ProfileName { get; set; } = "欧卡2 (ETS2)";
    public string? UiLanguage { get; set; }
    public OutputBackendKind OutputBackend { get; set; } = OutputBackendKind.VJoy;
    public GameIntegrationKind GameIntegration { get; set; } = GameIntegrationKind.Ets2;
    public double SteeringRangeDegrees { get; set; } = 900.0;
    public double SteeringGamma { get; set; } = 1.0;
    /// <summary>Xbox backend only: minimum stick deflection once the wheel leaves center (0–0.30), to jump over the game's gamepad inner deadzone.</summary>
    public double SteeringAntiDeadzone { get; set; }
    /// <summary>Optional bounded control angle that begins reducing steering output immediately upon reversing from over-rotation without altering true physical angle.</summary>
    public bool SoftOverRotateReturn { get; set; }
    public bool BrakeCutsThrottle { get; set; } = true;
    public bool AuxStickAsXboxRightStick { get; set; }
    public ControllerSetupMode SetupMode { get; set; } = ControllerSetupMode.ThreeController;
    public TwoControllerBrakeMode TwoControllerBrake { get; set; } = TwoControllerBrakeMode.CarSideLeverHold;
    public Ets2TransmissionOption Transmission { get; set; } = Ets2TransmissionOption.SimpleAutomatic;
    public bool SimpleAutoHoldToReverse { get; set; } = true;
    public bool InvertAuxShiftDirections { get; set; }
    public bool EnableAuxPlaneTriggerIr { get; set; } = true;
    public bool SwapLeftRightPaddles { get; set; }
    public bool LeftKnobSinglePulseFallback { get; set; }
    public bool RightKnobSinglePulseFallback { get; set; } = true;
    public List<LogicalBinding> Bindings { get; set; } = [];

    public static IReadOnlyList<BuiltInPresetInfo> BuiltInPresets { get; } =
    [
        new("ets2", "欧洲卡车模拟 2 (ETS2 · vJoy 32键)", "Euro Truck Simulator 2 (vJoy 32-Btn)", OutputBackendKind.VJoy, GameIntegrationKind.Ets2),
        new("ats", "美国卡车模拟 (ATS · vJoy 32键)", "American Truck Simulator (vJoy 32-Btn)", OutputBackendKind.VJoy, GameIntegrationKind.Ats),
        new("fh6-xbox", "极限竞速：地平线 6 (Xbox 免绑键推荐)", "Forza Horizon 6 (Xbox 360 Plug & Play)", OutputBackendKind.Xbox360, GameIntegrationKind.None),
        new("fh6-vjoy", "极限竞速：地平线 6 (vJoy 方向盘模式)", "Forza Horizon 6 (vJoy Wheel Mode)", OutputBackendKind.VJoy, GameIntegrationKind.None),
        new("generic-sim", "通用赛车 / 模拟驾驶 (vJoy)", "Generic Racing / Driving Sim (vJoy)", OutputBackendKind.VJoy, GameIntegrationKind.None)
    ];

    public static bool IsBuiltInPreset(string? profileId) =>
        !string.IsNullOrWhiteSpace(profileId) && BuiltInPresets.Any(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));

    public static string GetLocalizedPresetName(string profileId, string? customName, bool english)
    {
        var builtIn = BuiltInPresets.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        if (builtIn is not null) return english ? builtIn.EnName : builtIn.ZhName;
        return string.IsNullOrWhiteSpace(customName) ? profileId : customName;
    }

    public static (string ZhName, string EnName, string ZhFunction, string EnFunction) GetActionText(string actionId) => actionId switch
    {
        "car.sideLever" => (
            "A 左侧独立拨杆 (刹车兼倒车杆)",
            "A Left Side Lever (Brake & Reverse)",
            "已直接驱动刹车/倒车轴 Rz (下拨刹停·摁住自动转倒车·拨回即停)",
            "Drives Brake/Reverse axis Rz directly (pull down to brake, hold to auto-reverse, flip up to release)"),
        "wheel.key.R" => (
            "汽车钥匙 顶部键 (R)",
            "Car Key Top Button (R)",
            "电喇叭 (按住，H)",
            "Electric Horn (Hold, H)"),
        "car.leftPaddle" => (
            "C 汽车左上拨杆",
            "C Car Left Top Paddle",
            "左转向灯 ([)",
            "Left Turn Indicator ([)"),
        "car.rightPaddle" => (
            "D 汽车右上拨杆",
            "D Car Right Top Paddle",
            "右转向灯 (])",
            "Right Turn Indicator (])"),
        "pedal.key.Minus" => (
            "踏板左手柄 减号键 (-)",
            "Pedal Left Joy-Con Minus (-)",
            "车顶警示旋转灯 (O)",
            "Roof Beacon Toggle (O)"),
        "car.leftKnob.cw" => (
            "E 汽车左旋钮正转",
            "E Car Left Knob CW",
            "雨刷升档 / 切换 (P)",
            "Wipers Speed Up / Cycle (P)"),
        "car.rightKnob.cw" => (
            "F 汽车右旋钮正转 (含容错)",
            "F Car Right Knob CW (Fallback)",
            "灯光模式循环 (示廓/近光，L)",
            "Light Modes Cycle (Parking/Low Beam, L)"),
        "aux.shift.up" => (
            "飞机摇杆 向右拨",
            "Plane Stick Tilt Right",
            "挂前进D挡 / 升挡 (Left Shift)",
            "Shift Up / Drive D (Left Shift)"),
        "aux.shift.down" => (
            "飞机摇杆 向左拨",
            "Plane Stick Tilt Left",
            "挂空挡N·倒车R挡 / 降挡 (Left Ctrl)",
            "Shift Down / Neutral N · Reverse R (Left Ctrl)"),
        "car.leftKnob.ccw" => (
            "E 汽车左旋钮反转",
            "E Car Left Knob CCW",
            "雨刷降档",
            "Wipers Speed Down"),
        "car.rightKnob.ccw" => (
            "F 汽车右旋钮反转",
            "F Car Right Knob CCW",
            "远光灯切换 (K)",
            "High Beam Headlights Toggle (K)"),
        "car.pull" => (
            "B 汽车右侧拉手",
            "B Car Right Pull-Cord",
            "引擎点火 / 熄火 (拉一下启动·再拉熄火，E)",
            "Engine Start / Stop (Pull to toggle, E)"),
        "wheel.key.ZR" => (
            "汽车钥匙 肩键 (ZR)",
            "Car Key Shoulder (ZR)",
            "驾驶室视角一键回正 (Num 5)",
            "Interior Camera Recenter (Num 5)"),
        "aux.key.R" => (
            "飞机钥匙 顶部键 (R)",
            "Plane Key Top Button (R)",
            "定速巡航开关 (C)",
            "Cruise Control Toggle (C)"),
        "pedal.key.ZL" => (
            "踏板左手柄 肩键 (ZL)",
            "Pedal Left Joy-Con Shoulder (ZL)",
            "世界大地图 (M)",
            "World Map Toggle (M)"),
        "aux.plane.trigger" => (
            "飞机摇杆 前扳机 (射击键)",
            "Plane Stick Front Trigger (Fire)",
            "升降提升桥 (U)",
            "Lift / Drop Tag Axle (U)"),
        "aux.key.B" => (
            "飞机钥匙 B键 (下)",
            "Plane Key B Button (Bottom)",
            "驻车手刹开关 (Space)",
            "Parking Brake Toggle (Space)"),
        "aux.key.A" => (
            "飞机钥匙 A键 (右)",
            "Plane Key A Button (Right)",
            "确认互动：加油/交货/收费站 (Enter)",
            "Activate / Confirm: Fuel, Freight, Toll (Enter)"),
        "aux.key.X" => (
            "飞机钥匙 X键 (上)",
            "Plane Key X Button (Top)",
            "挂车连接 / 脱钩 (T)",
            "Trailer Attach / Detach (T)"),
        "aux.key.Y" => (
            "飞机钥匙 Y键 (左)",
            "Plane Key Y Button (Left)",
            "双闪危险报警灯 (F)",
            "Hazard Warning Flashers (F)"),
        "aux.key.ZR" => (
            "飞机钥匙 肩键 (ZR)",
            "Plane Key Shoulder (ZR)",
            "发动机制动 (按住长下坡控速，B)",
            "Engine Brake (Hold on downhill, B)"),
        "aux.key.Plus" => (
            "飞机钥匙 加号键 (+)",
            "Plane Key Plus (+)",
            "导航顾问地图缩放切换 (F5)",
            "Route Advisor Map Zoom Cycle (F5)"),
        "aux.key.Home" => (
            "飞机钥匙 Home键",
            "Plane Key Home Button",
            "差速锁开关 (泥地脱困，V)",
            "Differential Lock Toggle (V)"),
        "aux.stick.left" => (
            "飞机钥匙 摇杆左推",
            "Plane Key Stick Left",
            "向左转头看路口 (按住，Num /)",
            "Look Left at Intersection (Hold, Num /)"),
        "aux.stick.right" => (
            "飞机钥匙 摇杆右推",
            "Plane Key Stick Right",
            "向右转头看右后视镜 (按住，Num *)",
            "Look Right at Mirror (Hold, Num *)"),
        "aux.key.Stick" => (
            "飞机钥匙 摇杆按下 (R3)",
            "Plane Key Stick Press (R3)",
            "驾驶室视角一键回正 (Num 5)",
            "Interior Camera Recenter (Num 5)"),
        "aux.stick.up" => (
            "飞机钥匙 摇杆上推",
            "Plane Key Stick Up",
            "定速巡航提速 +5 km/h",
            "Cruise Control Speed +5 km/h"),
        "aux.stick.down" => (
            "飞机钥匙 摇杆下推",
            "Plane Key Stick Down",
            "定速巡航减速 -5 km/h",
            "Cruise Control Speed -5 km/h"),
        "wheel.key.X" => (
            "汽车钥匙 X键",
            "Car Key X Button",
            "气喇叭 (按住，N)",
            "Air Horn (Hold, N)"),
        "wheel.key.Y" => (
            "汽车钥匙 Y键",
            "Car Key Y Button",
            "远光闪灯 / 超车提示 (按住，J)",
            "Light Horn / Flash High Beam (Hold, J)"),
        "wheel.key.A" => (
            "汽车钥匙 A键",
            "Car Key A Button",
            "车载仪表盘行车电脑翻页 (I)",
            "Dashboard Info Display Cycle (I)"),
        "wheel.key.B" => (
            "汽车钥匙 B键",
            "Car Key B Button",
            "车内 / 车外跟车视角切换 (9)",
            "Interior / Chase Camera Toggle (9)"),
        "wheel.key.Plus" => (
            "汽车钥匙 加号键 (+)",
            "Car Key Plus (+)",
            "暂停菜单 (Esc)",
            "Pause Menu (Esc)"),
        "wheel.key.Home" => ("汽车钥匙 Home键", "Car Key Home Button", "自定义功能", "Custom Action"),
        "wheel.key.Stick" => ("汽车钥匙 摇杆按下 (R3)", "Car Key Stick Press (R3)", "自定义功能", "Custom Action"),
        "pedal.key.L" => ("踏板左手柄 顶部键 (L)", "Pedal Left Joy-Con Top (L)", "自定义功能", "Custom Action"),
        "pedal.key.Capture" => ("踏板左手柄 截图键", "Pedal Left Joy-Con Capture", "截图 / 自定义", "Screenshot / Custom"),
        "pedal.key.Stick" => ("踏板左手柄 摇杆按下 (L3)", "Pedal Left Joy-Con Stick Press (L3)", "自定义功能", "Custom Action"),
        _ => (actionId, actionId, "", "")
    };

    public static (string ZhFunction, string EnFunction) GetPresetActionFunction(string profileId, string actionId)
    {
        if (string.Equals(profileId, "fh6-xbox", StringComparison.OrdinalIgnoreCase)
            || string.Equals(profileId, "fh6-vjoy", StringComparison.OrdinalIgnoreCase))
        {
            return actionId switch
            {
                "car.sideLever" => ("驱动刹车轴 (若选 B 拉手刹车则自动转作手刹 A)", "Brake axis (or Handbrake A when Pull B is brake)"),
                "car.pull" => ("手刹漂移 / 菜单X (拉住手刹，Xbox A)", "Handbrake Drift (Hold, Xbox A)"),
                "car.leftPaddle" => ("降挡 / 2手柄倒带·菜单返回 (Xbox X)", "Shift Down / 2-JC Rewind & Cancel (Xbox X)"),
                "car.rightPaddle" => ("升挡 / 2手柄进赛事·菜单确认 (Xbox B)", "Shift Up / 2-JC Activate & OK (Xbox B)"),
                "car.leftKnob.cw" => ("切电台 / 2手柄菜单右切页·倒带", "Next Radio / 2-JC Next Tab & Rewind"),
                "car.leftKnob.ccw" => ("上一电台 / 2手柄菜单左切页 (LB)", "Prev Radio / 2-JC Prev Tab (LB)"),
                "car.rightKnob.cw" => ("捉迷藏专用 (防转向抖动误切视角)", "Hide & Seek Only (No Camera Jitter)"),
                "car.rightKnob.ccw" => ("已禁用 (单键容错模式防撞键)", "Disabled (Single-Pulse Fallback)"),
                "aux.plane.trigger" => ("一键时光倒带 Rewind (3手柄，Xbox Y)", "Rewind (3-JC, Xbox Y)"),
                "aux.shift.up" => ("飞机右拨升挡 (保留可选)", "Plane Tilt Right Shift Up (Optional)"),
                "aux.shift.down" => ("飞机左拨降挡 (保留可选)", "Plane Tilt Left Shift Down (Optional)"),
                "aux.key.A" => ("手刹 / 菜单确认 (Xbox A)", "Handbrake / Confirm (Xbox A)"),
                "aux.key.B" => ("升挡 / 菜单返回 (Xbox B)", "Shift Up / Back (Xbox B)"),
                "aux.key.X" => ("降挡 / 进入赛事 (Xbox X)", "Shift Down / Enter Event (Xbox X)"),
                "aux.key.Y" => ("倒带 / 地图筛选 (Xbox Y)", "Rewind / Map Filter (Xbox Y)"),
                "aux.key.R" => ("切换视角 (Xbox RB)", "Change Camera (Xbox RB)"),
                "aux.key.ZR" => ("离合器 / 快捷菜单左页 (Xbox LB)", "Clutch / Prev Tab (Xbox LB)"),
                "aux.key.Plus" => ("暂停菜单 (Xbox Menu)", "Pause Menu (Xbox Menu)"),
                "aux.key.Home" => ("世界大地图 / 视角 (Xbox View)", "Map / View (Xbox View)"),
                "aux.key.Stick" => ("激活 / 喇叭 / 遥测 (Xbox R3)", "Activate / Telemetry (Xbox R3)"),
                "aux.stick.left" => ("自由环顾视角左 (Xbox 模式走右摇杆)", "Look Left (Right Stick in Xbox Mode)"),
                "aux.stick.right" => ("自由环顾视角右 (Xbox 模式走右摇杆)", "Look Right (Right Stick in Xbox Mode)"),
                "aux.stick.up" => ("自由环顾视角上 (Xbox 模式走右摇杆)", "Look Up (Right Stick in Xbox Mode)"),
                "aux.stick.down" => ("自由环顾视角下 (Xbox 模式走右摇杆)", "Look Down (Right Stick in Xbox Mode)"),
                "wheel.key.R" => ("钥匙外露键：3手柄喇叭 / 2手柄暂停菜单", "Exposed Key Btn: 3-JC Horn / 2-JC Pause Menu"),
                "wheel.key.ZR" => ("世界大地图 / View 键 (Xbox View)", "World Map / View (Xbox View)"),
                "wheel.key.A" => ("手刹 / 菜单确认 (2手柄备用，Xbox A)", "Handbrake / Confirm (2-JC, Xbox A)"),
                "wheel.key.B" => ("升挡 / 菜单返回 (2手柄备用，Xbox B)", "Shift Up / Back (2-JC, Xbox B)"),
                "wheel.key.X" => ("降挡 / 互动 (2手柄备用，Xbox X)", "Shift Down / Interact (2-JC, Xbox X)"),
                "wheel.key.Y" => ("倒带 Rewind (2手柄备用，Xbox Y)", "Rewind (2-JC, Xbox Y)"),
                "wheel.key.Plus" => ("暂停菜单 (Xbox Menu)", "Pause Menu (Xbox Menu)"),
                "pedal.key.ZL" => ("拍照模式 / 十字键上 (DPad Up)", "Photo Mode / D-Pad Up"),
                "pedal.key.Minus" => ("ANNA 导航 / 十字键下 (DPad Down)", "ANNA / D-Pad Down"),
                _ => ("自定义功能", "Custom Action")
            };
        }

        if (string.Equals(profileId, "generic-sim", StringComparison.OrdinalIgnoreCase))
        {
            return actionId switch
            {
                "car.sideLever" => ("刹车轴 Rz (下拨刹车·拨回即松)", "Brake Axis Rz (Pull to brake)"),
                "car.pull" => ("手刹 (按住拉手刹)", "Handbrake (Hold)"),
                "car.leftPaddle" => ("降挡拨片 / 左转向灯", "Shift Down / Left Indicator"),
                "car.rightPaddle" => ("升挡拨片 / 右转向灯", "Shift Up / Right Indicator"),
                "car.leftKnob.cw" => ("雨刷 / TCS +", "Wipers / TCS +"),
                "car.leftKnob.ccw" => ("雨刷降 / TCS -", "Wipers Down / TCS -"),
                "car.rightKnob.cw" => ("车灯 / ABS +", "Lights / ABS +"),
                "car.rightKnob.ccw" => ("远光 / ABS -", "High Beam / ABS -"),
                "aux.plane.trigger" => ("氮气 / 倒带 / 辅助触发", "Nitro / Rewind / Aux Trigger"),
                "wheel.key.R" => ("喇叭 / 闪灯", "Horn / Flash"),
                "wheel.key.ZR" => ("视角回正 / 切换视角", "Recenter / Change Camera"),
                "wheel.key.Plus" => ("暂停菜单", "Pause Menu"),
                _ => ("通用可自定义按钮", "Generic Custom Button")
            };
        }

        var ets2 = GetActionText(actionId);
        return (ets2.ZhFunction, ets2.EnFunction);
    }

    public static ControllerMappingProfile CreatePreset(string? profileId) => (profileId ?? "ets2").ToLowerInvariant() switch
    {
        "ats" => CreateDefaultAts(),
        "fh6-xbox" => CreateDefaultForzaHorizon6Xbox(),
        "fh6-vjoy" => CreateDefaultForzaHorizon6VJoy(),
        "generic-sim" => CreateDefaultGenericSim(),
        _ => CreateDefaultEts2()
    };

    public static ControllerMappingProfile CreateDefaultEts2() => new()
    {
        Version = 2,
        ProfileId = "ets2",
        ProfileName = "欧洲卡车模拟 2 (ETS2 · vJoy 32键)",
        OutputBackend = OutputBackendKind.VJoy,
        GameIntegration = GameIntegrationKind.Ets2,
        SteeringRangeDegrees = 900.0,
        SteeringGamma = 1.0,
        BrakeCutsThrottle = true,
        AuxStickAsXboxRightStick = false,
        SetupMode = ControllerSetupMode.ThreeController,
        TwoControllerBrake = TwoControllerBrakeMode.CarSideLeverHold,
        Transmission = Ets2TransmissionOption.SimpleAutomatic,
        SimpleAutoHoldToReverse = true,
        InvertAuxShiftDirections = false,
        EnableAuxPlaneTriggerIr = true,
        SwapLeftRightPaddles = false,
        LeftKnobSinglePulseFallback = false,
        RightKnobSinglePulseFallback = true,
        Bindings =
        [
            // Core Car cardboard & primary driving controls (Buttons 1..14 + Rz brake/reverse axis)
            new("car.sideLever", "A 左侧独立拨杆 (刹车兼倒车杆)", "已直接驱动刹车/倒车轴 Rz (下拨刹停·摁住自动转倒车·拨回即停)", 0, ButtonBindBehavior.Hold),
            new("wheel.key.R", "汽车钥匙 顶部键 (R)", "电喇叭 (按住，H)", 1, ButtonBindBehavior.Hold),
            new("car.leftPaddle", "C 汽车左上拨杆", "左转向灯 ([)", 2, ButtonBindBehavior.PulseOnPress),
            new("car.rightPaddle", "D 汽车右上拨杆", "右转向灯 (])", 3, ButtonBindBehavior.PulseOnPress),
            new("pedal.key.Minus", "踏板左手柄 减号键 (-)", "车顶警示旋转灯 (O)", 4, ButtonBindBehavior.PulseOnPress),
            new("car.leftKnob.cw", "E 汽车左旋钮正转", "雨刷升档 / 切换 (P)", 5, ButtonBindBehavior.PulseOnPress),
            new("car.rightKnob.cw", "F 汽车右旋钮正转 (含容错)", "灯光模式循环 (示廓/近光，L)", 6, ButtonBindBehavior.PulseOnPress),
            new("aux.shift.up", "飞机摇杆 向右拨", "挂前进D挡 / 升挡 (Left Shift)", 7, ButtonBindBehavior.PulseOnPress),
            new("aux.shift.down", "飞机摇杆 向左拨", "挂空挡N·倒车R挡 / 降挡 (Left Ctrl)", 8, ButtonBindBehavior.PulseOnPress),
            new("car.leftKnob.ccw", "E 汽车左旋钮反转", "雨刷降档", 9, ButtonBindBehavior.PulseOnPress),
            new("car.rightKnob.ccw", "F 汽车右旋钮反转", "远光灯切换 (K)", 10, ButtonBindBehavior.PulseOnPress),
            new("car.pull", "B 汽车右侧拉手", "引擎点火 / 熄火 (拉一下启动·再拉熄火，E)", 11, ButtonBindBehavior.PulseOnPress),
            new("wheel.key.ZR", "汽车钥匙 肩键 (ZR)", "驾驶室视角一键回正 (Num 5)", 12, ButtonBindBehavior.PulseOnPress),
            new("aux.key.R", "飞机钥匙 顶部键 (R)", "定速巡航开关 (C)", 13, ButtonBindBehavior.PulseOnPress),
            new("pedal.key.ZL", "踏板左手柄 肩键 (ZL)", "世界大地图 (M)", 14, ButtonBindBehavior.PulseOnPress),

            // Plane front trigger ("射击键") + exposed Plane Key cabin console (Buttons 15..27)
            new("aux.plane.trigger", "飞机摇杆 前扳机 (射击键)", "升降提升桥 (U)", 15, ButtonBindBehavior.PulseOnPress),
            new("aux.key.B", "飞机钥匙 B键 (下)", "驻车手刹开关 (Space)", 16, ButtonBindBehavior.PulseOnPress),
            new("aux.key.A", "飞机钥匙 A键 (右)", "确认互动：加油/交货/收费站 (Enter)", 17, ButtonBindBehavior.Hold),
            new("aux.key.X", "飞机钥匙 X键 (上)", "挂车连接 / 脱钩 (T)", 18, ButtonBindBehavior.PulseOnPress),
            new("aux.key.Y", "飞机钥匙 Y键 (左)", "双闪危险报警灯 (F)", 19, ButtonBindBehavior.PulseOnPress),
            new("aux.key.ZR", "飞机钥匙 肩键 (ZR)", "发动机制动 (按住长下坡控速，B)", 20, ButtonBindBehavior.Hold),
            new("aux.key.Plus", "飞机钥匙 加号键 (+)", "导航顾问地图缩放切换 (F5)", 21, ButtonBindBehavior.PulseOnPress),
            new("aux.key.Home", "飞机钥匙 Home键", "差速锁开关 (泥地脱困，V)", 22, ButtonBindBehavior.PulseOnPress),
            new("aux.stick.left", "飞机钥匙 摇杆左推", "向左转头看路口 (按住，Num /)", 23, ButtonBindBehavior.Hold),
            new("aux.stick.right", "飞机钥匙 摇杆右推", "向右转头看右后视镜 (按住，Num *)", 24, ButtonBindBehavior.Hold),
            new("aux.key.Stick", "飞机钥匙 摇杆按下 (R3)", "驾驶室视角一键回正 (Num 5)", 25, ButtonBindBehavior.PulseOnPress),
            new("aux.stick.up", "飞机钥匙 摇杆上推", "定速巡航提速 +5 km/h", 26, ButtonBindBehavior.PulseOnPress),
            new("aux.stick.down", "飞机钥匙 摇杆下推", "定速巡航减速 -5 km/h", 27, ButtonBindBehavior.PulseOnPress),

            // Exposed Car Wheel Key face buttons (Buttons 28..32)
            new("wheel.key.X", "汽车钥匙 X键", "气喇叭 (按住，N)", 28, ButtonBindBehavior.Hold),
            new("wheel.key.Y", "汽车钥匙 Y键", "远光闪灯 / 超车提示 (按住，J)", 29, ButtonBindBehavior.Hold),
            new("wheel.key.A", "汽车钥匙 A键", "车载仪表盘行车电脑翻页 (I)", 30, ButtonBindBehavior.PulseOnPress),
            new("wheel.key.B", "汽车钥匙 B键", "车内 / 车外跟车视角切换 (9)", 31, ButtonBindBehavior.PulseOnPress),
            new("wheel.key.Plus", "汽车钥匙 加号键 (+)", "暂停菜单 (Esc)", 32, ButtonBindBehavior.PulseOnPress)
        ]
    };

    public static ControllerMappingProfile CreateDefaultAts()
    {
        var p = CreateDefaultEts2();
        p.ProfileId = "ats";
        p.ProfileName = "美国卡车模拟 (ATS · vJoy 32键)";
        p.GameIntegration = GameIntegrationKind.Ats;
        return p;
    }

    public static ControllerMappingProfile CreateDefaultForzaHorizon6Xbox() => new()
    {
        Version = 2,
        ProfileId = "fh6-xbox",
        ProfileName = "极限竞速：地平线 6 (Xbox 免绑键推荐)",
        OutputBackend = OutputBackendKind.Xbox360,
        GameIntegration = GameIntegrationKind.None,
        SteeringRangeDegrees = 360.0,
        SteeringGamma = 1.0,
        SteeringAntiDeadzone = 0.08,
        BrakeCutsThrottle = false,
        AuxStickAsXboxRightStick = true,
        SetupMode = ControllerSetupMode.ThreeController,
        TwoControllerBrake = TwoControllerBrakeMode.CarSideLeverHold,
        Transmission = Ets2TransmissionOption.SimpleAutomatic,
        SimpleAutoHoldToReverse = false,
        InvertAuxShiftDirections = false,
        EnableAuxPlaneTriggerIr = true,
        SwapLeftRightPaddles = false,
        LeftKnobSinglePulseFallback = false,
        RightKnobSinglePulseFallback = true,
        Bindings =
        [
            BuildPresetBinding("fh6-xbox", "car.sideLever", 10, ButtonBindBehavior.Hold, XboxControlTarget.A),
            BuildPresetBinding("fh6-xbox", "car.pull", 11, ButtonBindBehavior.Hold, XboxControlTarget.A),
            BuildPresetBinding("fh6-xbox", "car.leftPaddle", 2, ButtonBindBehavior.PulseOnPress, XboxControlTarget.X),
            BuildPresetBinding("fh6-xbox", "car.rightPaddle", 3, ButtonBindBehavior.PulseOnPress, XboxControlTarget.B),
            BuildPresetBinding("fh6-xbox", "car.leftKnob.cw", 5, ButtonBindBehavior.PulseOnPress, XboxControlTarget.DPadRight),
            BuildPresetBinding("fh6-xbox", "car.leftKnob.ccw", 9, ButtonBindBehavior.PulseOnPress, XboxControlTarget.DPadLeft),
            BuildPresetBinding("fh6-xbox", "car.rightKnob.cw", 6, ButtonBindBehavior.PulseOnPress, XboxControlTarget.None),
            BuildPresetBinding("fh6-xbox", "car.rightKnob.ccw", 0, ButtonBindBehavior.PulseOnPress, XboxControlTarget.None),
            BuildPresetBinding("fh6-xbox", "aux.plane.trigger", 15, ButtonBindBehavior.PulseOnPress, XboxControlTarget.Y),
            BuildPresetBinding("fh6-xbox", "aux.shift.up", 7, ButtonBindBehavior.PulseOnPress, XboxControlTarget.B),
            BuildPresetBinding("fh6-xbox", "aux.shift.down", 8, ButtonBindBehavior.PulseOnPress, XboxControlTarget.X),
            BuildPresetBinding("fh6-xbox", "aux.key.A", 17, ButtonBindBehavior.Hold, XboxControlTarget.A),
            BuildPresetBinding("fh6-xbox", "aux.key.B", 16, ButtonBindBehavior.Hold, XboxControlTarget.B),
            BuildPresetBinding("fh6-xbox", "aux.key.X", 18, ButtonBindBehavior.Hold, XboxControlTarget.X),
            BuildPresetBinding("fh6-xbox", "aux.key.Y", 19, ButtonBindBehavior.Hold, XboxControlTarget.Y),
            BuildPresetBinding("fh6-xbox", "aux.key.R", 13, ButtonBindBehavior.PulseOnPress, XboxControlTarget.RightShoulder),
            BuildPresetBinding("fh6-xbox", "aux.key.ZR", 20, ButtonBindBehavior.Hold, XboxControlTarget.LeftShoulder),
            BuildPresetBinding("fh6-xbox", "aux.key.Plus", 21, ButtonBindBehavior.PulseOnPress, XboxControlTarget.Start),
            BuildPresetBinding("fh6-xbox", "aux.key.Home", 22, ButtonBindBehavior.PulseOnPress, XboxControlTarget.Back),
            BuildPresetBinding("fh6-xbox", "aux.key.Stick", 25, ButtonBindBehavior.PulseOnPress, XboxControlTarget.RightThumb),
            BuildPresetBinding("fh6-xbox", "aux.stick.left", 23, ButtonBindBehavior.Hold, XboxControlTarget.DPadLeft),
            BuildPresetBinding("fh6-xbox", "aux.stick.right", 24, ButtonBindBehavior.Hold, XboxControlTarget.DPadRight),
            BuildPresetBinding("fh6-xbox", "aux.stick.up", 26, ButtonBindBehavior.Hold, XboxControlTarget.DPadUp),
            BuildPresetBinding("fh6-xbox", "aux.stick.down", 27, ButtonBindBehavior.Hold, XboxControlTarget.DPadDown),
            BuildPresetBinding("fh6-xbox", "wheel.key.R", 1, ButtonBindBehavior.Hold, XboxControlTarget.LeftThumb),
            BuildPresetBinding("fh6-xbox", "wheel.key.ZR", 12, ButtonBindBehavior.PulseOnPress, XboxControlTarget.Back),
            BuildPresetBinding("fh6-xbox", "wheel.key.A", 30, ButtonBindBehavior.Hold, XboxControlTarget.A),
            BuildPresetBinding("fh6-xbox", "wheel.key.B", 31, ButtonBindBehavior.Hold, XboxControlTarget.B),
            BuildPresetBinding("fh6-xbox", "wheel.key.X", 28, ButtonBindBehavior.Hold, XboxControlTarget.X),
            BuildPresetBinding("fh6-xbox", "wheel.key.Y", 29, ButtonBindBehavior.Hold, XboxControlTarget.Y),
            BuildPresetBinding("fh6-xbox", "wheel.key.Plus", 32, ButtonBindBehavior.PulseOnPress, XboxControlTarget.Start),
            BuildPresetBinding("fh6-xbox", "pedal.key.ZL", 14, ButtonBindBehavior.PulseOnPress, XboxControlTarget.DPadUp),
            BuildPresetBinding("fh6-xbox", "pedal.key.Minus", 4, ButtonBindBehavior.PulseOnPress, XboxControlTarget.DPadDown)
        ]
    };

    public static ControllerMappingProfile CreateDefaultForzaHorizon6VJoy()
    {
        var p = CreateDefaultForzaHorizon6Xbox();
        p.ProfileId = "fh6-vjoy";
        p.ProfileName = "极限竞速：地平线 6 (vJoy 方向盘模式)";
        p.OutputBackend = OutputBackendKind.VJoy;
        p.SteeringRangeDegrees = 270.0;
        p.SteeringGamma = 1.55;
        p.SteeringAntiDeadzone = 0.0;
        p.SoftOverRotateReturn = true;
        p.AuxStickAsXboxRightStick = false;
        return p;
    }

    public static ControllerMappingProfile CreateDefaultGenericSim()
    {
        var p = CreateDefaultForzaHorizon6VJoy();
        p.ProfileId = "generic-sim";
        p.ProfileName = "通用赛车 / 模拟驾驶 (vJoy)";
        p.SteeringRangeDegrees = 540.0;
        p.SteeringGamma = 1.0;
        p.SoftOverRotateReturn = false;
        p.Bindings = p.Bindings.Select(b =>
        {
            var fn = GetPresetActionFunction("generic-sim", b.ActionId);
            return b with { Ets2Function = fn.ZhFunction };
        }).ToList();
        return p;
    }

    private static LogicalBinding BuildPresetBinding(
        string profileId, string actionId, int vJoyBtn, ButtonBindBehavior behavior, XboxControlTarget xboxTarget)
    {
        var txt = GetActionText(actionId);
        var fn = GetPresetActionFunction(profileId, actionId);
        return new(actionId, txt.ZhName, fn.ZhFunction, vJoyBtn, behavior, xboxTarget);
    }

    public CarMechanismConfig ToMechanismConfig() => new(
        SwapLeftRightPaddles: SwapLeftRightPaddles,
        LeftKnobSinglePulseFallback: LeftKnobSinglePulseFallback,
        RightKnobSinglePulseFallback: RightKnobSinglePulseFallback);

    public IReadOnlyList<string> FindConflicts(bool english = false)
    {
        if (OutputBackend == OutputBackendKind.Xbox360)
            return [];

        var sep = english ? ", " : "、";
        var duplicates = Bindings
            .Where(b => b.VJoyButton > 0)
            .GroupBy(b => b.VJoyButton)
            .Where(g => g.Count() > 1)
            .Select(g =>
            {
                var names = string.Join(sep, g.Select(x =>
                {
                    var t = GetActionText(x.ActionId);
                    return english ? t.EnName : x.DisplayName;
                }));
                return english
                    ? $"vJoy Button {g.Key} is assigned to multiple actions: {names}"
                    : $"vJoy 按钮 {g.Key} 同时被分配给：{names}";
            })
            .ToArray();
        return duplicates;
    }

    public static ControllerMappingProfile LoadOrDefault(string path, string? fallbackProfileId = null)
    {
        var fallback = CreatePreset(fallbackProfileId);
        if (!File.Exists(path)) return fallback;
        if (new FileInfo(path).Length > 131_072) throw new InvalidDataException("Mapping profile is too large.");
        var loaded = JsonSerializer.Deserialize<ControllerMappingProfile>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
        if (loaded is null || loaded.Version is not (1 or 2)) return fallback;

        var wasLegacyV1 = loaded.Version == 1;
        if (wasLegacyV1)
        {
            loaded.Version = 2;
            loaded.ProfileId = string.IsNullOrWhiteSpace(fallbackProfileId) ? "ets2" : fallbackProfileId;
            loaded.ProfileName = GetLocalizedPresetName(loaded.ProfileId, loaded.ProfileName, english: false);
            loaded.OutputBackend = OutputBackendKind.VJoy;
            loaded.GameIntegration = string.Equals(loaded.ProfileId, "ats", StringComparison.OrdinalIgnoreCase)
                ? GameIntegrationKind.Ats
                : GameIntegrationKind.Ets2;
            loaded.SteeringRangeDegrees = 900.0;
            loaded.SteeringGamma = 1.0;
            loaded.BrakeCutsThrottle = true;
            loaded.AuxStickAsXboxRightStick = false;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(loaded.ProfileId))
                loaded.ProfileId = fallback.ProfileId;
            if (string.IsNullOrWhiteSpace(loaded.ProfileName))
                loaded.ProfileName = GetLocalizedPresetName(loaded.ProfileId, null, english: false);
            loaded.SteeringRangeDegrees = double.IsFinite(loaded.SteeringRangeDegrees)
                ? Math.Clamp(loaded.SteeringRangeDegrees, 90.0, 2880.0)
                : fallback.SteeringRangeDegrees;
            loaded.SteeringGamma = double.IsFinite(loaded.SteeringGamma)
                ? Math.Clamp(loaded.SteeringGamma, 0.5, 3.0)
                : fallback.SteeringGamma;
        }
        loaded.SteeringAntiDeadzone = double.IsFinite(loaded.SteeringAntiDeadzone)
            ? Math.Clamp(loaded.SteeringAntiDeadzone, 0.0, 0.30)
            : 0.0;

        var defaults = CreatePreset(loaded.ProfileId);
        var usedButtons = loaded.Bindings.Where(b => b.VJoyButton > 0).Select(b => b.VJoyButton).ToHashSet();
        foreach (var def in defaults.Bindings)
        {
            if (loaded.Bindings.Any(b => string.Equals(b.ActionId, def.ActionId, StringComparison.Ordinal))) continue;
            var btn = def.VJoyButton > 0 && usedButtons.Contains(def.VJoyButton) ? 0 : def.VJoyButton;
            if (btn > 0) usedButtons.Add(btn);
            loaded.Bindings.Add(def with { VJoyButton = btn });
        }
        for (var i = 0; i < loaded.Bindings.Count; i++)
        {
            var b = loaded.Bindings[i];
            if (b.VJoyButton is < 0 or > 32)
                loaded.Bindings[i] = b with { VJoyButton = Math.Clamp(b.VJoyButton, 0, 32) };
        }
        return loaded;
    }

    public void Save(string path)
    {
        Version = 2;
        path = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(path) ?? throw new ArgumentException("Invalid profile path.", nameof(path));
        Directory.CreateDirectory(dir);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}

public sealed record AggregatedDiagnostics(
    bool ReadyToArm,
    string ReadinessMessage,
    double Steering,
    double Throttle,
    double Brake,
    uint HeldButtons,
    IReadOnlyList<int> PulsedButtons,
    uint XboxButtons = 0,
    double RightStickX = 0,
    double RightStickY = 0);

/// <summary>
/// Combines Wheel (R1), Pedal (L1), optional Aux Plane (R2), Car IR mechanisms (A–F),
/// Plane IR trigger, and all exposed Joy-Con physical buttons & thumbsticks into ControlSnapshots.
/// </summary>
public sealed class DrivingControllerAggregator
{
    // Right Joy-Con buttons (data[3], data[4])
    public const uint RightButtonY = 0x000001u;
    public const uint RightButtonX = 0x000002u;
    public const uint RightButtonB = 0x000004u;
    public const uint RightButtonA = 0x000008u;
    public const uint RightButtonSR = 0x000010u;
    public const uint RightButtonSL = 0x000020u;
    public const uint RightButtonR = 0x000040u;
    public const uint RightButtonZR = 0x000080u;
    public const uint RightButtonPlus = 0x000200u;
    public const uint RightStickPress = 0x000400u;
    public const uint RightButtonHome = 0x001000u;

    // Left Joy-Con buttons (data[4], data[5])
    public const uint LeftButtonMinus = 0x000100u;
    public const uint LeftStickPress = 0x000800u;
    public const uint LeftButtonCapture = 0x002000u;
    public const uint LeftDpadDown = 0x010000u;
    public const uint LeftDpadUp = 0x020000u;
    public const uint LeftDpadRight = 0x040000u;
    public const uint LeftDpadLeft = 0x080000u;
    public const uint LeftButtonL = 0x400000u;
    public const uint LeftButtonZL = 0x800000u;

    private sealed class StickDirectionLatch
    {
        private const double ActivateCounts = 680.0;
        private const double ReleaseCounts = 420.0;
        private const double AnalogDeadzoneCounts = 150.0;
        private const double AnalogSpanCounts = 1150.0;

        private double centerX = 2048.0;
        private double centerY = 2048.0;
        private bool centerSeeded;
        public bool Left { get; private set; }
        public bool Right { get; private set; }
        public bool Up { get; private set; }
        public bool Down { get; private set; }
        public double AxisX { get; private set; }
        public double AxisY { get; private set; }

        public void Reset()
        {
            centerX = 2048.0;
            centerY = 2048.0;
            centerSeeded = false;
            Left = Right = Up = Down = false;
            AxisX = AxisY = 0;
        }

        public void Update(bool fresh, JoyStickState stick)
        {
            if (!fresh || stick.X is < 250 or > 3850 || stick.Y is < 250 or > 3850)
            {
                Left = Right = Up = Down = false;
                AxisX = AxisY = 0;
                return;
            }

            if (!centerSeeded && stick.X is >= 1450 and <= 2650 && stick.Y is >= 1450 and <= 2650)
            {
                centerX = stick.X;
                centerY = stick.Y;
                centerSeeded = true;
            }

            var dx = stick.X - centerX;
            var dy = stick.Y - centerY;
            if (centerSeeded && Math.Abs(dx) < 180.0 && Math.Abs(dy) < 180.0)
            {
                centerX = 0.96 * centerX + 0.04 * stick.X;
                centerY = 0.96 * centerY + 0.04 * stick.Y;
            }

            var horizDominant = Math.Abs(dx) >= Math.Abs(dy) * 0.72;
            var vertDominant = Math.Abs(dy) >= Math.Abs(dx) * 0.72;

            Left = Left ? dx <= -ReleaseCounts : (dx <= -ActivateCounts && horizDominant);
            Right = Right ? dx >= ReleaseCounts : (dx >= ActivateCounts && horizDominant);
            Up = Up ? dy >= ReleaseCounts : (dy >= ActivateCounts && vertDominant);
            Down = Down ? dy <= -ReleaseCounts : (dy <= -ActivateCounts && vertDominant);

            AxisX = NormalizeAxis(dx);
            AxisY = NormalizeAxis(dy);
        }

        private static double NormalizeAxis(double delta)
        {
            var mag = Math.Abs(delta);
            if (mag <= AnalogDeadzoneCounts) return 0;
            return Math.Clamp(Math.Sign(delta) * (mag - AnalogDeadzoneCounts) / (AnalogSpanCounts - AnalogDeadzoneCounts), -1.0, 1.0);
        }
    }

    private readonly long expiryUs;
    private Guid sessionId = Guid.NewGuid();
    private long sequence;
    private long nextEventId = 1;
    private long nextXboxEventId = 1;
    private bool armed;
    private long sideLeverHoldSinceUs;
    private readonly Dictionary<string, bool> previousHeldSource = new(StringComparer.Ordinal);
    private readonly Dictionary<int, long> bindAssistUntilUs = new();
    private readonly Dictionary<int, long> xboxBindAssistUntilUs = new();
    private BindAssistAxisKind bindAssistAxisKind;
    private long bindAssistAxisStartUs;
    private long bindAssistAxisEndUs;
    private readonly StickDirectionLatch wheelStickLatch = new();
    private readonly StickDirectionLatch pedalStickLatch = new();
    private readonly StickDirectionLatch auxStickLatch = new();
    private bool hasSoftSteeringState;
    private double softControlAngleDeg;
    private double lastRawRelativeDeg;

    public ControllerMappingProfile Profile { get; private set; }
    public bool Armed => armed;
    public Guid SessionId => sessionId;

    public DrivingControllerAggregator(ControllerMappingProfile? profile = null, long expiryUs = 150_000)
    {
        if (expiryUs <= 0) throw new ArgumentOutOfRangeException(nameof(expiryUs));
        this.expiryUs = expiryUs;
        Profile = profile ?? ControllerMappingProfile.CreateDefaultEts2();
    }

    public static DrivingControllerAggregator CreateForDriving(ControllerMappingProfile? profile = null) =>
        new(profile, expiryUs: 600_000);

    public static double ApplySteeringCurve(double rawSteering, double gamma, double antiDeadzone = 0.0)
    {
        var clamped = Math.Clamp(rawSteering, -1.0, 1.0);
        if (clamped == 0) return 0;
        var shaped = !double.IsFinite(gamma) || Math.Abs(gamma - 1.0) < 1e-6
            ? Math.Abs(clamped)
            : Math.Pow(Math.Abs(clamped), Math.Clamp(gamma, 0.5, 3.0));
        var a = double.IsFinite(antiDeadzone) ? Math.Clamp(antiDeadzone, 0.0, 0.30) : 0.0;
        return Math.Sign(clamped) * (a + (1 - a) * shaped);
    }

    /// <summary>Steering after the profile's curve; anti-deadzone only applies to the Xbox (gamepad) backend.</summary>
    public static double EffectiveSteering(ControllerMappingProfile profile, double rawSteering) =>
        ApplySteeringCurve(rawSteering, profile.SteeringGamma,
            profile.OutputBackend == OutputBackendKind.Xbox360 ? profile.SteeringAntiDeadzone : 0.0);

    public void TriggerBindAssistPulse(int vJoyButton, long nowUs, long durationUs = 400_000)
    {
        if (vJoyButton is < 1 or > 32 || nowUs <= 0 || durationUs <= 0) return;
        bindAssistUntilUs[vJoyButton] = nowUs + durationUs;
    }

    public void TriggerBindAssistXboxPulse(XboxControlTarget target, long nowUs, long durationUs = 400_000)
    {
        var idx = (int)target;
        if (idx is < 1 or > XboxControlBits.MaxTargetId || nowUs <= 0 || durationUs <= 0) return;
        xboxBindAssistUntilUs[idx] = nowUs + durationUs;
    }

    public void TriggerBindAssistAxisSweep(BindAssistAxisKind axis, long nowUs, long durationUs = 1_200_000)
    {
        if (axis == BindAssistAxisKind.None || nowUs <= 0 || durationUs <= 0) return;
        bindAssistAxisKind = axis;
        bindAssistAxisStartUs = nowUs;
        bindAssistAxisEndUs = nowUs + durationUs;
    }

    public void UpdateProfile(ControllerMappingProfile profile)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        previousHeldSource.Clear();
    }

    public void Disarm()
    {
        armed = false;
        sideLeverHoldSinceUs = 0;
        hasSoftSteeringState = false;
        softControlAngleDeg = 0;
        lastRawRelativeDeg = 0;
        previousHeldSource.Clear();
        wheelStickLatch.Reset();
        pedalStickLatch.Reset();
        auxStickLatch.Reset();
    }

    public void EmergencyStop()
    {
        armed = false;
        sideLeverHoldSinceUs = 0;
        hasSoftSteeringState = false;
        softControlAngleDeg = 0;
        lastRawRelativeDeg = 0;
        sessionId = Guid.NewGuid();
        sequence = 0;
        nextEventId = 1;
        nextXboxEventId = 1;
        bindAssistUntilUs.Clear();
        xboxBindAssistUntilUs.Clear();
        bindAssistAxisKind = BindAssistAxisKind.None;
        previousHeldSource.Clear();
        wheelStickLatch.Reset();
        pedalStickLatch.Reset();
        auxStickLatch.Reset();
    }

    public (bool Ok, string Message) TryArm(
        WheelTracking wheel, PedalTracking pedal, AuxTracking? aux, CarMechanismFrameState car, long nowUs, bool english = false)
    {
        var check = CheckReadiness(wheel, pedal, aux, car, nowUs, requireNeutral: true, english: english);
        if (!check.Ready) return (false, check.Reason);
        armed = true;
        bindAssistAxisKind = BindAssistAxisKind.None;
        previousHeldSource.Clear();
        return (true, english ? "Driving output enabled (Armed)" : "驾驶输出已启用 (Armed)");
    }

    public (bool Ready, string Reason) CheckReadiness(
        WheelTracking wheel, PedalTracking pedal, AuxTracking? aux, CarMechanismFrameState car,
        long nowUs, bool requireNeutral, bool english = false)
    {
        if (!wheel.Valid || !IsFresh(wheel.SourceUs, nowUs))
            return (false, english
                ? "Connect Right Joy-Con as 'wheel' and click 'Center Wheel'"
                : "请先连接 wheel 右手柄并点击“归中”");
        if (!pedal.Valid || !IsFresh(pedal.SourceUs, nowUs))
            return (false, english
                ? "Connect Left Joy-Con as 'pedal', release the pedal, and click 'Resume Pedal'"
                : "请先连接 pedal 左手柄、松开踏板并点击“恢复踏板”");

        var usesAuxTiltShifter = Profile.GameIntegration is GameIntegrationKind.Ets2 or GameIntegrationKind.Ats
            && Profile.Transmission != Ets2TransmissionOption.SimpleAutomatic;
        var needsAuxImu = Profile.SetupMode == ControllerSetupMode.ThreeController
            && (Profile.TwoControllerBrake == TwoControllerBrakeMode.AuxPlaneAnalog || usesAuxTiltShifter);
        if (needsAuxImu)
        {
            if (aux is not { Valid: true } a || !IsFresh(a.SourceUs, nowUs))
                return (false, english
                    ? "3-Controller Shifter mode: connect 2nd Right Joy-Con as 'aux' and click 'Resume Plane (aux)', or switch Transmission to 'Simple Automatic'"
                    : "3手柄换挡模式：请先连接 aux 右手柄（飞机槽）并点击“恢复飞机换挡 (aux)”，或将顶部挡位切为“简易自动挡”");
        }

        var (brake, _, _) = EvaluateBrake(wheel, pedal, aux, car, nowUs, allowHoldDip: false);

        if (requireNeutral)
        {
            if (Math.Abs(wheel.Steering) > 0.06)
                return (false, english
                    ? "Hold the steering wheel centered (within ±6%) before arming"
                    : "启用前请将方向盘回正（转向轴需在 ±6% 以内）");
            if (pedal.Throttle > 0.03)
                return (false, english
                    ? "Release the pedal completely (throttle must be 0%) before arming"
                    : "启用前请完全松开踏板（油门需为 0）");
            if (brake > 0.03)
            {
                return Profile.TwoControllerBrake == TwoControllerBrakeMode.CarSideLeverHold
                    ? (false, english
                        ? "Flip Car Left Side Lever A back UP to released position before arming"
                        : "启用前请将汽车左侧拨杆 A 拨回朝上松开位置（当前处于下拨刹车/倒车位）")
                    : (false, english
                        ? "Release the brake mechanism (Lever A / Pull-Cord B / Plane Stick) before arming"
                        : "启用前请松开刹车机构（左侧拨杆 A / 右侧拉手 B / 飞机摇杆）");
            }
        }

        if (english)
        {
            return (true, Profile.SetupMode == ControllerSetupMode.ThreeController
                ? (!usesAuxTiltShifter
                    ? "3-Controller Ready (Simple Auto: Plane acts as button box + trigger)"
                    : "3-Controller Ready")
                : "2-Controller Ready");
        }

        return (true, Profile.SetupMode == ControllerSetupMode.ThreeController
            ? (!usesAuxTiltShifter ? "3手柄就绪 (免摇杆校准：飞机作按键中控+射击键)" : "3手柄就绪")
            : "2手柄就绪");
    }

    private (double Brake, long BrakeSourceUs, bool BrakeRequired) EvaluateBrake(
        WheelTracking wheel, PedalTracking pedal, AuxTracking? aux, CarMechanismFrameState car, long nowUs, bool allowHoldDip)
    {
        var carLockedFresh = car.ReferenceLocked && car.SourceUs > 0 && nowUs - car.SourceUs <= 900_000;
        var wheelSrc = wheel.Valid ? wheel.SourceUs : 0;

        switch (Profile.TwoControllerBrake)
        {
            case TwoControllerBrakeMode.CarSideLeverHold:
                if (!carLockedFresh || !car.SideLeverActive)
                {
                    if (allowHoldDip) sideLeverHoldSinceUs = 0;
                    return (0.0, wheelSrc, true);
                }

                if (allowHoldDip && armed && pedal.Throttle <= 0.03
                    && Profile.GameIntegration is GameIntegrationKind.Ets2 or GameIntegrationKind.Ats
                    && Profile.Transmission == Ets2TransmissionOption.SimpleAutomatic
                    && Profile.SimpleAutoHoldToReverse)
                {
                    if (sideLeverHoldSinceUs <= 0 || nowUs < sideLeverHoldSinceUs)
                        sideLeverHoldSinceUs = nowUs;
                    var heldUs = nowUs - sideLeverHoldSinceUs;
                    // ETS2/ATS Simple Automatic (g_trans=0) brakes to 0 km/h and requires a brief brake release+re-apply edge
                    // once stationary to engage Reverse. Emitting brief 130 ms release dips at 1.25s and 2.85s lets holding
                    // lever A down seamlessly brake to a stop and automatically transition into Reverse!
                    if ((heldUs is >= 1_250_000 and < 1_380_000) || (heldUs is >= 2_850_000 and < 2_980_000))
                        return (0.0, wheelSrc, true);
                }
                else if (allowHoldDip && pedal.Throttle > 0.05)
                {
                    sideLeverHoldSinceUs = nowUs;
                }

                return (1.0, wheelSrc, true);

            case TwoControllerBrakeMode.CarPullAnalog:
                return (carLockedFresh ? Math.Clamp(car.PullPosition, 0, 1) : 0.0, wheelSrc, true);

            case TwoControllerBrakeMode.AuxPlaneAnalog:
                if (Profile.SetupMode == ControllerSetupMode.ThreeController)
                {
                    return aux is { Valid: true } a
                        ? (Math.Clamp(a.Position.Brake, 0, 1), a.SourceUs, true)
                        : (0.0, 0, true);
                }
                return (carLockedFresh && car.SideLeverActive ? 1.0 : 0.0, wheelSrc, true);

            case TwoControllerBrakeMode.KeyboardOrButton:
            default:
                return (0.0, 0, false);
        }
    }

    private double ComputeSteeringUnit(WheelTracking wheel)
    {
        if (!wheel.Valid)
        {
            hasSoftSteeringState = false;
            softControlAngleDeg = 0;
            lastRawRelativeDeg = 0;
            return 0;
        }

        if (!double.IsFinite(wheel.RelativeDegrees) || (wheel.RelativeDegrees == 0 && wheel.Steering != 0))
        {
            hasSoftSteeringState = false;
            return wheel.Steering;
        }

        var halfRange = Math.Clamp(Profile.SteeringRangeDegrees, 90.0, 2880.0) / 2.0;
        var theta = wheel.RelativeDegrees;
        double controlAngleDeg;
        if (!Profile.SoftOverRotateReturn)
        {
            hasSoftSteeringState = false;
            controlAngleDeg = Math.Clamp(theta, -halfRange, halfRange);
        }
        else if (!hasSoftSteeringState)
        {
            hasSoftSteeringState = true;
            lastRawRelativeDeg = theta;
            controlAngleDeg = softControlAngleDeg = Math.Clamp(theta, -halfRange, halfRange);
        }
        else
        {
            var prev = lastRawRelativeDeg;
            var dTheta = theta - prev;
            lastRawRelativeDeg = theta;
            if (Math.Abs(dTheta) > 90.0 || Math.Abs(theta) <= 0.25 || prev * theta <= 0)
            {
                softControlAngleDeg = Math.Clamp(theta, -halfRange, halfRange);
            }
            else if (prev * dTheta >= 0)
            {
                softControlAngleDeg = Math.Clamp(softControlAngleDeg + dTheta, -halfRange, halfRange);
            }
            else if (softControlAngleDeg * prev > 0 && Math.Abs(prev) > 0.25)
            {
                double slope;
                var absPrev = Math.Abs(prev);
                var absSoft = Math.Abs(softControlAngleDeg);
                var boundaryTarget = 0.30 * halfRange;
                if (absPrev > halfRange + 0.5 && absSoft > boundaryTarget)
                {
                    // Two-stage over-rotation return: unwind 70% of lock while returning back to ±halfRange
                    // so the car exits hairpins immediately, then glide linearly from 30% to 0 at physical 0°.
                    slope = Math.Max((absSoft - boundaryTarget) / (absPrev - halfRange), 1.0);
                }
                else
                {
                    slope = absSoft / absPrev;
                }

                softControlAngleDeg = Math.Clamp(
                    softControlAngleDeg + dTheta * slope,
                    -halfRange,
                    halfRange);
            }
            else
            {
                softControlAngleDeg = Math.Clamp(theta, -halfRange, halfRange);
            }
            controlAngleDeg = softControlAngleDeg;
        }

        var unit = Math.Clamp(controlAngleDeg / halfRange, -1.0, 1.0);
        // Preserve ETS2/ATS 900° 1% (±4.5°) center pocket untouched, while keeping a steady ±3.8° physical upright
        // rest zone on 270°/360° presets so the weightless non-FFB cardboard wheel tracks straight without drift.
        var deadzone = Math.Max(0.01, 3.8 / halfRange);
        return Math.Abs(unit) <= deadzone ? 0.0 : Math.Sign(unit) * (Math.Abs(unit) - deadzone) / (1.0 - deadzone);
    }

    public static XboxControlTarget ResolveEffectiveXboxTarget(ControllerMappingProfile profile, LogicalBinding bind)
    {
        if (profile.OutputBackend != OutputBackendKind.Xbox360
            || profile.SetupMode != ControllerSetupMode.TwoController)
            return bind.XboxTarget;

        // In 2-controller mode (aux Plane Joy-Con absent and Car Key face buttons covered by cardboard),
        // remap default 3-controller wheel controls so Pause (Start), Prev Tab (LB), and Rewind (Y) remain reachable.
        return (bind.ActionId, bind.XboxTarget) switch
        {
            ("wheel.key.R", XboxControlTarget.LeftThumb) => XboxControlTarget.Start,
            ("car.leftKnob.ccw", XboxControlTarget.DPadLeft) => XboxControlTarget.LeftShoulder,
            ("car.leftKnob.cw", XboxControlTarget.DPadRight) => XboxControlTarget.Y,
            _ => bind.XboxTarget
        };
    }

    public (ControlSnapshot Snapshot, AggregatedDiagnostics Diagnostics) BuildSnapshot(
        long nowUs,
        WheelTracking wheel, uint wheelButtons, long wheelButtonsUs,
        PedalTracking pedal, uint pedalButtons, long pedalButtonsUs,
        AuxTracking? aux, ShiftDirection? auxShiftPulse, uint auxButtons, long auxButtonsUs,
        CarMechanismFrameState car, bool carHasFreshEvents,
        JoyStickState wheelStick = default,
        JoyStickState pedalStick = default,
        JoyStickState auxStick = default,
        PlaneTriggerState? auxPlaneTrigger = null,
        bool auxTriggerHasFreshEvents = false)
    {
        var readiness = CheckReadiness(wheel, pedal, aux, car, nowUs, requireNeutral: false);
        var steering = wheel.Valid ? EffectiveSteering(Profile, ComputeSteeringUnit(wheel)) : 0;
        var throttle = pedal.Valid ? Math.Clamp(pedal.Throttle, 0, 1) : 0;

        var (brake, brakeSourceUs, brakeRequired) = EvaluateBrake(wheel, pedal, aux, car, nowUs, allowHoldDip: true);

        uint heldMask = 0;
        var events = new List<ButtonEvent>();
        var pulsedButtons = new List<int>();
        uint xboxHeldMask = 0;
        var xboxEvents = new List<ButtonEvent>();

        var wheelBtnFresh = IsFresh(wheelButtonsUs, nowUs);
        var pedalBtnFresh = IsFresh(pedalButtonsUs, nowUs);
        var auxBtnFresh = Profile.SetupMode == ControllerSetupMode.ThreeController && IsFresh(auxButtonsUs, nowUs);
        var usesAuxTiltShifter = Profile.GameIntegration is GameIntegrationKind.Ets2 or GameIntegrationKind.Ats
            && Profile.Transmission != Ets2TransmissionOption.SimpleAutomatic;
        var effectiveShiftPulse = usesAuxTiltShifter ? auxShiftPulse : null;

        wheelStickLatch.Update(wheelBtnFresh, wheelStick);
        pedalStickLatch.Update(pedalBtnFresh, pedalStick);
        auxStickLatch.Update(auxBtnFresh, auxStick);

        var useAuxStickAnalogLook = Profile.OutputBackend == OutputBackendKind.Xbox360 && Profile.AuxStickAsXboxRightStick;
        var rightStickX = useAuxStickAnalogLook ? auxStickLatch.AxisX : 0.0;
        var rightStickY = useAuxStickAnalogLook ? auxStickLatch.AxisY : 0.0;

        var carIrFresh = car.ReferenceLocked && car.SourceUs > 0 && nowUs - car.SourceUs <= 900_000;
        var irEventUs = carHasFreshEvents ? Math.Min(nowUs, Math.Max(car.SourceUs, wheelButtonsUs)) : 0;

        var trig = auxPlaneTrigger ?? PlaneTriggerState.Empty();
        var auxTrigFresh = Profile.SetupMode == ControllerSetupMode.ThreeController
            && trig.ReferenceLocked && trig.SourceUs > 0 && nowUs - trig.SourceUs <= 900_000;
        var auxTrigEventUs = auxTriggerHasFreshEvents ? Math.Min(nowUs, Math.Max(trig.SourceUs, auxButtonsUs)) : 0;

        var usePullAsAnalogBrake = Profile.TwoControllerBrake == TwoControllerBrakeMode.CarPullAnalog;
        var useSideLeverAsBrake = Profile.TwoControllerBrake == TwoControllerBrakeMode.CarSideLeverHold
            || (Profile.TwoControllerBrake == TwoControllerBrakeMode.AuxPlaneAnalog
                && Profile.SetupMode == ControllerSetupMode.TwoController);

        foreach (var bind in Profile.Bindings)
        {
            var effectiveXboxTarget = ResolveEffectiveXboxTarget(Profile, bind);
            var hasVJoyTarget = bind.VJoyButton is >= 1 and <= 32;
            var hasXboxTarget = effectiveXboxTarget != XboxControlTarget.None
                && !(useAuxStickAnalogLook && bind.ActionId.StartsWith("aux.stick.", StringComparison.Ordinal));
            if (!hasVJoyTarget && !hasXboxTarget) continue;

            var (activeNow, edgePulse, srcUs) = EvaluateAction(
                bind.ActionId,
                wheelBtnFresh, wheelButtons, wheelButtonsUs, wheelStickLatch,
                pedalBtnFresh, pedalButtons, pedalButtonsUs, pedalStickLatch,
                auxBtnFresh, auxButtons, auxButtonsUs, auxStickLatch, effectiveShiftPulse, aux?.SourceUs ?? 0,
                auxTrigFresh, trig, auxTriggerHasFreshEvents, auxTrigEventUs,
                carIrFresh, car, carHasFreshEvents, irEventUs, usePullAsAnalogBrake, useSideLeverAsBrake);

            var isIrOrGestureAction = bind.ActionId.StartsWith("car.", StringComparison.Ordinal)
                || bind.ActionId.StartsWith("aux.shift.", StringComparison.Ordinal)
                || string.Equals(bind.ActionId, "aux.plane.trigger", StringComparison.Ordinal);
            var hadPrev = previousHeldSource.TryGetValue(bind.ActionId, out var prevActive);
            previousHeldSource[bind.ActionId] = activeNow;

            switch (bind.Behavior)
            {
                case ButtonBindBehavior.Hold:
                    if (activeNow && srcUs > 0)
                    {
                        if (hasVJoyTarget)
                            heldMask |= 1u << (bind.VJoyButton - 1);
                        if (hasXboxTarget)
                            xboxHeldMask |= XboxControlBits.MaskFor(effectiveXboxTarget);
                    }
                    break;

                case ButtonBindBehavior.PulseOnPress:
                    var rising = string.Equals(bind.ActionId, "car.sideLever", StringComparison.Ordinal)
                        ? ((edgePulse && activeNow) || (!carHasFreshEvents && hadPrev && !prevActive && activeNow))
                        : isIrOrGestureAction
                            ? edgePulse
                            : (edgePulse || (hadPrev && !prevActive && activeNow));
                    if (rising && IsFresh(srcUs, nowUs))
                    {
                        if (hasVJoyTarget)
                        {
                            events.Add(new(nextEventId++, bind.VJoyButton, srcUs));
                            pulsedButtons.Add(bind.VJoyButton);
                        }
                        if (hasXboxTarget)
                            xboxEvents.Add(new(nextXboxEventId++, (int)effectiveXboxTarget, srcUs));
                    }
                    break;

                case ButtonBindBehavior.PulseOnBothEdges:
                    var anyEdge = isIrOrGestureAction ? edgePulse : (edgePulse || (hadPrev && prevActive != activeNow));
                    if (anyEdge && IsFresh(srcUs, nowUs))
                    {
                        if (hasVJoyTarget)
                        {
                            events.Add(new(nextEventId++, bind.VJoyButton, srcUs));
                            pulsedButtons.Add(bind.VJoyButton);
                        }
                        if (hasXboxTarget)
                            xboxEvents.Add(new(nextXboxEventId++, (int)effectiveXboxTarget, srcUs));
                    }
                    break;
            }
        }

        uint assistMask = 0;
        if (bindAssistUntilUs.Count > 0)
        {
            foreach (var kv in bindAssistUntilUs.ToArray())
            {
                if (kv.Value > nowUs) assistMask |= 1u << (kv.Key - 1);
                else bindAssistUntilUs.Remove(kv.Key);
            }
        }

        uint xboxAssistMask = 0;
        if (xboxBindAssistUntilUs.Count > 0)
        {
            foreach (var kv in xboxBindAssistUntilUs.ToArray())
            {
                if (kv.Value > nowUs) xboxAssistMask |= 1u << (kv.Key - 1);
                else xboxBindAssistUntilUs.Remove(kv.Key);
            }
        }

        AxisBindAssist? axisAssist = null;
        if (!armed && bindAssistAxisKind != BindAssistAxisKind.None)
        {
            if (nowUs >= bindAssistAxisStartUs && nowUs <= bindAssistAxisEndUs && bindAssistAxisEndUs > bindAssistAxisStartUs)
            {
                var progress = (nowUs - bindAssistAxisStartUs) / (double)(bindAssistAxisEndUs - bindAssistAxisStartUs);
                var sweep = Math.Sin(Math.PI * Math.Clamp(progress, 0, 1));
                axisAssist = new(bindAssistAxisKind, Math.Clamp(sweep, 0, 1));
            }
            else
            {
                bindAssistAxisKind = BindAssistAxisKind.None;
            }
        }

        var snapshot = new ControlSnapshot(
            sessionId,
            ++sequence,
            nowUs,
            armed,
            steering,
            throttle,
            brake,
            wheel.Valid ? wheel.SourceUs : 0,
            pedal.Valid ? pedal.SourceUs : 0,
            brakeSourceUs,
            heldMask,
            events.Count > 0 ? events.ToArray() : null,
            brakeRequired,
            assistMask,
            Profile.BrakeCutsThrottle,
            rightStickX,
            rightStickY,
            xboxHeldMask,
            xboxEvents.Count > 0 ? xboxEvents.ToArray() : null,
            xboxAssistMask,
            axisAssist);

        var diag = new AggregatedDiagnostics(
            readiness.Ready,
            readiness.Reason,
            steering,
            throttle,
            brake,
            heldMask,
            pulsedButtons,
            xboxHeldMask,
            rightStickX,
            rightStickY);

        return (snapshot, diag);
    }

    private static (bool Active, bool EdgePulse, long SourceUs) EvaluateAction(
        string actionId,
        bool wheelBtnFresh, uint wheelButtons, long wheelButtonsUs, StickDirectionLatch wheelStick,
        bool pedalBtnFresh, uint pedalButtons, long pedalButtonsUs, StickDirectionLatch pedalStick,
        bool auxBtnFresh, uint auxButtons, long auxButtonsUs, StickDirectionLatch auxStick, ShiftDirection? auxShiftPulse, long auxSourceUs,
        bool auxTrigFresh, PlaneTriggerState auxTrig, bool auxTrigHasFreshEvents, long auxTrigEventUs,
        bool carIrFresh, CarMechanismFrameState car, bool carHasFreshEvents, long irEventUs,
        bool usePullAsAnalogBrake, bool useSideLeverAsBrake) => actionId switch
    {
        // Wheel Right Joy-Con physical buttons & stick
        "wheel.key.R" => (wheelBtnFresh && (wheelButtons & RightButtonR) != 0, false, wheelButtonsUs),
        "wheel.key.ZR" => (wheelBtnFresh && (wheelButtons & RightButtonZR) != 0, false, wheelButtonsUs),
        "wheel.key.X" => (wheelBtnFresh && (wheelButtons & RightButtonX) != 0, false, wheelButtonsUs),
        "wheel.key.Y" => (wheelBtnFresh && (wheelButtons & RightButtonY) != 0, false, wheelButtonsUs),
        "wheel.key.A" => (wheelBtnFresh && (wheelButtons & RightButtonA) != 0, false, wheelButtonsUs),
        "wheel.key.B" => (wheelBtnFresh && (wheelButtons & RightButtonB) != 0, false, wheelButtonsUs),
        "wheel.key.Plus" => (wheelBtnFresh && (wheelButtons & RightButtonPlus) != 0, false, wheelButtonsUs),
        "wheel.key.Home" => (wheelBtnFresh && (wheelButtons & RightButtonHome) != 0, false, wheelButtonsUs),
        "wheel.key.Stick" => (wheelBtnFresh && (wheelButtons & RightStickPress) != 0, false, wheelButtonsUs),
        "wheel.stick.left" => (wheelStick.Left, false, wheelButtonsUs),
        "wheel.stick.right" => (wheelStick.Right, false, wheelButtonsUs),
        "wheel.stick.up" => (wheelStick.Up, false, wheelButtonsUs),
        "wheel.stick.down" => (wheelStick.Down, false, wheelButtonsUs),

        // Pedal Left Joy-Con physical buttons & stick
        "pedal.key.L" => (pedalBtnFresh && (pedalButtons & LeftButtonL) != 0, false, pedalButtonsUs),
        "pedal.key.ZL" => (pedalBtnFresh && (pedalButtons & LeftButtonZL) != 0, false, pedalButtonsUs),
        "pedal.key.Minus" => (pedalBtnFresh && (pedalButtons & LeftButtonMinus) != 0, false, pedalButtonsUs),
        "pedal.key.Capture" => (pedalBtnFresh && (pedalButtons & LeftButtonCapture) != 0, false, pedalButtonsUs),
        "pedal.key.Stick" => (pedalBtnFresh && (pedalButtons & LeftStickPress) != 0, false, pedalButtonsUs),
        "pedal.stick.left" => (pedalStick.Left, false, pedalButtonsUs),
        "pedal.stick.right" => (pedalStick.Right, false, pedalButtonsUs),
        "pedal.stick.up" => (pedalStick.Up, false, pedalButtonsUs),
        "pedal.stick.down" => (pedalStick.Down, false, pedalButtonsUs),

        // Aux Plane Right Joy-Con physical buttons, stick, tilt shifter, and IR front trigger
        "aux.key.R" => (auxBtnFresh && (auxButtons & RightButtonR) != 0, false, auxButtonsUs),
        "aux.key.ZR" => (auxBtnFresh && (auxButtons & RightButtonZR) != 0, false, auxButtonsUs),
        "aux.key.X" => (auxBtnFresh && (auxButtons & RightButtonX) != 0, false, auxButtonsUs),
        "aux.key.Y" => (auxBtnFresh && (auxButtons & RightButtonY) != 0, false, auxButtonsUs),
        "aux.key.A" => (auxBtnFresh && (auxButtons & RightButtonA) != 0, false, auxButtonsUs),
        "aux.key.B" => (auxBtnFresh && (auxButtons & RightButtonB) != 0, false, auxButtonsUs),
        "aux.key.Plus" => (auxBtnFresh && (auxButtons & RightButtonPlus) != 0, false, auxButtonsUs),
        "aux.key.Home" => (auxBtnFresh && (auxButtons & RightButtonHome) != 0, false, auxButtonsUs),
        "aux.key.Stick" => (auxBtnFresh && (auxButtons & RightStickPress) != 0, false, auxButtonsUs),
        "aux.stick.left" => (auxStick.Left, false, auxButtonsUs),
        "aux.stick.right" => (auxStick.Right, false, auxButtonsUs),
        "aux.stick.up" => (auxStick.Up, false, auxButtonsUs),
        "aux.stick.down" => (auxStick.Down, false, auxButtonsUs),
        "aux.shift.up" => (false, auxShiftPulse == ShiftDirection.Up, auxSourceUs),
        "aux.shift.down" => (false, auxShiftPulse == ShiftDirection.Down, auxSourceUs),
        "aux.plane.trigger" => (auxTrigFresh && auxTrig.TriggerActive, auxTrigHasFreshEvents && auxTrig.TriggerPulse, auxTrigEventUs),

        // Car IR mechanisms (A–F)
        "car.leftPaddle" => (carIrFresh && car.LeftPaddleActive, carHasFreshEvents && car.LeftPaddlePulse, irEventUs),
        "car.rightPaddle" => (carIrFresh && car.RightPaddleActive, carHasFreshEvents && car.RightPaddlePulse, irEventUs),
        "car.leftKnob.cw" => (false, carHasFreshEvents && car.LeftKnobStep == KnobStep.Clockwise, irEventUs),
        "car.leftKnob.ccw" => (false, carHasFreshEvents && car.LeftKnobStep == KnobStep.CounterClockwise, irEventUs),
        "car.rightKnob.cw" => (false, carHasFreshEvents && car.RightKnobStep == KnobStep.Clockwise, irEventUs),
        "car.rightKnob.ccw" => (false, carHasFreshEvents && car.RightKnobStep == KnobStep.CounterClockwise, irEventUs),
        "car.sideLever" when !useSideLeverAsBrake =>
            (carIrFresh && car.SideLeverActive, carHasFreshEvents && car.SideLeverChanged, irEventUs),
        "car.pull" when !usePullAsAnalogBrake =>
            (carIrFresh && car.PullActive, carHasFreshEvents && car.PullPulse, irEventUs),
        _ => (false, false, 0)
    };

    private bool IsFresh(long sourceUs, long nowUs) =>
        sourceUs > 0 && sourceUs <= nowUs && nowUs - sourceUs <= expiryUs;
}
