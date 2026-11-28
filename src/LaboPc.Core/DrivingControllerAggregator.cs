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

public sealed record LogicalBinding(string ActionId, string DisplayName, string Ets2Function,
    int VJoyButton, ButtonBindBehavior Behavior);

public sealed class ControllerMappingProfile
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public int Version { get; set; } = 1;
    public string? UiLanguage { get; set; }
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

    public static ControllerMappingProfile CreateDefaultEts2() => new()
    {
        Version = 1,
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

    public CarMechanismConfig ToMechanismConfig() => new(
        SwapLeftRightPaddles: SwapLeftRightPaddles,
        LeftKnobSinglePulseFallback: LeftKnobSinglePulseFallback,
        RightKnobSinglePulseFallback: RightKnobSinglePulseFallback);

    public IReadOnlyList<string> FindConflicts(bool english = false)
    {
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

    public static ControllerMappingProfile LoadOrDefault(string path)
    {
        if (!File.Exists(path)) return CreateDefaultEts2();
        if (new FileInfo(path).Length > 131_072) throw new InvalidDataException("Mapping profile is too large.");
        var loaded = JsonSerializer.Deserialize<ControllerMappingProfile>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
        if (loaded is null || loaded.Version != 1) return CreateDefaultEts2();
        var defaults = CreateDefaultEts2();
        var usedButtons = loaded.Bindings.Where(b => b.VJoyButton > 0).Select(b => b.VJoyButton).ToHashSet();
        foreach (var def in defaults.Bindings)
        {
            if (loaded.Bindings.Any(b => string.Equals(b.ActionId, def.ActionId, StringComparison.Ordinal))) continue;
            var btn = def.VJoyButton > 0 && usedButtons.Contains(def.VJoyButton) ? 0 : def.VJoyButton;
            if (btn > 0) usedButtons.Add(btn);
            loaded.Bindings.Add(def with { VJoyButton = btn });
        }
        foreach (var i in Enumerable.Range(0, loaded.Bindings.Count))
        {
            var b = loaded.Bindings[i];
            if (b.VJoyButton is < 0 or > 32)
                loaded.Bindings[i] = b with { VJoyButton = Math.Clamp(b.VJoyButton, 0, 32) };
        }
        return loaded;
    }

    public void Save(string path)
    {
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
    IReadOnlyList<int> PulsedButtons);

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

        private double centerX = 2048.0;
        private double centerY = 2048.0;
        private bool centerSeeded;
        public bool Left { get; private set; }
        public bool Right { get; private set; }
        public bool Up { get; private set; }
        public bool Down { get; private set; }

        public void Reset()
        {
            centerX = 2048.0;
            centerY = 2048.0;
            centerSeeded = false;
            Left = Right = Up = Down = false;
        }

        public void Update(bool fresh, JoyStickState stick)
        {
            if (!fresh || stick.X is < 250 or > 3850 || stick.Y is < 250 or > 3850)
            {
                Left = Right = Up = Down = false;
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
        }
    }

    private readonly long expiryUs;
    private Guid sessionId = Guid.NewGuid();
    private long sequence;
    private long nextEventId = 1;
    private bool armed;
    private long sideLeverHoldSinceUs;
    private readonly Dictionary<string, bool> previousHeldSource = new(StringComparer.Ordinal);
    private readonly Dictionary<int, long> bindAssistUntilUs = new();
    private readonly StickDirectionLatch wheelStickLatch = new();
    private readonly StickDirectionLatch pedalStickLatch = new();
    private readonly StickDirectionLatch auxStickLatch = new();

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

    public void TriggerBindAssistPulse(int vJoyButton, long nowUs, long durationUs = 400_000)
    {
        if (vJoyButton is < 1 or > 32 || nowUs <= 0 || durationUs <= 0) return;
        bindAssistUntilUs[vJoyButton] = nowUs + durationUs;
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
        previousHeldSource.Clear();
        wheelStickLatch.Reset();
        pedalStickLatch.Reset();
        auxStickLatch.Reset();
    }

    public void EmergencyStop()
    {
        armed = false;
        sideLeverHoldSinceUs = 0;
        sessionId = Guid.NewGuid();
        sequence = 0;
        nextEventId = 1;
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

        var needsAuxImu = Profile.SetupMode == ControllerSetupMode.ThreeController
            && (Profile.TwoControllerBrake == TwoControllerBrakeMode.AuxPlaneAnalog
                || Profile.Transmission != Ets2TransmissionOption.SimpleAutomatic);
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
                ? (Profile.Transmission == Ets2TransmissionOption.SimpleAutomatic
                    ? "3-Controller Ready (Simple Auto: Plane acts as button box + trigger)"
                    : "3-Controller Ready")
                : "2-Controller Ready");
        }

        return (true, Profile.SetupMode == ControllerSetupMode.ThreeController
            ? (Profile.Transmission == Ets2TransmissionOption.SimpleAutomatic ? "3手柄就绪 (简易自动挡：飞机仅作按键中控+射击键)" : "3手柄就绪")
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
                    && Profile.Transmission == Ets2TransmissionOption.SimpleAutomatic
                    && Profile.SimpleAutoHoldToReverse)
                {
                    if (sideLeverHoldSinceUs <= 0 || nowUs < sideLeverHoldSinceUs)
                        sideLeverHoldSinceUs = nowUs;
                    var heldUs = nowUs - sideLeverHoldSinceUs;
                    // ETS2 Simple Automatic (g_trans=0) brakes to 0 km/h and requires a brief brake release+re-apply edge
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
        var steering = wheel.Valid ? Math.Clamp(wheel.Steering, -1, 1) : 0;
        var throttle = pedal.Valid ? Math.Clamp(pedal.Throttle, 0, 1) : 0;

        var (brake, brakeSourceUs, brakeRequired) = EvaluateBrake(wheel, pedal, aux, car, nowUs, allowHoldDip: true);

        uint heldMask = 0;
        var events = new List<ButtonEvent>();
        var pulsedButtons = new List<int>();

        var wheelBtnFresh = IsFresh(wheelButtonsUs, nowUs);
        var pedalBtnFresh = IsFresh(pedalButtonsUs, nowUs);
        var auxBtnFresh = Profile.SetupMode == ControllerSetupMode.ThreeController && IsFresh(auxButtonsUs, nowUs);
        var effectiveShiftPulse = Profile.Transmission == Ets2TransmissionOption.SimpleAutomatic ? null : auxShiftPulse;

        wheelStickLatch.Update(wheelBtnFresh, wheelStick);
        pedalStickLatch.Update(pedalBtnFresh, pedalStick);
        auxStickLatch.Update(auxBtnFresh, auxStick);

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
            if (bind.VJoyButton is < 1 or > 32) continue;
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
                        heldMask |= 1u << (bind.VJoyButton - 1);
                    break;

                case ButtonBindBehavior.PulseOnPress:
                    var rising = isIrOrGestureAction ? edgePulse : (edgePulse || (hadPrev && !prevActive && activeNow));
                    if (rising && IsFresh(srcUs, nowUs))
                    {
                        events.Add(new(nextEventId++, bind.VJoyButton, srcUs));
                        pulsedButtons.Add(bind.VJoyButton);
                    }
                    break;

                case ButtonBindBehavior.PulseOnBothEdges:
                    var anyEdge = isIrOrGestureAction ? edgePulse : (edgePulse || (hadPrev && prevActive != activeNow));
                    if (anyEdge && IsFresh(srcUs, nowUs))
                    {
                        events.Add(new(nextEventId++, bind.VJoyButton, srcUs));
                        pulsedButtons.Add(bind.VJoyButton);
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
            assistMask);

        var diag = new AggregatedDiagnostics(
            readiness.Ready,
            readiness.Reason,
            steering,
            throttle,
            brake,
            heldMask,
            pulsedButtons);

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
