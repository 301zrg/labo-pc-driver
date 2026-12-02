using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LaboPc.Core;
using LaboPc.Output;

namespace LaboPc.Desktop;

public partial class MainWindow
{
    public sealed class BindingRowViewModel : INotifyPropertyChanged
    {
        private readonly string zhDefaultName;
        private readonly string enDefaultName;
        private readonly string zhDefaultFunction;
        private readonly string enDefaultFunction;
        private string displayName;
        private string ets2Function;
        private int vJoyButton;
        private XboxControlTarget xboxTarget;
        private ButtonBindBehavior behavior;

        public string ActionId { get; }
        public string DisplayName => displayName;

        public string Ets2Function
        {
            get => ets2Function;
            set { if (ets2Function == value) return; ets2Function = value; OnChanged(nameof(Ets2Function)); }
        }

        public int VJoyButton
        {
            get => vJoyButton;
            set { var clamped = Math.Clamp(value, 0, 32); if (vJoyButton == clamped) return; vJoyButton = clamped; OnChanged(nameof(VJoyButton)); }
        }

        public XboxControlTarget XboxTarget
        {
            get => xboxTarget;
            set { if (xboxTarget == value) return; xboxTarget = value; OnChanged(nameof(XboxTarget)); }
        }

        public ButtonBindBehavior Behavior
        {
            get => behavior;
            set { if (behavior == value) return; behavior = value; OnChanged(nameof(Behavior)); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public BindingRowViewModel(LogicalBinding model, string profileId, bool english)
        {
            ActionId = model.ActionId;
            var txt = ControllerMappingProfile.GetActionText(model.ActionId);
            var fn = ControllerMappingProfile.GetPresetActionFunction(profileId, model.ActionId);
            zhDefaultName = string.IsNullOrEmpty(txt.ZhName) ? model.DisplayName : txt.ZhName;
            enDefaultName = string.IsNullOrEmpty(txt.EnName) ? model.DisplayName : txt.EnName;
            zhDefaultFunction = string.IsNullOrEmpty(fn.ZhFunction) ? txt.ZhFunction : fn.ZhFunction;
            enDefaultFunction = string.IsNullOrEmpty(fn.EnFunction) ? txt.EnFunction : fn.EnFunction;

            displayName = english ? enDefaultName : zhDefaultName;
            ets2Function = LocalizeFunctionText(model.Ets2Function, english);
            vJoyButton = model.VJoyButton;
            xboxTarget = model.XboxTarget;
            behavior = model.Behavior;
        }

        public void RefreshLanguage(bool english)
        {
            var nextName = english ? enDefaultName : zhDefaultName;
            if (displayName != nextName)
            {
                displayName = nextName;
                OnChanged(nameof(DisplayName));
            }

            var nextFunc = LocalizeFunctionText(ets2Function, english);
            if (ets2Function != nextFunc)
            {
                ets2Function = nextFunc;
                OnChanged(nameof(Ets2Function));
            }
        }

        private string LocalizeFunctionText(string current, bool english)
        {
            if (string.IsNullOrEmpty(zhDefaultFunction) || string.IsNullOrEmpty(enDefaultFunction))
                return current;
            if (string.Equals(current, zhDefaultFunction, StringComparison.Ordinal)
                || string.Equals(current, enDefaultFunction, StringComparison.Ordinal))
                return english ? enDefaultFunction : zhDefaultFunction;
            return current;
        }

        public LogicalBinding ToModel() => new(ActionId, displayName, ets2Function, vJoyButton, behavior, xboxTarget);
        private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed record BehaviorOption(ButtonBindBehavior Value, string Label);
    public sealed record XboxTargetOption(XboxControlTarget Value, string Label);
    public sealed record ProfilePickerItem(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly BehaviorOption[] BehaviorOptionsZh =
    [
        new(ButtonBindBehavior.Hold, "按住保持 (Hold)"),
        new(ButtonBindBehavior.PulseOnPress, "单次脉冲 (220ms)"),
        new(ButtonBindBehavior.PulseOnBothEdges, "双边沿脉冲 (拨下/拨回)")
    ];

    private static readonly BehaviorOption[] BehaviorOptionsEn =
    [
        new(ButtonBindBehavior.Hold, "Hold While Active"),
        new(ButtonBindBehavior.PulseOnPress, "Single Pulse (220ms)"),
        new(ButtonBindBehavior.PulseOnBothEdges, "Both Edges (On/Off)")
    ];

    private static readonly XboxTargetOption[] XboxTargetOptions =
    [
        new(XboxControlTarget.None, "— (Unbound)"),
        new(XboxControlTarget.A, "A"),
        new(XboxControlTarget.B, "B"),
        new(XboxControlTarget.X, "X"),
        new(XboxControlTarget.Y, "Y"),
        new(XboxControlTarget.LeftShoulder, "LB"),
        new(XboxControlTarget.RightShoulder, "RB"),
        new(XboxControlTarget.Back, "View (Back)"),
        new(XboxControlTarget.Start, "Menu (Start)"),
        new(XboxControlTarget.LeftThumb, "L3"),
        new(XboxControlTarget.RightThumb, "R3"),
        new(XboxControlTarget.Guide, "Xbox Guide"),
        new(XboxControlTarget.DPadUp, "D-Pad Up"),
        new(XboxControlTarget.DPadDown, "D-Pad Down"),
        new(XboxControlTarget.DPadLeft, "D-Pad Left"),
        new(XboxControlTarget.DPadRight, "D-Pad Right")
    ];

    private static readonly double[] RangeOptions = [270, 360, 540, 720, 900];
    private static readonly double[] GammaOptions = [1.0, 1.15, 1.35, 1.55];
    private static readonly double[] AntiDeadzoneOptions = [0.0, 0.04, 0.08, 0.12, 0.16, 0.20];

    private readonly object drivingLock = new();
    private readonly DrivingControllerAggregator drivingAggregator = DrivingControllerAggregator.CreateForDriving();
    private readonly OutputSafetyGate localSafetyGate = OutputSafetyGate.CreateForDriving();
    private readonly ObservableCollection<BindingRowViewModel> bindingRows = [];
    private GameProfileStore profileStore = null!;
    private OutputClient? outputClient;
    private Process? outputHostProcess;
    private OutputBackendKind? runningHostBackend;
    private CancellationTokenSource? outputPumpCts;
    private Task? outputPumpTask;
    private OutputState latestOutputState = OutputState.Neutral;
    private string latestGateStatus = "disarmed";
    private string latestReadinessText = "等待连接手柄";
    private int detectedVJoyButtons;
    private bool? detectedViGEmAvailable;
    private bool suppressProfileEvents;

    private string ProfilesRootPath() => Path.Combine(ProjectRoot(), "profiles");

    private void InitializeDrivingPanel(UiLang? forcedLang = null)
    {
        profileStore = new GameProfileStore(ProfilesRootPath());
        var settings = profileStore.LoadAppSettings();
        ControllerMappingProfile profile;
        try { profile = profileStore.LoadProfile(settings.ActiveProfileId); }
        catch { profile = ControllerMappingProfile.CreateDefaultEts2(); }

        uiLang = forcedLang ?? UiLocalizer.ParseLanguage(settings.UiLanguage ?? profile.UiLanguage);
        CurrentUiIsEnglish = IsEnglish;
        suppressLanguageEvents = true;
        try { LanguagePicker.SelectedIndex = IsEnglish ? 1 : 0; }
        finally { suppressLanguageEvents = false; }

        BehaviorColumn.ItemsSource = IsEnglish ? BehaviorOptionsEn : BehaviorOptionsZh;
        BehaviorColumn.DisplayMemberPath = nameof(BehaviorOption.Label);
        BehaviorColumn.SelectedValuePath = nameof(BehaviorOption.Value);
        ColMapXboxTarget.ItemsSource = XboxTargetOptions;
        ColMapXboxTarget.DisplayMemberPath = nameof(XboxTargetOption.Label);
        ColMapXboxTarget.SelectedValuePath = nameof(XboxTargetOption.Value);
        MappingsGrid.ItemsSource = bindingRows;

        RefreshProfilePickerItems(profile.ProfileId);
        ApplyStaticTexts();
        ApplyProfileToUi(profile);
    }

    private void RefreshProfilePickerItems(string activeProfileId)
    {
        var prevSuppress = suppressProfileEvents;
        suppressProfileEvents = true;
        try
        {
            var items = profileStore.ListProfiles(IsEnglish)
                .Select(p => new ProfilePickerItem(p.Id, p.DisplayName))
                .ToArray();
            GameProfilePicker.ItemsSource = items;
            var match = items.FirstOrDefault(i => string.Equals(i.Id, activeProfileId, StringComparison.OrdinalIgnoreCase))
                ?? items.FirstOrDefault();
            GameProfilePicker.SelectedItem = match;
        }
        finally { suppressProfileEvents = prevSuppress; }
    }

    private void ApplyUiLanguage()
    {
        suppressProfileEvents = true;
        try
        {
            var activeId = drivingAggregator.Profile.ProfileId;
            RefreshProfilePickerItems(activeId);
            ApplyStaticTexts();
            BehaviorColumn.ItemsSource = IsEnglish ? BehaviorOptionsEn : BehaviorOptionsZh;
            foreach (var rowVm in bindingRows)
                rowVm.RefreshLanguage(IsEnglish);
            MappingsGrid.Items.Refresh();
            UpdateProfileDynamicUi(drivingAggregator.Profile);
            if (DevicePicker.ItemsSource is JoyCon.JoyConDevice[] curDevs)
            {
                RefreshDeviceLabels(curDevs);
                DevicePicker.Items.Refresh();
            }
            SessionsGrid.Items.Refresh();
        }
        finally { suppressProfileEvents = false; }

        ValidateMappingWarnings(drivingAggregator.Profile);
        UpdateView();
    }

    private void ApplyStaticTexts()
    {
        Title = Tr(
            "Labo PC Driver — 通用 PC 驾驶与全机关控制台",
            "Labo PC Driver — Universal PC Driving & Toy-Con 03 Console");
        HeaderTitleText.Text = Tr(
            "Labo Toy-Con 03 通用 PC 驾驶控制台",
            "Labo Toy-Con 03 — Universal PC Driving Console");
        LangLabelText.Text = Tr("🌐 语言 / Lang:", "🌐 Lang / 语言:");
        OpenVJoyConfigButton.Content = Tr("打开 Configure vJoy (32键)", "Configure vJoy (32 Btns)");
        DiagnoseVJoyButton.Content = Tr("检查驱动 (vJoy / ViGEm)", "Check Drivers (vJoy / ViGEm)");

        ScanButton.Content = Tr("扫描手柄", "Scan");
        IdentifyButton.Content = Tr("闪灯震动识别", "Flash & Rumble");
        IdentifyButton.ToolTip = Tr(
            "让当前选中的手柄闪烁全部指示灯并轻震一下，秒辨两只右手柄谁在方向盘、谁在飞机槽",
            "Flash all LEDs and pulse rumble on the selected Joy-Con to tell two Right Joy-Cons apart");
        IrEnabled.Content = Tr("开启红外", "Enable IR");
        ResCluster320Item.Content = Tr("320×240 硬件聚类(原版40Hz推荐)", "320×240 On-Chip Cluster (40Hz Rec.)");
        ResCar40Item.Content = Tr("40×30 灰度图兼容模式", "40×30 Grayscale Fallback");
        ResCar80Item.Content = Tr("80×60 灰度图高清诊断", "80×60 Grayscale Detail");
        ResRaw40Item.Content = Tr("40×30 原始采集", "40×30 Raw Capture");
        ResRaw80Item.Content = Tr("80×60 原始采集", "80×60 Raw Capture");
        ResRaw160Item.Content = Tr("160×120 静态诊断", "160×120 Static Diag");
        ExposureLabelText.Text = Tr("曝光μs", "Exp μs");
        GainLabelText.Text = Tr("增益", "Gain");
        LedLabelText.Text = Tr("红外灯", "IR LED");
        ConnectButton.Content = Tr("连接选中", "Connect");
        AutoConnectButton.Content = Tr("一键连齐手柄", "Auto-Connect All");
        DisconnectButton.Content = Tr("断开选中", "Disconnect");

        GameProfileLabelText.Text = Tr("游戏预设：", "Profile:");
        OutputBackendLabelText.Text = Tr("输出后端：", "Output:");
        BackendVJoyItem.Content = Tr("vJoy (32键 DirectInput)", "vJoy (32-Btn DirectInput)");
        BackendXboxItem.Content = Tr("Xbox 360 (ViGEm 免绑键)", "Xbox 360 (ViGEm Plug & Play)");
        WheelRangeLabelText.Text = Tr("转角：", "Range:");
        SteeringGammaLabelText.Text = Tr("曲线：", "Curve:");
        GammaLinearItem.Content = Tr("1.0 线性", "1.0 Linear");
        GammaMildItem.Content = Tr("1.15 微柔", "1.15 Mild");
        GammaSmoothItem.Content = Tr("1.35 柔和", "1.35 Smooth");
        GammaExtraItem.Content = Tr("1.55 更柔", "1.55 Softer");
        SteeringAntiDeadzoneLabelText.Text = Tr("起步量：", "Anti-DZ:");
        SteeringAntiDeadzoneLabelText.ToolTip = Tr(
            "仅 Xbox 模式：方向盘一离开中心，摇杆就从这个百分比起步，抵消游戏的摇杆内死区。小幅修方向没反应就调大，中间发飘就调小。",
            "Xbox mode only: once the wheel leaves center the stick starts at this percentage, skipping the game's stick inner deadzone. Raise it if small corrections do nothing; lower it if the center feels twitchy.");

        DriveModeLabelText.Text = Tr("驾驶模式：", "Setup:");
        SetupMode3Item.Content = Tr("3手柄：方向盘+踏板+飞机中控", "3 Joy-Cons: Wheel + Pedal + Plane");
        SetupMode2Item.Content = Tr("2手柄：方向盘+踏板 (充电备用)", "2 Joy-Cons: Wheel + Pedal (Charging)");
        BrakeSourceLabelText.Text = Tr("刹车源：", "Brake:");
        BrakeSideLeverItem.Content = Tr("左侧拨杆 A 下拨刹车 (推荐)", "Car Lever A Pull-Down (Rec.)");
        BrakePullItem.Content = Tr("右侧拉手 B 线性刹车", "Car Pull-Cord B Analog");
        BrakeAuxItem.Content = Tr("飞机摇杆前推刹车 (仅3手柄)", "Plane Stick Push Forward (3-JC)");
        BrakeNoneItem.Content = Tr("键盘 / 独立按钮刹车", "Keyboard / Button Brake");
        TransmissionLabelText.Text = Tr("卡车挡位：", "Gearbox:");
        TransSimpleItem.Content = Tr("简易自动挡 (左拨杆刹+倒车，推荐)", "Simple Auto (Lever A Brake+Rev, Rec.)");
        TransRealItem.Content = Tr("真实自动挡 (保留飞机右D·左N/R)", "Real Auto (Plane Right=D, Left=N/R)");
        TransSeqItem.Content = Tr("序列式手动挡 (保留飞机拨1-12挡)", "Sequential (Plane Tilt Gears 1-12)");
        HoldToReverseBox.Content = Tr("摁住左拨杆转倒车", "Hold Lever A -> Reverse");
        HoldToReverseBox.ToolTip = Tr(
            "简易自动挡下，下拨保持左侧拨杆 A 时，刹停后自动补发一次松刹再踩脉冲，无需来回拨动即可直接进入倒车",
            "In Simple Automatic mode, holding Car Left Lever A down brakes to a stop and automatically pulses brake to engage Reverse");
        BrakeCutsThrottleBox.Content = Tr("刹车自动切油门", "Brake Cuts Throttle");
        BrakeCutsThrottleBox.ToolTip = Tr(
            "卡车模拟建议开启防误踩；地平线/竞速漂移建议关闭以支持左脚刹车与带油门过弯",
            "Recommended ON for truck sims; turn OFF for Forza Horizon / racing games to allow left-foot braking & drifting");
        AuxRightStickLookBox.Content = Tr("飞机摇杆=右摇杆环顾视角", "Plane Stick = Xbox Right Stick Look");
        AuxRightStickLookBox.ToolTip = Tr(
            "Xbox 360 模式下，将飞机裸露摇杆直接输出为连续模拟右摇杆视角",
            "In Xbox 360 mode, maps the Plane Joy-Con thumbstick to analog Right Stick camera look");
        SoftOverRotateReturnBox.Content = Tr("超转即刻回正(软止挡)", "Soft Over-Rotate Return");
        SoftOverRotateReturnBox.ToolTip = Tr(
            "急弯转过满舵角度后，往回反打方向的第一帧即刻按弦线开始回正，消除纸板无物理限位导致的“超转空回程”，回到物理中位仍严格归零（物理角度与红外相位不受影响）",
            "When counter-steering after rotating past full lock, reduces steering output immediately along the chord back to 0° — eliminating dead return travel on the non-force-feedback cardboard wheel without shifting center");

        ArmButton.Content = Tr("启用驾驶输出 (Arm)", "Arm Output");
        DisarmButton.Content = Tr("解除输出 (Disarm)", "Disarm");
        EmergencyStopButton.Content = Tr("急停归零 (E-Stop)", "E-Stop");
        RestartHostButton.Content = Tr("重连输出服务", "Restart Host");

        ColRole.Header = Tr("角色", "Role");
        ColSide.Header = Tr("手柄", "Side");
        ColVisual.Header = Tr("外观与指示灯", "Color & LED");
        ColMac.Header = "MAC";
        ColStatus.Header = Tr("状态", "Status");
        ColInputAge.Header = Tr("输入年龄 ms", "IMU Age ms");
        ColIrFps.Header = Tr("IR帧/s", "IR fps");
        ColIrAge.Header = Tr("IR首片年龄 ms", "IR Age ms");
        ColDropped.Header = Tr("丢帧", "Dropped");
        ColRecording.Header = Tr("记录", "Rec");

        IrPlaceholder.Text = Tr(
            "连接 wheel 右 Joy-Con 查看汽车内部红外反光贴画面",
            "Connect Right Joy-Con as 'wheel' to preview Car internal IR retroreflector markers");

        TabCalibration.Header = Tr("1. 姿态标定与汽车全机关监控", "1. Calibration & Car Mechanisms");
        QuickResumeLabelText.Text = Tr("快捷恢复与归中：", "Quick Center & Resume:");
        CenterWheelButton.Content = Tr("方向盘以当前位置归中 (wheel)", "Center Wheel Here (wheel)");
        QuickResumePedalButton.Content = Tr("恢复踏板油门 (pedal)", "Resume Pedal (pedal)");
        QuickResumeAuxButton.Content = Tr("恢复飞机换挡与扳机 (aux)", "Resume Plane & Trigger (aux)");
        InvertAuxShiftBox.Content = Tr("对调飞机左右换挡方向 (钥匙反插时勾选)", "Invert Plane Left/Right Shift (Reversed Key)");

        PedalSectionTitleText.Text = Tr(
            "踏板标定设置（选中 pedal 行时显示，自动保存到 profiles/pedal.json）",
            "Foot Pedal Two-Point Calibration (shown when 'pedal' row is selected; saved to profiles/pedal.json)");
        CapturePedalReleasedButton.Content = Tr("记录松开", "Record Released");
        CapturePedalPressedButton.Content = Tr("记录踩满", "Record Full Press");
        ResumePedalButton.Content = Tr("恢复踏板", "Resume Pedal");
        ReleasedDeadzoneLabelText.Text = Tr("松开死区 %", "Released DZ %");
        PressedDeadzoneLabelText.Text = Tr("踩满死区 %", "Full Press DZ %");
        ApplyPedalDeadzoneButton.Content = Tr("应用死区", "Apply Deadzones");

        AuxSectionTitleText.Text = Tr(
            "飞机辅助摇杆标定（选中 aux 行时显示）",
            "Plane Stick Tilt Calibration (shown when 'aux' row is selected)");
        LoadWideZeroAuxButton.Content = Tr("载入防误刹宽零区预设(推荐)", "Load Wide-Zero Preset (Rec.)");
        NewAuxCalibButton.Content = Tr("新标定", "New Calib");
        CaptureAuxCenterButton.Content = Tr("记录设计中心", "Record Center");
        CaptureAuxReleasedButton.Content = Tr("记录自然松开", "Record Released");
        CaptureAuxForwardButton.Content = Tr("记录前推满", "Record Full Fwd");
        CaptureAuxLeftButton.Content = Tr("记录左端", "Record Left");
        CaptureAuxRightButton.Content = Tr("记录右端", "Record Right");
        AuxStartDzLabelText.Text = Tr("起始死区%", "Start DZ %");
        AuxFullDzLabelText.Text = Tr("满量死区%", "Full DZ %");
        AuxFwdMarginLabelText.Text = Tr("前推余量°", "Fwd Margin °");
        AuxLatMarginLabelText.Text = Tr("左右余量°", "Lat Margin °");
        ApplyAuxSettingsButton.Content = Tr("应用辅助设置", "Apply Plane Settings");
        AuxBrakeFilterBox.Content = Tr(
            "过滤左右换挡回中误刹车（居中前推接通后可同时换挡）",
            "Filter unintended brake while tilting left/right to shift");
        ResumeAuxButton.Content = Tr("恢复辅助预览", "Resume Plane Preview");

        CarMechanismsTitleText.Text = Tr(
            "汽车纸板全机关实时状态 (A–F + 钥匙R键)",
            "Car Cardboard Live Mechanisms Monitor (A–F + Key Buttons)");
        CalibrateCarNeutralButton.Content = Tr("校准当前为机关静态中位", "Calibrate Neutral Rest");
        ResetCarCountsButton.Content = Tr("清零触发计数", "Reset Counters");
        SwapPaddlesBox.Content = Tr("对调左右拨杆与旋钮 (C↔D, E↔F)", "Swap Left/Right Paddles & Knobs (C↔D, E↔F)");
        RightKnobFallbackBox.Content = Tr("F右旋钮贴纸容错模式（任意换挡触发步进）", "F Right Knob Sticker Fallback (any step triggers)");
        LeftKnobFallbackBox.Content = Tr("E左旋钮单键模式", "E Left Knob Single-Button Fallback");

        TabMappings.Header = Tr("2. 游戏键位映射与绑键助手", "2. Key Mappings & Bind Assist");
        PulseNowButton.Content = Tr("立即脉冲测试选中项", "Test Pulse Now");
        PulseDelayedButton.Content = Tr("3秒后发绑键信号", "Pulse Button in 3s");
        SaveMappingButton.Content = Tr("保存当前预设", "Save Profile");
        SaveAsPresetButton.Content = Tr("另存为新预设…", "Save As New…");
        ResetMappingButton.Content = Tr("恢复预设默认", "Reset Preset");
        AxisBindLabelText.Text = Tr("3秒绑轴助手 (解除输出后使用)：", "3s Axis Bind Assist (when Disarmed):");
        BindSteerAxisButton.Content = Tr("3秒扫转向轴 (X)", "Sweep Steer (X) in 3s");
        BindThrottleAxisButton.Content = Tr("3秒扫油门轴 (Y)", "Sweep Throttle (Y) in 3s");
        BindBrakeAxisButton.Content = Tr("3秒扫刹车轴 (Rz)", "Sweep Brake (Rz) in 3s");
        ColMapPhysical.Header = Tr("实物机关", "Labo Physical Input");
        ColMapFunction.Header = Tr("游戏功能说明 (可改备注)", "Bound Game Function (Editable Note)");
        ColMapVJoyBtn.Header = Tr("vJoy按钮(0-32)", "vJoy Btn (0-32)");
        ColMapXboxTarget.Header = Tr("Xbox 360 按键", "Xbox 360 Button");
        BehaviorColumn.Header = Tr("触发方式", "Trigger Mode");

        TabRawSensor.Header = Tr("3. 原始传感器与采集记录", "3. Raw Sensors & Packet Recording");
        RawSensorTitleText.Text = Tr("实时运动传感器原始读数", "Live Calibrated IMU & Input Readings");
        if (rows.Count == 0)
            SensorText.Text = Tr("尚无数据", "No active controller data");
        RecordSectionTitleText.Text = Tr("原始数据包录制与动作标记（高级诊断）", "Raw HID Packet Capture & Action Labeling (Diagnostics)");
        StartRecordButton.Content = Tr("开始记录", "Start Recording");
        StopRecordButton.Content = Tr("停止记录", "Stop Recording");
        LabelActionButton.Content = Tr("标记当前动作（所有正在记录的手柄）", "Mark Action Label (All Recording Sessions)");
    }

    private void UpdateProfileDynamicUi(ControllerMappingProfile profile)
    {
        var isScs = profile.GameIntegration is GameIntegrationKind.Ets2 or GameIntegrationKind.Ats;
        var isXbox = profile.OutputBackend == OutputBackendKind.Xbox360;

        ScsGearboxPanel.Visibility = isScs ? Visibility.Visible : Visibility.Collapsed;
        AuxRightStickLookBox.Visibility = isXbox ? Visibility.Visible : Visibility.Collapsed;
        SteeringAntiDeadzoneLabelText.Visibility = isXbox ? Visibility.Visible : Visibility.Collapsed;
        SteeringAntiDeadzonePicker.Visibility = isXbox ? Visibility.Visible : Visibility.Collapsed;
        ApplyEts2Button.Visibility = isScs ? Visibility.Visible : Visibility.Collapsed;
        var isFh6VJoy = !isXbox && profile.ProfileId.StartsWith("fh6", StringComparison.OrdinalIgnoreCase);
        var fh6Vis = isFh6VJoy ? Visibility.Visible : Visibility.Collapsed;
        ApplyFh6VJoyButton.Visibility = fh6Vis;
        RestoreFh6Button.Visibility = fh6Vis;
        Fh6StatusText.Visibility = fh6Vis;
        if (isFh6VJoy) RefreshFh6Status();
        AxisBindAssistPanel.Visibility = isXbox ? Visibility.Collapsed : Visibility.Visible;
        ColMapVJoyBtn.Visibility = isXbox ? Visibility.Collapsed : Visibility.Visible;
        ColMapXboxTarget.Visibility = isXbox ? Visibility.Visible : Visibility.Collapsed;

        if (profile.GameIntegration == GameIntegrationKind.Ats)
        {
            ApplyEts2Button.Content = Tr("一键写入美卡 ATS 配置 (自动备份 controls.sii)", "1-Click Apply ATS Config (Auto-Backups controls.sii)");
            HeaderSubtitleText.Text = Tr(
                "当前预设：美国卡车模拟 (ATS · vJoy 900° 32键)。左拨杆刹停兼摁住倒车，飞机免校准做中控台与射击键。",
                "Active Profile: American Truck Simulator (vJoy 900° 32-Btn). Lever A brakes & holds to reverse; Plane acts as button box + trigger.");
            MappingTipText.Text = Tr(
                "提示：关闭美卡 (ATS) 后点绿色“一键写入美卡配置”即可自动绑定三轴与 32 键并隔离 Steam Input；也可使用下方 3 秒绑轴/绑键助手手动改键。",
                "Tip: Close ATS and click '1-Click Apply ATS Config' to auto-bind all axes & 32 buttons; or use the 3s Axis/Button Bind Assist below.");
        }
        else if (profile.GameIntegration == GameIntegrationKind.Ets2)
        {
            ApplyEts2Button.Content = Tr("一键写入欧卡2配置 (自动备份 controls.sii)", "1-Click Apply ETS2 Config (Auto-Backups controls.sii)");
            HeaderSubtitleText.Text = Tr(
                "当前预设：欧洲卡车模拟 2 (ETS2 · vJoy 900° 32键)。左拨杆 A 下拨刹停+摁住自动转倒车，飞机免校准专做中控台+射击键；顶栏可随时切换地平线6/通用赛车预设。",
                "Active Profile: Euro Truck Simulator 2 (vJoy 900° 32-Btn). Lever A brakes + hold to auto-reverse; switch Profile above for Forza Horizon 6 or other sims.");
            MappingTipText.Text = Tr(
                "提示：关闭欧卡2后点“一键写入欧卡2配置”即可生效；若想手动改键，选中下方一行点“3秒后发绑键信号”再切进游戏点槽位即可。建议在 Steam 右键游戏 → 属性 → 控制器 → 选“禁用 Steam 输入”。",
                "Tip: Close ETS2 first and click '1-Click Apply ETS2 Config' to auto-bind all axes & buttons! For manual binding, select a row and click 'Pulse Button in 3s'. Recommended: Disable Steam Input.");
        }
        else if (isXbox)
        {
            HeaderSubtitleText.Text = Tr(
                $"当前预设：{ControllerMappingProfile.GetLocalizedPresetName(profile.ProfileId, profile.ProfileName, false)}（Xbox 360 模式 · {profile.SteeringRangeDegrees:F0}°）。左拨杆刹车、右拉手手刹、拨片换挡，兼容 3 手柄与 2 手柄模式。",
                $"Active Profile: {ControllerMappingProfile.GetLocalizedPresetName(profile.ProfileId, profile.ProfileName, true)} (Xbox 360 Mode · {profile.SteeringRangeDegrees:F0}°). Lever A=Brake, Pull B=Handbrake, Paddles=Shift (3-JC & 2-JC supported).");
            MappingTipText.Text = Tr(
                "提示：Xbox 360 模式基于 ViGEmBus 虚拟手柄。地平线 6 建议：难度里转向设为“标准”或“模拟”对比实测，控制→高级里转向轴内死区 0、外死区 100，并用顶栏“起步量”微调中心响应；若急弯超转回正慢，可勾选顶栏“超转即刻回正(软止挡)”。建议在 Steam 中对游戏“禁用 Steam 输入”。",
                "Tip: Xbox 360 mode uses ViGEmBus. In FH6 set steering axis inner deadzone 0 / outer 100 under Advanced Controls, tune 'Anti-DZ' above, and optionally enable 'Soft Over-Rotate Return' for hairpins. Disable Steam Input to prevent raw Joy-Con conflicts.");
        }
        else if (isFh6VJoy)
        {
            HeaderSubtitleText.Text = Tr(
                $"当前预设：{ControllerMappingProfile.GetLocalizedPresetName(profile.ProfileId, profile.ProfileName, false)}（vJoy 方向盘 · {profile.SteeringRangeDegrees:F0}° · 曲线 {profile.SteeringGamma:F2}）。中心渐进稳态防画龙 + ±135° 免交叉手满舵 + 超转即刻回正。",
                $"Active Profile: {ControllerMappingProfile.GetLocalizedPresetName(profile.ProfileId, profile.ProfileName, true)} (vJoy Wheel · {profile.SteeringRangeDegrees:F0}° · Curve {profile.SteeringGamma:F2}). Progressive calm center + ±135° full lock + soft over-rotate return.");
            MappingTipText.Text = Tr(
                "提示：请先完全退出地平线 6，确认顶栏“驾驶模式（2手柄/3手柄）”与“刹车源”后点击绿色“一键写入地平线 6 vJoy 方向盘配置”，进游戏在 设置→控制→方向盘 选择对应“自定义方向盘配置文件”，并将 设置→难度→转向 设为“标准”（无力反馈纸板盘勿选“模拟”，入急弯前先拉左拨杆减速防前轮推头）。",
                "Tip: Close Forza Horizon 6 first, choose 2-JC or 3-JC Setup & Brake above, click 'Apply FH6 vJoy Wheel Profile', select that Custom Wheel Profile in-game, and set Difficulty -> Steering to 'Standard' (not Simulation).");
        }
        else
        {
            HeaderSubtitleText.Text = Tr(
                $"当前预设：{ControllerMappingProfile.GetLocalizedPresetName(profile.ProfileId, profile.ProfileName, false)}（vJoy DirectInput · {profile.SteeringRangeDegrees:F0}° 1:1 转向）。适合神力科莎、BeamNG、尘埃等模拟驾驶游戏。",
                $"Active Profile: {ControllerMappingProfile.GetLocalizedPresetName(profile.ProfileId, profile.ProfileName, true)} (vJoy DirectInput · {profile.SteeringRangeDegrees:F0}° 1:1 steering). Ideal for Assetto Corsa, BeamNG, Dirt, and custom wheel sims.");
            MappingTipText.Text = Tr(
                "提示：在游戏设置页绑定方向盘/油门/刹车时，保持“解除输出 (Disarm)”，点上方“3秒扫转向/油门/刹车轴”再切入游戏点击轴槽位，3秒后会自动扫动该轴完成绑定；按钮同理用“3秒后发绑键信号”。",
                "Tip: While Disarmed, click 'Sweep Steer/Throttle/Brake in 3s', switch to the game and click the axis slot to bind effortlessly; select any row and click 'Pulse Button in 3s' for buttons.");
        }
    }

    private void ApplyProfileToUi(ControllerMappingProfile profile)
    {
        suppressProfileEvents = true;
        try
        {
            OutputBackendPicker.SelectedIndex = profile.OutputBackend == OutputBackendKind.Xbox360 ? 1 : 0;
            WheelRangePicker.SelectedIndex = ClosestOptionIndex(RangeOptions, profile.SteeringRangeDegrees);
            SteeringGammaPicker.SelectedIndex = ClosestOptionIndex(GammaOptions, profile.SteeringGamma);
            SteeringAntiDeadzonePicker.SelectedIndex = ClosestOptionIndex(AntiDeadzoneOptions, profile.SteeringAntiDeadzone);
            SetupModePicker.SelectedIndex = profile.SetupMode == ControllerSetupMode.TwoController ? 1 : 0;
            TwoBrakePicker.SelectedIndex = profile.TwoControllerBrake switch
            {
                TwoControllerBrakeMode.CarSideLeverHold => 0,
                TwoControllerBrakeMode.CarPullAnalog => 1,
                TwoControllerBrakeMode.AuxPlaneAnalog => 2,
                TwoControllerBrakeMode.KeyboardOrButton => 3,
                _ => 0
            };
            TwoBrakePicker.IsEnabled = true;
            TransmissionPicker.SelectedIndex = profile.Transmission switch
            {
                Ets2TransmissionOption.SimpleAutomatic => 0,
                Ets2TransmissionOption.RealAutomatic => 1,
                Ets2TransmissionOption.Sequential => 2,
                _ => 0
            };
            HoldToReverseBox.IsChecked = profile.SimpleAutoHoldToReverse;
            HoldToReverseBox.IsEnabled = profile.Transmission == Ets2TransmissionOption.SimpleAutomatic;
            BrakeCutsThrottleBox.IsChecked = profile.BrakeCutsThrottle;
            AuxRightStickLookBox.IsChecked = profile.AuxStickAsXboxRightStick;
            SoftOverRotateReturnBox.IsChecked = profile.SoftOverRotateReturn;
            InvertAuxShiftBox.IsChecked = profile.InvertAuxShiftDirections;
            SwapPaddlesBox.IsChecked = profile.SwapLeftRightPaddles;
            RightKnobFallbackBox.IsChecked = profile.RightKnobSinglePulseFallback;
            LeftKnobFallbackBox.IsChecked = profile.LeftKnobSinglePulseFallback;

            bindingRows.Clear();
            foreach (var b in profile.Bindings)
            {
                var vm = new BindingRowViewModel(b, profile.ProfileId, IsEnglish);
                vm.PropertyChanged += (_, _) => SyncProfileFromUi();
                bindingRows.Add(vm);
            }

            UpdateProfileDynamicUi(profile);
        }
        finally { suppressProfileEvents = false; }

        SyncProfileFromUi(profile.ProfileId, profile.ProfileName, profile.GameIntegration);
    }

    private void SyncProfileFromUi(string? explicitProfileId = null, string? explicitProfileName = null, GameIntegrationKind? explicitIntegration = null)
    {
        if (suppressProfileEvents) return;
        var prev = drivingAggregator.Profile;
        var profileId = explicitProfileId ?? prev.ProfileId;
        var profileName = explicitProfileName ?? prev.ProfileName;
        var integration = explicitIntegration ?? prev.GameIntegration;

        var backend = OutputBackendPicker.SelectedIndex == 1 ? OutputBackendKind.Xbox360 : OutputBackendKind.VJoy;
        var steeringRange = WheelRangePicker.SelectedIndex is >= 0 and < 5 ? RangeOptions[WheelRangePicker.SelectedIndex] : 900.0;
        var steeringGamma = SteeringGammaPicker.SelectedIndex is >= 0 and < 4 ? GammaOptions[SteeringGammaPicker.SelectedIndex] : 1.0;
        var antiDeadzone = SteeringAntiDeadzonePicker.SelectedIndex >= 0 && SteeringAntiDeadzonePicker.SelectedIndex < AntiDeadzoneOptions.Length
            ? AntiDeadzoneOptions[SteeringAntiDeadzonePicker.SelectedIndex] : 0.0;

        var mode = SetupModePicker.SelectedIndex == 1
            ? ControllerSetupMode.TwoController
            : ControllerSetupMode.ThreeController;
        var twoBrake = TwoBrakePicker.SelectedIndex switch
        {
            0 => TwoControllerBrakeMode.CarSideLeverHold,
            1 => TwoControllerBrakeMode.CarPullAnalog,
            2 => TwoControllerBrakeMode.AuxPlaneAnalog,
            3 => TwoControllerBrakeMode.KeyboardOrButton,
            _ => TwoControllerBrakeMode.CarSideLeverHold
        };
        var transmission = TransmissionPicker.SelectedIndex switch
        {
            0 => Ets2TransmissionOption.SimpleAutomatic,
            1 => Ets2TransmissionOption.RealAutomatic,
            2 => Ets2TransmissionOption.Sequential,
            _ => Ets2TransmissionOption.SimpleAutomatic
        };
        TwoBrakePicker.IsEnabled = true;
        if (HoldToReverseBox is not null)
            HoldToReverseBox.IsEnabled = transmission == Ets2TransmissionOption.SimpleAutomatic;

        var updated = new ControllerMappingProfile
        {
            Version = 2,
            ProfileId = profileId,
            ProfileName = profileName,
            UiLanguage = UiLocalizer.ToCode(uiLang),
            OutputBackend = backend,
            GameIntegration = integration,
            SteeringRangeDegrees = steeringRange,
            SteeringGamma = steeringGamma,
            SteeringAntiDeadzone = antiDeadzone,
            SoftOverRotateReturn = SoftOverRotateReturnBox?.IsChecked == true,
            BrakeCutsThrottle = BrakeCutsThrottleBox?.IsChecked == true,
            AuxStickAsXboxRightStick = AuxRightStickLookBox?.IsChecked == true,
            SetupMode = mode,
            TwoControllerBrake = twoBrake,
            Transmission = transmission,
            SimpleAutoHoldToReverse = HoldToReverseBox?.IsChecked == true,
            InvertAuxShiftDirections = InvertAuxShiftBox.IsChecked == true,
            EnableAuxPlaneTriggerIr = prev.EnableAuxPlaneTriggerIr,
            SwapLeftRightPaddles = SwapPaddlesBox.IsChecked == true,
            RightKnobSinglePulseFallback = RightKnobFallbackBox.IsChecked == true,
            LeftKnobSinglePulseFallback = LeftKnobFallbackBox.IsChecked == true,
            Bindings = bindingRows.Select(r => r.ToModel()).ToList()
        };

        lock (drivingLock) drivingAggregator.UpdateProfile(updated);
        var wheelRow = rows.FirstOrDefault(r => r.Role == "wheel");
        if (wheelRow is not null)
        {
            lock (wheelRow.WheelGate)
            {
                wheelRow.WheelTracker.SetTotalRangeDegrees(updated.SteeringRangeDegrees);
                wheelRow.CarDecoder.UpdateConfig(updated.ToMechanismConfig());
            }
        }

        UpdateProfileDynamicUi(updated);
        ValidateMappingWarnings(updated);
    }

    private void SaveActiveProfileAndSettings()
    {
        if (isSelfCheckMode) return;
        try
        {
            profileStore.SaveProfile(drivingAggregator.Profile);
            profileStore.SaveAppSettings(new(drivingAggregator.Profile.ProfileId, UiLocalizer.ToCode(uiLang)));
        }
        catch { }
    }

    private async void GameProfilePicker_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || suppressProfileEvents) return;
        if (GameProfilePicker.SelectedItem is not ProfilePickerItem selected) return;
        var prevBackend = drivingAggregator.Profile.OutputBackend;
        var nextProfile = profileStore.LoadProfile(selected.Id);
        nextProfile.UiLanguage = UiLocalizer.ToCode(uiLang);

        if (prevBackend != nextProfile.OutputBackend && outputPumpTask is { IsCompleted: false })
        {
            await ShutdownDrivingOutputAsync();
        }
        else
        {
            lock (drivingLock) drivingAggregator.Disarm();
        }

        ApplyProfileToUi(nextProfile);
        if (!isSelfCheckMode)
        {
            try { profileStore.SaveAppSettings(new(nextProfile.ProfileId, UiLocalizer.ToCode(uiLang))); } catch { }
        }

        var backendLabel = nextProfile.OutputBackend == OutputBackendKind.Xbox360 ? "Xbox 360 (ViGEmBus)" : "vJoy (DirectInput)";
        Log(Tr(
            $"已切换游戏预设：{selected.Label}（后端={backendLabel}，转角={nextProfile.SteeringRangeDegrees:F0}°，曲线={nextProfile.SteeringGamma:F2}）。输出已安全解除，确认就绪后点“启用驾驶输出”。",
            $"Switched game profile: {selected.Label} (Backend={backendLabel}, Range={nextProfile.SteeringRangeDegrees:F0}°, Curve={nextProfile.SteeringGamma:F2}). Output disarmed safely."));
    }

    private async void OutputBackend_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || suppressProfileEvents) return;
        var prevBackend = drivingAggregator.Profile.OutputBackend;
        SyncProfileFromUi();
        var nextBackend = drivingAggregator.Profile.OutputBackend;
        if (prevBackend != nextBackend && outputPumpTask is { IsCompleted: false })
            await ShutdownDrivingOutputAsync();

        if (nextBackend == OutputBackendKind.Xbox360)
        {
            var vigem = ViGEmXboxDevice.Inspect();
            detectedViGEmAvailable = vigem.Available;
            ValidateMappingWarnings(drivingAggregator.Profile);
            Log(vigem.Available
                ? Tr("已切换输出后端为 Xbox 360 (ViGEmBus)，进地平线6等支持手柄的游戏可直接开玩！", "Switched output backend to Xbox 360 (ViGEmBus) — ready for plug-and-play XInput games!")
                : Tr($"已切换输出后端为 Xbox 360，但本机尚未检测到 ViGEmBus 驱动 ({vigem.Message})。请先安装官方 ViGEmBus 驱动，或切回 vJoy 后端。",
                     $"Switched to Xbox 360 backend, but ViGEmBus driver was not detected ({vigem.Message}). Install ViGEmBus or switch back to vJoy."));
        }
        else
        {
            RefreshVJoySummary();
            Log(Tr("已切换输出后端为 vJoy (DirectInput 32键)。", "Switched output backend to vJoy (32-Button DirectInput)."));
        }
    }

    private void SteeringTune_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || suppressProfileEvents) return;
        SyncProfileFromUi();
        var p = drivingAggregator.Profile;
        Log(Tr(
            $"已实时更新方向盘手感：总转角 {p.SteeringRangeDegrees:F0}° / 非线性曲线 {p.SteeringGamma:F2} / 起步量 {p.SteeringAntiDeadzone:P0}（起步量仅 Xbox 模式生效，无需重新归中）。",
            $"Updated wheel feel live: {p.SteeringRangeDegrees:F0}° total lock / gamma {p.SteeringGamma:F2} / anti-deadzone {p.SteeringAntiDeadzone:P0} (Xbox only; no re-centering required)."));
    }

    private void ValidateMappingWarnings(ControllerMappingProfile profile)
    {
        var warnings = new List<string>(profile.FindConflicts(IsEnglish));
        if (profile.OutputBackend == OutputBackendKind.VJoy && detectedVJoyButtons > 0)
        {
            var overLimit = profile.Bindings.Where(b => b.VJoyButton > detectedVJoyButtons).ToArray();
            if (overLimit.Length > 0)
            {
                warnings.Add(Tr(
                    $"当前 vJoy 设备仅开启 {detectedVJoyButtons} 个按钮，按钮 {detectedVJoyButtons + 1}..32 上的功能暂不会输出；点击右上角“打开 Configure vJoy”将 Number of Buttons 设为 32 后确定即可解锁全部按钮。",
                    $"Current vJoy device only has {detectedVJoyButtons} buttons enabled — buttons {detectedVJoyButtons + 1}..32 will not output yet. Click 'Configure vJoy' at top-right and set Number of Buttons to 32."));
            }
        }
        else if (profile.OutputBackend == OutputBackendKind.Xbox360 && detectedViGEmAvailable == false)
        {
            warnings.Add(Tr(
                "当前预设使用 Xbox 360 (XInput) 输出后端，但本机尚未安装 ViGEmBus 驱动。请安装 ViGEmBus (Nefarius/ViGEmBus) 后点右上角“检查驱动”，或将顶栏输出后端切回 vJoy。",
                "This profile uses the Xbox 360 (XInput) backend, but ViGEmBus is not installed yet. Install ViGEmBus (Nefarius/ViGEmBus) and click 'Check Drivers', or switch Output back to vJoy."));
        }

        if (warnings.Count == 0)
        {
            MappingWarningText.Visibility = Visibility.Collapsed;
            MappingWarningText.Text = "";
        }
        else
        {
            MappingWarningText.Text = string.Join("\n", warnings);
            MappingWarningText.Visibility = Visibility.Visible;
        }
    }

    private void RefreshVJoySummary()
    {
        try
        {
            var info = VJoyDevice.Inspect();
            detectedVJoyButtons = info.Enabled ? info.Buttons : 0;
            if (!info.Enabled)
                Log(Tr(
                    "驱动检测：未检测到 vJoy（若仅用 Xbox 360 预设可忽略；玩欧卡2/美卡请安装 vJoy）。",
                    "Driver check: vJoy not enabled (optional if using Xbox 360 presets; required for ETS2/ATS vJoy mode)."));
            else if (info.Buttons < 32)
                Log(Tr(
                    $"vJoy 已就绪（X/Y/Rz 三轴正常，当前按钮数 {info.Buttons}）；建议在 Configure vJoy 将按钮数改为 32。",
                    $"vJoy ready (X/Y/Rz OK, {info.Buttons} buttons active); setting Number of Buttons to 32 is recommended."));
            else
                Log(Tr(
                    $"vJoy 已就绪（X/Y/Rz 三轴 + {info.Buttons} 个按钮全部可用）。",
                    $"vJoy ready (X/Y/Rz axes + all {info.Buttons} buttons available)."));
        }
        catch (Exception ex) { Log(Tr($"vJoy 检查：{ex.GetBaseException().Message}", $"vJoy check: {ex.GetBaseException().Message}")); }

        try
        {
            var vigem = ViGEmXboxDevice.Inspect();
            detectedViGEmAvailable = vigem.Available;
            if (vigem.Available)
                Log(Tr(
                    "ViGEmBus 已就绪（Xbox 360 免绑键模式可用，支持地平线6/通用街机游戏）。",
                    "ViGEmBus ready (Xbox 360 Plug & Play backend available for Forza Horizon 6 & XInput games)."));
            else if (drivingAggregator.Profile.OutputBackend == OutputBackendKind.Xbox360)
                Log(Tr(
                    $"提示：当前预设需要 ViGEmBus 驱动，但本机未安装 ({vigem.Message})。",
                    $"Note: Active profile requires ViGEmBus driver, which is not installed ({vigem.Message})."));
        }
        catch { detectedViGEmAvailable = false; }

        ValidateMappingWarnings(drivingAggregator.Profile);
    }

    private void OpenVJoyConfig_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var confPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vJoy", "x64", "vJoyConf.exe");
            if (!File.Exists(confPath))
                confPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vJoy", "vJoyConf.exe");
            if (!File.Exists(confPath))
                throw new FileNotFoundException(Tr("未找到 vJoyConf.exe，请在开始菜单搜索 Configure vJoy。", "vJoyConf.exe not found. Please open 'Configure vJoy' from the Windows Start Menu."));
            if (outputHostProcess is { HasExited: false })
                Log(Tr(
                    "提示：修改 vJoy 按钮数前会自动释放当前输出占用；改完点 Apply 后再点“启用驾驶输出”即可。",
                    "Releasing active vJoy handle so vJoyConf can apply changes; click 'Arm Output' after clicking Apply in Configure vJoy."));
            _ = ShutdownDrivingOutputAsync();
            Process.Start(new ProcessStartInfo(confPath) { UseShellExecute = true });
        }
        catch (Exception ex) { Log(Tr($"打开 Configure vJoy：{ex.GetBaseException().Message}", $"Open Configure vJoy: {ex.GetBaseException().Message}")); }
    }

    private void SetupMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || suppressProfileEvents) return;
        SyncProfileFromUi();
        Log(drivingAggregator.Profile.SetupMode == ControllerSetupMode.ThreeController
            ? Tr(
                "已切换为 3手柄模式（wheel方向盘 + pedal踏板 + aux飞机中控；刹车由上方“刹车源”决定）。",
                "Switched to 3-Joy-Con mode (wheel + pedal + aux Plane console; brake controlled by 'Brake' selector).")
            : Tr(
                "已切换为 2手柄模式（wheel方向盘 + pedal踏板；无需连接 aux 手柄）。",
                "Switched to 2-Joy-Con mode (wheel + pedal only; 'aux' controller not required)."));
    }

    private void TwoBrake_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || suppressProfileEvents) return;
        SyncProfileFromUi();
    }

    private void Transmission_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || suppressProfileEvents) return;
        SyncProfileFromUi();
        var modeName = drivingAggregator.Profile.Transmission switch
        {
            Ets2TransmissionOption.SimpleAutomatic => Tr(
                "简易自动挡 (g_trans=0，推荐：不用飞机摇杆挂挡，左拨杆 A 下拨刹停+摁住自动转倒车，飞机专做中控台+射击键)",
                "Simple Automatic (g_trans=0, Rec.: Lever A brakes + hold to auto-reverse; Plane acts purely as button box + trigger)"),
            Ets2TransmissionOption.RealAutomatic => Tr(
                "真实自动挡 (g_trans=1，保留原模式：飞机摇杆右拨挂D、左拨挂N/R)",
                "Real Automatic (g_trans=1: Plane Stick tilt right=Drive D, tilt left=Neutral N / Reverse R)"),
            Ets2TransmissionOption.Sequential => Tr(
                "序列式手动挡 (g_trans=2，保留原模式：飞机摇杆全程手拨1-12挡)",
                "Sequential Manual (g_trans=2: Plane Stick tilt right/left shifts gears 1–12)"),
            _ => Tr("简易自动挡", "Simple Automatic")
        };
        Log(Tr(
            $"已选择卡车变速箱模式：{modeName}。点击第2页“一键写入配置”即可写入游戏存档。",
            $"Selected truck gearbox mode: {modeName}. Click '1-Click Apply Config' on Tab 2 to write to your profile."));
    }

    private void MechanismOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || suppressProfileEvents) return;
        SyncProfileFromUi();
    }

    private void SaveMapping_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SyncProfileFromUi();
            var savedPath = profileStore.SaveProfile(drivingAggregator.Profile);
            profileStore.SaveAppSettings(new(drivingAggregator.Profile.ProfileId, UiLocalizer.ToCode(uiLang)));
            Log(Tr($"当前游戏预设已保存至 {savedPath}。", $"Profile saved to {savedPath}."));
        }
        catch (Exception ex) { Log(Tr($"保存预设失败：{ex.GetBaseException().Message}", $"Failed to save profile: {ex.GetBaseException().Message}")); }
    }

    private void SaveAsPreset_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var suggested = drivingAggregator.Profile.ProfileName + (IsEnglish ? " (Custom)" : " (自定义)");
            var newName = PromptTextDialog(
                Tr("另存为新游戏预设", "Save As New Game Profile"),
                Tr("请输入新预设名称（例如：神力科莎 / 极品飞车 / 地平线6漂移）：", "Enter a name for the new profile (e.g. Assetto Corsa / NFS / FH6 Drift):"),
                suggested);
            if (string.IsNullOrWhiteSpace(newName)) return;

            SyncProfileFromUi();
            var customId = GameProfileStore.SanitizeId(newName);
            if (ControllerMappingProfile.IsBuiltInPreset(customId))
                customId += "-custom";

            var cur = drivingAggregator.Profile;
            var cloned = new ControllerMappingProfile
            {
                Version = 2,
                ProfileId = customId,
                ProfileName = newName.Trim(),
                UiLanguage = UiLocalizer.ToCode(uiLang),
                OutputBackend = cur.OutputBackend,
                GameIntegration = cur.GameIntegration,
                SteeringRangeDegrees = cur.SteeringRangeDegrees,
                SteeringGamma = cur.SteeringGamma,
                SteeringAntiDeadzone = cur.SteeringAntiDeadzone,
                SoftOverRotateReturn = cur.SoftOverRotateReturn,
                BrakeCutsThrottle = cur.BrakeCutsThrottle,
                AuxStickAsXboxRightStick = cur.AuxStickAsXboxRightStick,
                SetupMode = cur.SetupMode,
                TwoControllerBrake = cur.TwoControllerBrake,
                Transmission = cur.Transmission,
                SimpleAutoHoldToReverse = cur.SimpleAutoHoldToReverse,
                InvertAuxShiftDirections = cur.InvertAuxShiftDirections,
                EnableAuxPlaneTriggerIr = cur.EnableAuxPlaneTriggerIr,
                SwapLeftRightPaddles = cur.SwapLeftRightPaddles,
                LeftKnobSinglePulseFallback = cur.LeftKnobSinglePulseFallback,
                RightKnobSinglePulseFallback = cur.RightKnobSinglePulseFallback,
                Bindings = cur.Bindings.ToList()
            };

            var savedPath = profileStore.SaveProfile(cloned);
            profileStore.SaveAppSettings(new(cloned.ProfileId, UiLocalizer.ToCode(uiLang)));
            RefreshProfilePickerItems(cloned.ProfileId);
            ApplyProfileToUi(cloned);
            Log(Tr($"已另存为新预设“{cloned.ProfileName}”：{savedPath}", $"Saved new profile '{cloned.ProfileName}': {savedPath}"));
        }
        catch (Exception ex) { Log(Tr($"另存预设失败：{ex.GetBaseException().Message}", $"Save As failed: {ex.GetBaseException().Message}")); }
    }

    private string? PromptTextDialog(string title, string prompt, string defaultValue)
    {
        var dlg = new Window
        {
            Title = title,
            Width = 440,
            Height = 165,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF5, 0xF7))
        };
        var input = new TextBox { Text = defaultValue, Margin = new Thickness(0, 8, 0, 12), Padding = new Thickness(6, 4, 6, 4) };
        var okBtn = new Button { Content = Tr("确定", "OK"), Width = 80, IsDefault = true, Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x7F, 0x4B)), Foreground = Brushes.White };
        var cancelBtn = new Button { Content = Tr("取消", "Cancel"), Width = 80, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        okBtn.Click += (_, _) => dlg.DialogResult = true;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(okBtn);
        buttons.Children.Add(cancelBtn);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(input);
        root.Children.Add(buttons);
        dlg.Content = root;
        input.SelectAll();
        input.Focus();

        return dlg.ShowDialog() == true ? input.Text : null;
    }

    private void ResetDefaultMapping_Click(object sender, RoutedEventArgs e)
    {
        var cur = drivingAggregator.Profile;
        var def = profileStore.ResetProfileToBuiltInDefault(cur.ProfileId, UiLocalizer.ToCode(uiLang));
        def.SetupMode = cur.SetupMode;
        ApplyProfileToUi(def);
        Log(Tr(
            $"已恢复预设“{ControllerMappingProfile.GetLocalizedPresetName(def.ProfileId, def.ProfileName, false)}”默认配置（点击“保存当前预设”可持久化）。",
            $"Restored default settings for '{ControllerMappingProfile.GetLocalizedPresetName(def.ProfileId, def.ProfileName, true)}' (click 'Save Profile' to persist)."));
    }

    private void ApplyToEts2_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var game = drivingAggregator.Profile.GameIntegration == GameIntegrationKind.Ats
                ? GameIntegrationKind.Ats
                : GameIntegrationKind.Ets2;
            var procName = Ets2ConfigInstaller.GetProcessName(game);
            var gameCn = game == GameIntegrationKind.Ats ? "美卡 (ATS)" : "欧卡2 (ETS2)";
            var gameEn = game == GameIntegrationKind.Ats ? "American Truck Simulator (ATS)" : "Euro Truck Simulator 2 (ETS2)";

            if (Process.GetProcessesByName(procName).Length > 0)
            {
                var answer = MessageBox.Show(
                    this,
                    Tr(
                        $"检测到 {gameCn} ({procName}.exe) 当前正在运行！\n\n游戏在运行期间会把旧的按键设置保存在内存里，退出游戏或切换存档时会把磁盘上的 controls.sii 覆盖回去。\n\n请先关闭游戏（或退回到“选择个人资料/启动台”界面），然后再点击【确定】立即写入配置。",
                        $"{gameEn} ({procName}.exe) is currently running!\n\nWhile running, the game caches old bindings in memory and overwrites controls.sii on exit.\n\nPlease close the game (or exit back to the Profile Launchpad screen) FIRST, then click [OK] to write the configuration."),
                    Tr($"请先关闭 {gameCn}", $"Close {gameEn} First"),
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning);
                if (answer != MessageBoxResult.OK)
                {
                    Log(Tr($"已取消写入：请先关闭 {gameCn} 再点一键写入配置。", $"Cancelled: close {gameEn} first, then apply config."));
                    return;
                }
            }
            SyncProfileFromUi();
            profileStore.SaveProfile(drivingAggregator.Profile);
            var results = Ets2ConfigInstaller.BackupAndApplyAll(drivingAggregator.Profile, game, enableSteeringCamera: true);
            foreach (var r in results)
            {
                var transLabel = r.Transmission switch
                {
                    Ets2TransmissionOption.SimpleAutomatic => Tr("简易自动挡(g_trans=0，左拨杆刹+摁住倒车)", "Simple Auto (g_trans=0, Lever A Brake+Rev)"),
                    Ets2TransmissionOption.RealAutomatic => Tr("真实自动挡(g_trans=1)", "Real Auto (g_trans=1)"),
                    Ets2TransmissionOption.Sequential => Tr("序列式手动挡(g_trans=2)", "Sequential (g_trans=2)"),
                    _ => "g_trans=0"
                };
                Log(Tr(
                    $"已自动备份并写入 {gameCn} 存档 {Path.GetFileName(r.ProfileDirectory)}：绑定 {r.BoundButtonsCount} 个vJoy按钮，刹车轴={(r.BrakeAxisBound ? "joy.rz" : "未占用")}，变速箱={transLabel}，已开启转向视角跟随并剥离 Steam Input 干扰。备份：{Path.GetFileName(r.ControlsBackupPath)}",
                    $"Backed up & patched {gameEn} profile {Path.GetFileName(r.ProfileDirectory)}: {r.BoundButtonsCount} vJoy buttons bound, brake={(r.BrakeAxisBound ? "joy.rz" : "unbound")}, gearbox={transLabel}, steering camera enabled & Steam Input isolated. Backup: {Path.GetFileName(r.ControlsBackupPath)}"));
            }
            if (Process.GetProcessesByName(procName).Length > 0)
                Log(Tr(
                    $"警告：{gameCn} 进程仍在运行！请勿直接退出游戏覆盖配置，建议在启动台重新进入存档，或退出后再点一次一键写入。",
                    $"Warning: {procName}.exe is still running! Reload your profile from Launchpad or close the game and click Apply once more."));
            else
                Log(Tr(
                    $"配置写入已完成！现在直接启动 {gameCn} 进入存档即可使用全部轴与拨杆功能。",
                    $"{gameEn} configuration applied! Launch the game to drive with all axes & cabin controls."));
        }
        catch (Exception ex) { Log(Tr($"写入游戏配置失败：{ex.GetBaseException().Message}", $"Failed to apply game config: {ex.GetBaseException().Message}")); }
    }

    private async void PulseSelectedNow_Click(object sender, RoutedEventArgs e) =>
        await TriggerSelectedBindingPulseAsync(delaySeconds: 0);

    private async void PulseSelectedDelayed_Click(object sender, RoutedEventArgs e) =>
        await TriggerSelectedBindingPulseAsync(delaySeconds: 3);

    private async void BindSteerAxis_Click(object sender, RoutedEventArgs e) =>
        await TriggerAxisBindAssistAsync(BindAssistAxisKind.Steering, Tr("转向轴 X", "Steering Axis X"));

    private async void BindThrottleAxis_Click(object sender, RoutedEventArgs e) =>
        await TriggerAxisBindAssistAsync(BindAssistAxisKind.Throttle, Tr("油门轴 Y", "Throttle Axis Y"));

    private async void BindBrakeAxis_Click(object sender, RoutedEventArgs e) =>
        await TriggerAxisBindAssistAsync(BindAssistAxisKind.Brake, Tr("刹车轴 Rz", "Brake Axis Rz"));

    private async Task TriggerAxisBindAssistAsync(BindAssistAxisKind axis, string axisLabel)
    {
        try
        {
            if (drivingAggregator.Armed)
                throw new InvalidOperationException(Tr("使用绑轴助手前请先点击“解除输出 (Disarm)”，以免与当前方向盘/踏板信号叠加。", "Please click 'Disarm' before using Axis Bind Assist so live steering/pedals do not interfere."));

            await EnsureOutputPumpRunningAsync(preserveArmedState: false);
            Log(Tr(
                $"【3秒绑轴助手】将在 3 秒后自动扫动 {axisLabel}（0→100%→0），请立即切入游戏点击目标轴绑定槽位…",
                $"[3s Axis Bind Assist] Sweeping {axisLabel} (0 -> 100% -> 0) in 3s — switch to the game and click the target axis slot now…"));
            await Task.Delay(TimeSpan.FromSeconds(3), closingToken.Token);
            lock (drivingLock)
                drivingAggregator.TriggerBindAssistAxisSweep(axis, MonotonicClock.NowUs, durationUs: 1_200_000);
            Log(Tr(
                $"正在发送 {axisLabel} 1.2 秒平滑扫轴信号…",
                $"Sending 1.2s smooth axis sweep on {axisLabel}…"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log(Tr($"绑轴助手失败：{ex.GetBaseException().Message}", $"Axis bind assist failed: {ex.GetBaseException().Message}")); }
    }

    private async Task TriggerSelectedBindingPulseAsync(int delaySeconds)
    {
        try
        {
            if (MappingsGrid.SelectedItem is not BindingRowViewModel selected)
                throw new InvalidOperationException(Tr("请先在下方键位映射表中点击选中一行要测试或绑定的功能。", "Select a binding row in the table first."));

            var isXbox = drivingAggregator.Profile.OutputBackend == OutputBackendKind.Xbox360;
            if (isXbox)
            {
                if (selected.XboxTarget == XboxControlTarget.None)
                    throw new InvalidOperationException(Tr("该行 Xbox 360 按键未绑定，请先在下拉框选择一个 Xbox 按键。", "Selected row has no Xbox 360 target assigned. Choose one first."));
                await EnsureOutputPumpRunningAsync(preserveArmedState: true);
                var target = selected.XboxTarget;
                var name = selected.DisplayName;
                if (delaySeconds > 0)
                {
                    Log(Tr(
                        $"【手动绑键助手】将在 {delaySeconds} 秒后触发 Xbox {XboxControlBits.ShortLabel(target)}（{name}），请切入游戏点击槽位…",
                        $"[Bind Assist] Pulsing Xbox {XboxControlBits.ShortLabel(target)} ({name}) in {delaySeconds}s — switch to the game now…"));
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), closingToken.Token);
                }
                lock (drivingLock)
                    drivingAggregator.TriggerBindAssistXboxPulse(target, MonotonicClock.NowUs, durationUs: 450_000);
                Log(Tr(
                    $"已发送 Xbox {XboxControlBits.ShortLabel(target)}（{name}）450ms 测试脉冲。",
                    $"Sent 450ms pulse on Xbox {XboxControlBits.ShortLabel(target)} ({name})."));
                return;
            }

            if (selected.VJoyButton is < 1 or > 32)
                throw new InvalidOperationException(Tr("该行 vJoy 按钮号为 0（已禁用），请先设为 1–32。", "Selected row has vJoy Button = 0 (disabled). Set it to 1–32 first."));

            await EnsureOutputPumpRunningAsync(preserveArmedState: true);
            var btn = selected.VJoyButton;
            var vName = selected.DisplayName;
            if (delaySeconds > 0)
            {
                Log(Tr(
                    $"【手动绑键助手】将在 {delaySeconds} 秒后触发 vJoy 按钮 B{btn}（{vName}），请立即切入游戏点击目标按键槽位…",
                    $"[Bind Assist] Pulsing vJoy Button B{btn} ({vName}) in {delaySeconds}s — switch to the game and click the target keybind slot now…"));
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), closingToken.Token);
            }
            lock (drivingLock)
                drivingAggregator.TriggerBindAssistPulse(btn, MonotonicClock.NowUs, durationUs: 450_000);
            Log(Tr(
                $"已发送 vJoy 按钮 B{btn}（{vName}）450ms 绑键脉冲信号。",
                $"Sent 450ms bind-assist pulse on vJoy Button B{btn} ({vName})."));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log(Tr($"脉冲发送失败：{ex.GetBaseException().Message}", $"Pulse failed: {ex.GetBaseException().Message}")); }
    }

    private void CalibrateCarNeutral_Click(object sender, RoutedEventArgs e)
    {
        var wheelRow = rows.FirstOrDefault(r => r.Role == "wheel");
        if (wheelRow is null) { Log(Tr("请先连接 wheel 右手柄并开启 IR。", "Connect Right Joy-Con as 'wheel' with IR enabled first.")); return; }
        lock (wheelRow.WheelGate) wheelRow.CarDecoder.CalibrateNeutral();
        Log(Tr(
            "已请求校准汽车纸板机关静态中位：请保持两侧拨杆、拉手松开，下一帧锁定画面将自动更新零位。",
            "Requested Car mechanism neutral calibration: keep paddles & pull-cord released; next locked IR frame will update rest neutral."));
    }

    private void ResetCarCounts_Click(object sender, RoutedEventArgs e)
    {
        var wheelRow = rows.FirstOrDefault(r => r.Role == "wheel");
        if (wheelRow is null) return;
        lock (wheelRow.WheelGate)
        {
            wheelRow.PullCount = wheelRow.SideLeverCount = wheelRow.LeftPaddleCount = wheelRow.RightPaddleCount = 0;
            wheelRow.LeftKnobCwCount = wheelRow.LeftKnobCcwCount = wheelRow.RightKnobCwCount = wheelRow.RightKnobCcwCount = 0;
        }
    }

    private void QuickResumePedal_Click(object sender, RoutedEventArgs e)
    {
        var pedalRow = rows.FirstOrDefault(r => r.Role == "pedal");
        if (pedalRow is null) { Log(Tr("请先连接左 Joy-Con 为 pedal 角色。", "Connect Left Joy-Con as 'pedal' first.")); return; }
        SessionsGrid.SelectedItem = pedalRow;
        ResumePedal_Click(sender, e);
    }

    private void QuickResumeAux_Click(object sender, RoutedEventArgs e)
    {
        var auxRow = rows.FirstOrDefault(r => r.Role == "aux");
        if (auxRow is null) { Log(Tr("请先连接第二只右 Joy-Con 为 aux 角色（飞机槽）。", "Connect 2nd Right Joy-Con as 'aux' (Plane slot) first.")); return; }
        SessionsGrid.SelectedItem = auxRow;
        ResumeAux_Click(sender, e);
    }

    private async void ArmDriving_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await EnsureOutputPumpRunningAsync();
            var inputs = ReadCurrentInputs(consumePulses: false);
            (bool Ok, string Message) result;
            lock (drivingLock)
                result = drivingAggregator.TryArm(inputs.Wheel, inputs.Pedal, inputs.Aux, inputs.Car, MonotonicClock.NowUs, IsEnglish);
            if (!result.Ok)
            {
                Log(Tr($"无法启用驾驶输出：{result.Message}", $"Cannot arm output: {result.Message}"));
                return;
            }
            var presetLabel = ControllerMappingProfile.GetLocalizedPresetName(drivingAggregator.Profile.ProfileId, drivingAggregator.Profile.ProfileName, IsEnglish);
            Log(Tr(result.Message + $" — 现在可以切入游戏驾驶（{presetLabel}）！", result.Message + $" — Ready to drive ({presetLabel})!"));
        }
        catch (Exception ex) { Log(Tr($"启用输出失败：{ex.GetBaseException().Message}", $"Arm failed: {ex.GetBaseException().Message}")); }
    }

    private void DisarmDriving_Click(object sender, RoutedEventArgs e)
    {
        lock (drivingLock) drivingAggregator.Disarm();
        Log(Tr("已解除驾驶输出 (Disarmed)，虚拟轴与按钮已归零。", "Output disarmed — virtual axes and buttons reset to neutral."));
    }

    private void EmergencyStop_Click(object sender, RoutedEventArgs e)
    {
        lock (drivingLock) drivingAggregator.EmergencyStop();
        Log(Tr("已触发急停归零 (E-Stop)：会话已重置，需确认各机构回中松开后重新启用。", "Emergency Stop (E-Stop) triggered: session reset to neutral. Return all controls to rest before re-arming."));
    }

    private async void RestartOutputHost_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShutdownDrivingOutputAsync();
            await EnsureOutputPumpRunningAsync();
            RefreshVJoySummary();
            var backendName = drivingAggregator.Profile.OutputBackend == OutputBackendKind.Xbox360 ? "Xbox 360 (ViGEmBus)" : "vJoy";
            Log(Tr(
                $"{backendName} 输出服务已重新连接（当前处于安全解除状态，请点击“启用驾驶输出”恢复）。",
                $"{backendName} OutputHost reconnected (currently Disarmed — click 'Arm Output' to resume driving)."));
        }
        catch (Exception ex) { Log(Tr($"重连输出服务失败：{ex.GetBaseException().Message}", $"Restart OutputHost failed: {ex.GetBaseException().Message}")); }
    }

    private static string? FindOutputHostExecutable()
    {
        string[] candidates =
        [
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "OutputHost", "LaboPc.OutputHost.exe")),
            Path.Combine(AppContext.BaseDirectory, "LaboPc.OutputHost.exe"),
            Path.Combine(ProjectRoot(), "artifacts", "OutputHost", "LaboPc.OutputHost.exe"),
            Path.Combine(ProjectRoot(), "src", "LaboPc.OutputHost", "bin", "Release", "net10.0", "LaboPc.OutputHost.exe"),
            Path.Combine(ProjectRoot(), "src", "LaboPc.OutputHost", "bin", "Debug", "net10.0", "LaboPc.OutputHost.exe"),
            Path.Combine(ProjectRoot(), "src", "LaboPc.OutputHost", "bin", "Release", "net8.0", "LaboPc.OutputHost.exe"),
            Path.Combine(ProjectRoot(), "src", "LaboPc.OutputHost", "bin", "Debug", "net8.0", "LaboPc.OutputHost.exe")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private async Task EnsureOutputPumpRunningAsync(bool preserveArmedState = false)
    {
        var desiredBackend = drivingAggregator.Profile.OutputBackend;
        if (outputPumpTask is { IsCompleted: false } && outputClient is not null && runningHostBackend == desiredBackend)
            return;

        var keepArmed = false;
        if (preserveArmedState && runningHostBackend == desiredBackend)
            lock (drivingLock) keepArmed = drivingAggregator.Armed;
        await ShutdownDrivingOutputAsync();
        if (keepArmed)
        {
            var inputs = ReadCurrentInputs(consumePulses: false);
            lock (drivingLock) drivingAggregator.TryArm(inputs.Wheel, inputs.Pedal, inputs.Aux, inputs.Car, MonotonicClock.NowUs);
        }

        var backendFlag = desiredBackend == OutputBackendKind.Xbox360 ? "--backend xbox360" : "--backend vjoy";
        var backendLabel = desiredBackend == OutputBackendKind.Xbox360 ? "Xbox 360 (ViGEmBus)" : "vJoy";

        OutputClient? client = null;
        try
        {
            if (runningHostBackend == desiredBackend)
            {
                using var quickCts = new CancellationTokenSource(250);
                client = await OutputClient.ConnectAsync("LaboPc.Output", quickCts.Token);
                Log(Tr("已连接到正在运行的 LaboPc.OutputHost 服务。", "Connected to running LaboPc.OutputHost service."));
            }
        }
        catch { }

        if (client is null)
        {
            var exe = FindOutputHostExecutable()
                ?? throw new FileNotFoundException(Tr("未找到 LaboPc.OutputHost.exe，请先运行 build.ps1 -Publish。", "LaboPc.OutputHost.exe not found. Run build.ps1 -Publish first."));
            var psi = new ProcessStartInfo(exe, backendFlag)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!
            };
            var proc = Process.Start(psi) ?? throw new IOException(Tr("无法启动 LaboPc.OutputHost 进程。", "Failed to start LaboPc.OutputHost process."));
            proc.OutputDataReceived += (_, args) => { if (!string.IsNullOrWhiteSpace(args.Data)) Log($"[OutputHost] {args.Data}"); };
            proc.ErrorDataReceived += (_, args) => { if (!string.IsNullOrWhiteSpace(args.Data)) Log($"[OutputHost ERR] {args.Data}"); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            outputHostProcess = proc;

            await Task.Delay(250, closingToken.Token);
            if (proc.HasExited)
                throw new IOException(Tr(
                    $"OutputHost ({backendLabel}) 启动后退出 (代码 {proc.ExitCode})，请检查驱动是否已安装或被其他程序占用。",
                    $"OutputHost ({backendLabel}) exited immediately (code {proc.ExitCode}). Check whether the virtual driver is installed and free."));
            client = await OutputClient.ConnectAsync("LaboPc.Output", closingToken.Token);
            runningHostBackend = desiredBackend;
            Log(Tr(
                $"已自动启动并连接 {backendLabel} 输出守护进程（事件驱动即时写入 + 100Hz 安全看门狗）。",
                $"Started & connected to {backendLabel} OutputHost watchdog (event-driven low-latency write + 100Hz safety gate)."));
        }

        outputClient = client;
        outputPumpCts = CancellationTokenSource.CreateLinkedTokenSource(closingToken.Token);
        outputPumpTask = Task.Run(() => RunOutputPumpAsync(client, outputPumpCts.Token));
    }

    private async Task RunOutputPumpAsync(OutputClient client, CancellationToken ct)
    {
        try
        {
            var initNow = MonotonicClock.NowUs;
            ControlSnapshot disarmedInit;
            var wasArmed = false;
            lock (drivingLock)
            {
                wasArmed = drivingAggregator.Armed;
                if (wasArmed) drivingAggregator.Disarm();
                disarmedInit = drivingAggregator.BuildSnapshot(initNow,
                    default, 0, 0, default, 0, 0, null, null, 0, 0, CarMechanismFrameState.Empty(), false).Snapshot;
                localSafetyGate.Accept(disarmedInit, initNow);
            }
            await client.SendAsync(disarmedInit, ct);
            if (wasArmed)
            {
                var initInputs = ReadCurrentInputs(consumePulses: false);
                lock (drivingLock) drivingAggregator.TryArm(initInputs.Wheel, initInputs.Pedal, initInputs.Aux, initInputs.Car, MonotonicClock.NowUs);
            }

            using var pumpTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            var activeClient = client;
            while (await pumpTimer.WaitForNextTickAsync(ct))
            {
                var inputs = ReadCurrentInputs(consumePulses: true);
                ControlSnapshot snapshot;
                lock (drivingLock)
                {
                    var now = MonotonicClock.NowUs;
                    var built = drivingAggregator.BuildSnapshot(
                        now,
                        inputs.Wheel, inputs.WheelButtons, inputs.WheelButtonsUs,
                        inputs.Pedal, inputs.PedalButtons, inputs.PedalButtonsUs,
                        inputs.Aux, inputs.AuxShiftPulse, inputs.AuxButtons, inputs.AuxButtonsUs,
                        inputs.Car, inputs.CarHasFreshEvents,
                        inputs.WheelStick, inputs.PedalStick, inputs.AuxStick,
                        inputs.AuxTrigger, inputs.AuxTriggerHasFreshEvents);
                    snapshot = built.Snapshot;
                    latestReadinessText = built.Diagnostics.ReadinessMessage;
                    localSafetyGate.Accept(snapshot, now);
                    latestOutputState = localSafetyGate.Tick(now);
                    latestGateStatus = localSafetyGate.Status;
                }
                try
                {
                    await activeClient.SendAsync(snapshot, ct);
                }
                catch (Exception sendEx) when (!ct.IsCancellationRequested)
                {
                    Log(Tr(
                        $"输出管道短暂波动 ({sendEx.GetBaseException().Message})，正在自动重连 OutputHost…",
                        $"Output pipe transient glitch ({sendEx.GetBaseException().Message}), reconnecting to OutputHost…"));
                    try { await activeClient.DisposeAsync(); } catch { }
                    activeClient = await OutputClient.ConnectAsync("LaboPc.Output", ct);
                    outputClient = activeClient;
                    Log(Tr("输出管道已自动恢复连接。", "Output pipe reconnected automatically."));
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (drivingLock) { drivingAggregator.Disarm(); latestGateStatus = "pipe disconnected"; }
            Log(Tr($"输出通道中断：{ex.GetBaseException().Message}", $"Output channel disconnected: {ex.GetBaseException().Message}"));
        }
    }

    private (WheelTracking Wheel, uint WheelButtons, long WheelButtonsUs, JoyStickState WheelStick,
        PedalTracking Pedal, uint PedalButtons, long PedalButtonsUs, JoyStickState PedalStick,
        AuxTracking? Aux, ShiftDirection? AuxShiftPulse, uint AuxButtons, long AuxButtonsUs, JoyStickState AuxStick,
        PlaneTriggerState AuxTrigger, bool AuxTriggerHasFreshEvents,
        CarMechanismFrameState Car, bool CarHasFreshEvents) ReadCurrentInputs(bool consumePulses)
    {
        WheelTracking wheel = default;
        uint wheelButtons = 0; long wheelButtonsUs = 0;
        JoyStickState wheelStick = default;
        CarMechanismFrameState car = CarMechanismFrameState.Empty();
        var carEvents = false;

        var wheelRow = rows.FirstOrDefault(r => r.Role == "wheel");
        if (wheelRow is not null)
        {
            var rep = Volatile.Read(ref wheelRow.Latest);
            wheelButtonsUs = Interlocked.Read(ref wheelRow.LastInputUs);
            wheelButtons = rep?.Buttons ?? 0;
            if (rep is not null) wheelStick = new JoyStickState(rep.StickX, rep.StickY);
            lock (wheelRow.WheelGate)
            {
                var nowUs = MonotonicClock.NowUs;
                wheel = wheelRow.WheelTracker.CheckFresh(nowUs);
                car = wheelRow.CarDecoder.CheckFresh(nowUs);
                if (consumePulses)
                {
                    var hasAny = wheelRow.PendingPullPulse || wheelRow.PendingSideLeverEdge
                        || wheelRow.PendingLeftPaddlePulse || wheelRow.PendingRightPaddlePulse
                        || wheelRow.PendingLeftKnobStep != KnobStep.None || wheelRow.PendingRightKnobStep != KnobStep.None;
                    if (hasAny)
                    {
                        car = car with
                        {
                            PullPulse = wheelRow.PendingPullPulse,
                            SideLeverChanged = wheelRow.PendingSideLeverEdge,
                            LeftPaddlePulse = wheelRow.PendingLeftPaddlePulse,
                            RightPaddlePulse = wheelRow.PendingRightPaddlePulse,
                            LeftKnobStep = wheelRow.PendingLeftKnobStep,
                            RightKnobStep = wheelRow.PendingRightKnobStep
                        };
                        wheelRow.PendingPullPulse = wheelRow.PendingSideLeverEdge = false;
                        wheelRow.PendingLeftPaddlePulse = wheelRow.PendingRightPaddlePulse = false;
                        wheelRow.PendingLeftKnobStep = wheelRow.PendingRightKnobStep = KnobStep.None;
                        carEvents = true;
                    }
                }
            }
        }

        PedalTracking pedal = default;
        uint pedalButtons = 0; long pedalButtonsUs = 0;
        JoyStickState pedalStick = default;
        var pedalRow = rows.FirstOrDefault(r => r.Role == "pedal");
        if (pedalRow is not null)
        {
            var rep = Volatile.Read(ref pedalRow.Latest);
            pedalButtonsUs = Interlocked.Read(ref pedalRow.LastInputUs);
            pedalButtons = rep?.Buttons ?? 0;
            if (rep is not null) pedalStick = new JoyStickState(rep.StickX, rep.StickY);
            lock (pedalRow.PedalGate)
                if (pedalRow.PedalTracker is not null) pedal = pedalRow.PedalTracker.CheckFresh(MonotonicClock.NowUs);
        }

        AuxTracking? aux = null;
        ShiftDirection? auxShift = null;
        uint auxButtons = 0; long auxButtonsUs = 0;
        JoyStickState auxStick = default;
        var auxTrigger = PlaneTriggerState.Empty();
        var auxTriggerEvents = false;
        var auxRow = rows.FirstOrDefault(r => r.Role == "aux");
        if (auxRow is not null)
        {
            var rep = Volatile.Read(ref auxRow.Latest);
            auxButtonsUs = Interlocked.Read(ref auxRow.LastInputUs);
            auxButtons = rep?.Buttons ?? 0;
            if (rep is not null) auxStick = new JoyStickState(rep.StickX, rep.StickY);
            lock (auxRow.AuxGate)
            {
                var nowUs = MonotonicClock.NowUs;
                if (auxRow.AuxTracker is not null) aux = auxRow.AuxTracker.CheckFresh(nowUs);
                auxTrigger = auxRow.AuxTriggerDecoder.CheckFresh(nowUs);
                if (consumePulses)
                {
                    auxShift = auxRow.PendingAuxShift;
                    auxRow.PendingAuxShift = null;
                    if (auxRow.PendingAuxTriggerPulse)
                    {
                        auxTrigger = auxTrigger with { TriggerPulse = true };
                        auxRow.PendingAuxTriggerPulse = false;
                        auxTriggerEvents = true;
                    }
                }
            }
        }

        return (wheel, wheelButtons, wheelButtonsUs, wheelStick,
            pedal, pedalButtons, pedalButtonsUs, pedalStick,
            aux, auxShift, auxButtons, auxButtonsUs, auxStick,
            auxTrigger, auxTriggerEvents,
            car, carEvents);
    }

    private async Task ShutdownDrivingOutputAsync()
    {
        lock (drivingLock) drivingAggregator.Disarm();
        if (outputClient is not null)
        {
            try
            {
                var now = MonotonicClock.NowUs;
                ControlSnapshot disarmSnap;
                lock (drivingLock)
                    disarmSnap = drivingAggregator.BuildSnapshot(now,
                        default, 0, 0, default, 0, 0, null, null, 0, 0, CarMechanismFrameState.Empty(), false).Snapshot;
                await outputClient.SendAsync(disarmSnap);
            }
            catch { }
        }
        if (outputPumpCts is not null) { outputPumpCts.Cancel(); }
        if (outputPumpTask is not null) { try { await outputPumpTask; } catch { } outputPumpTask = null; }
        outputPumpCts?.Dispose(); outputPumpCts = null;
        if (outputClient is not null) { try { await outputClient.DisposeAsync(); } catch { } outputClient = null; }
        if (outputHostProcess is not null)
        {
            try { if (!outputHostProcess.HasExited) { outputHostProcess.Kill(); await outputHostProcess.WaitForExitAsync(); } }
            catch { }
            finally { outputHostProcess.Dispose(); outputHostProcess = null; }
        }
        runningHostBackend = null;
        lock (drivingLock) { latestOutputState = OutputState.Neutral; latestGateStatus = "disarmed"; }
    }

    private void UpdateDrivingView()
    {
        var previewInputs = ReadCurrentInputs(consumePulses: false);
        string gateStatus;
        OutputState outState;
        bool isArmed;
        string readinessReason;
        OutputBackendKind backend;

        lock (drivingLock)
        {
            isArmed = drivingAggregator.Armed;
            backend = drivingAggregator.Profile.OutputBackend;
            var check = drivingAggregator.CheckReadiness(previewInputs.Wheel, previewInputs.Pedal, previewInputs.Aux, previewInputs.Car, MonotonicClock.NowUs, requireNeutral: false, english: IsEnglish);
            readinessReason = check.Reason;
            gateStatus = outputPumpTask is { IsCompleted: false } ? latestGateStatus : "disarmed";
            outState = outputPumpTask is { IsCompleted: false } ? latestOutputState : OutputState.Neutral;
        }

        var backendTag = backend == OutputBackendKind.Xbox360 ? "Xbox 360" : "vJoy";

        if (isArmed && gateStatus == "armed")
        {
            DrivingStatusText.Text = Tr(
                $"输出状态：正在向 {backendTag} 稳定输出 (Armed) · {readinessReason}（游戏内长按钥匙 R+ZR 1.2秒免切屏归中）",
                $"Output: ARMED -> {backendTag} · {readinessReason} (Hold Car Key R+ZR 1.2s in-game to recenter)");
            DrivingStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x1B, 0x7F, 0x4B));
        }
        else if (gateStatus.StartsWith("recovering", StringComparison.Ordinal))
        {
            DrivingStatusText.Text = Tr(
                $"蓝牙缓冲自动恢复中：{gateStatus} — 唤醒手柄、方向盘扶正并松开踏板即可自动恢复，无需切出游戏",
                $"Bluetooth Auto-Recovering: {gateStatus} — wake Joy-Con, center wheel & release pedal to resume automatically");
            DrivingStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xB5, 0x47, 0x08));
        }
        else if (gateStatus.StartsWith("fault", StringComparison.Ordinal) || gateStatus.StartsWith("waiting", StringComparison.Ordinal))
        {
            DrivingStatusText.Text = Tr(
                $"输出安全保护：{gateStatus} — 请点击“解除输出”，回正松开后再点“启用驾驶输出”",
                $"Safety Gate Protection: {gateStatus} — click 'Disarm', return controls to neutral, then click 'Arm Output'");
            DrivingStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0x23, 0x18));
        }
        else
        {
            DrivingStatusText.Text = Tr(
                $"输出状态：安全解除 (Disarmed · {backendTag}) · 准备检查：{readinessReason}",
                $"Output: Disarmed ({backendTag}) · Readiness: {readinessReason}");
            DrivingStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x85, 0x5B, 0x14));
        }

        if (backend == OutputBackendKind.Xbox360)
        {
            var xBtns = new List<string>();
            for (var i = 1; i <= XboxControlBits.MaxTargetId; i++)
                if ((outState.XboxButtons & (1u << (i - 1))) != 0)
                    xBtns.Add(XboxControlBits.ShortLabel((XboxControlTarget)i));
            var xBtnText = xBtns.Count == 0 ? Tr("无", "None") : string.Join(",", xBtns);
            LiveOutputAxesText.Text = IsEnglish
                ? FormattableString.Invariant($"Xbox  LX: {outState.Steering,+6:F3} | RT: {outState.Throttle,4:P0} | LT: {outState.Brake,4:P0} | Btns: {xBtnText}")
                : FormattableString.Invariant($"Xbox  左摇杆X: {outState.Steering,+6:F3} | 油门RT: {outState.Throttle,4:P0} | 刹车LT: {outState.Brake,4:P0} | 键: {xBtnText}");
        }
        else
        {
            var activeBtns = new List<int>();
            for (var b = 1; b <= 32; b++)
                if ((outState.Buttons & (1u << (b - 1))) != 0) activeBtns.Add(b);
            var btnText = activeBtns.Count == 0 ? Tr("无", "None") : string.Join(",", activeBtns.Select(b => $"B{b}"));
            LiveOutputAxesText.Text = IsEnglish
                ? FormattableString.Invariant($"Axes  Steer X: {outState.Steering,+6:F3} | Throttle Y: {outState.Throttle,4:P0} | Brake Rz: {outState.Brake,4:P0} | Btns: {btnText}")
                : FormattableString.Invariant($"输出轴  转向X: {outState.Steering,+6:F3} | 油门Y: {outState.Throttle,4:P0} | 刹车Rz: {outState.Brake,4:P0} | 按钮: {btnText}");
        }

        var auxRowLive = rows.FirstOrDefault(r => r.Role == "aux");
        if (auxRowLive is null)
        {
            AuxLiveSummaryText.Text = drivingAggregator.Profile.SetupMode == ControllerSetupMode.ThreeController
                ? Tr(
                    "飞机中控 (aux)：未连接 — 请点上方“一键连齐手柄”连接飞机槽右手柄",
                    "Plane Console (aux): Disconnected — click 'Auto-Connect All' above to connect the 2nd Right Joy-Con")
                : Tr(
                    "飞机中控 (aux)：当前为 2手柄模式（无需连接 aux）",
                    "Plane Console (aux): 2-Joy-Con mode active ('aux' not required)");
        }
        else
        {
            int upCnt, downCnt, trigCnt;
            lock (auxRowLive.AuxGate)
            {
                upCnt = auxRowLive.AuxShiftsUp;
                downCnt = auxRowLive.AuxShiftsDown;
                trigCnt = auxRowLive.AuxTriggerCount;
            }
            var tState = previewInputs.AuxTrigger;
            var trigLabel = tState.ReferenceLocked
                ? (tState.TriggerActive
                    ? Tr($"【射击键扣下!】({trigCnt}次)", $"[TRIGGER PULLED!] ({trigCnt}x)")
                    : Tr($"射击键就绪({trigCnt}次)", $"Trigger Ready ({trigCnt}x)"))
                : Tr("射击键红外待锁定", "Trigger IR Locking…");
            var usesTiltShift = drivingAggregator.Profile.GameIntegration is GameIntegrationKind.Ets2 or GameIntegrationKind.Ats
                && drivingAggregator.Profile.Transmission != Ets2TransmissionOption.SimpleAutomatic;
            if (!usesTiltShift && drivingAggregator.Profile.TwoControllerBrake != TwoControllerBrakeMode.AuxPlaneAnalog)
            {
                AuxLiveSummaryText.Text = Tr(
                    $"飞机中控 (aux) 已激活 [免姿态校准]：{trigLabel} · 裸露钥匙按键与摇杆直接可用",
                    $"Plane Console (aux) Active [Zero Tilt Calib]: {trigLabel} · Exposed buttons & thumbstick ready");
            }
            else
            {
                AuxLiveSummaryText.Text = previewInputs.Aux is { Valid: true } av
                    ? (IsEnglish
                        ? FormattableString.Invariant($"Plane Console (aux) Ready: Roll Shift {av.Position.Shift:+0.00;-0.00;0.00} (±0.38, Up {upCnt}/Dn {downCnt}) · {trigLabel} · All buttons active")
                        : FormattableString.Invariant($"飞机中控 (aux) 就绪：横滚换挡量 {av.Position.Shift:+0.00;-0.00;0.00} (±0.38触发，累计 升{upCnt}/降{downCnt}) · {trigLabel} · 裸露钥匙按键全激活"))
                    : Tr(
                        "飞机中控 (aux) 待恢复：请松开飞机摇杆保持自然静止，或点击上方“恢复飞机换挡与扳机 (aux)”",
                        "Plane Console (aux) awaiting rest: release Plane Stick steadily or click 'Resume Plane & Trigger (aux)'");
            }
        }

        var wheelRow = rows.FirstOrDefault(r => r.Role == "wheel");
        if (wheelRow is null)
        {
            CarMechanismsText.Text = Tr(
                "尚未连接 wheel 右手柄。连接并开启 IR 后，此处实时显示纸板全部拨杆、旋钮和拉手状态。",
                "Right Joy-Con ('wheel') not connected yet. Connect with IR enabled to monitor all Car cardboard levers, knobs & pull-cord.");
            return;
        }

        var rHeld = (previewInputs.WheelButtons & DrivingControllerAggregator.RightButtonR) != 0;
        var zrHeld = (previewInputs.WheelButtons & DrivingControllerAggregator.RightButtonZR) != 0;
        int pullCnt, sideCnt, lpCnt, rpCnt, lCw, lCcw, rCw, rCcw;
        double aBase, aDownThr;
        bool aBaseReady;
        int aBins, aZoneBlobs;
        lock (wheelRow.WheelGate)
        {
            aBase = wheelRow.CarDecoder.SideLeverBaseline;
            aDownThr = wheelRow.CarDecoder.SideLeverOccludeThreshold;
            aBaseReady = wheelRow.CarDecoder.SideLeverBaselineReady;
            aBins = wheelRow.CarDecoder.SideLeverLearnedBins;
            aZoneBlobs = wheelRow.CarDecoder.SideLeverZoneBlobCount;
            pullCnt = wheelRow.PullCount; sideCnt = wheelRow.SideLeverCount;
            lpCnt = wheelRow.LeftPaddleCount; rpCnt = wheelRow.RightPaddleCount;
            lCw = wheelRow.LeftKnobCwCount; lCcw = wheelRow.LeftKnobCcwCount;
            rCw = wheelRow.RightKnobCwCount; rCcw = wheelRow.RightKnobCcwCount;
        }

        var c = previewInputs.Car;
        var cfLive = Volatile.Read(ref wheelRow.ClusterFrame);
        if (IsEnglish)
        {
            var lockEn = c.ReferenceLocked
                ? (cfLive is not null ? $"Locked 320×240 On-Chip Cluster ({cfLive.Clusters.Length} blobs)" : $"Locked 4-Marker Ref (BG {c.BackgroundLevel})")
                : $"Awaiting 4-Marker Ref ({c.GeometryStatus})";
            var rEn = rHeld ? "[PRESSED]" : "Released";
            var zrEn = zrHeld ? "[PRESSED]" : "Released";
            var lpEn = c.LeftPaddleActive ? "[ACTIVE]  " : "Neutral   ";
            var rpEn = c.RightPaddleActive ? "[ACTIVE]  " : "Neutral   ";
            var lCodeEn = c.LeftKnobCode?.ToString(CultureInfo.InvariantCulture) ?? "—";
            var rCodeEn = c.RightKnobCode?.ToString(CultureInfo.InvariantCulture) ?? "—";
            var sideEn = c.SideLeverActive ? "[BRAKE 100%]" : "Up / 0%     ";
            var pullEn = c.PullActive ? "[PULLED]    " : "Released    ";
            var aMetricEn = cfLive is not null ? "Area" : "Contrast";
            var aDiagEn = cfLive is null ? ""
                : aBaseReady ? FormattableString.Invariant($" (rest {aBase:F0}, down<={aDownThr:F0}, {aBins}/24 angles, {aZoneBlobs} blob)") : " (learning rest…)";
            CarMechanismsText.Text = FormattableString.Invariant(
                $"IR Tracking : {lockEn}\nCar Key Btns: Top R={rEn}   ZR={zrEn}   Face X/Y/A/B/+ Enabled\nA Side Lever: {sideEn}  {aMetricEn} {c.SideLeverContrast,4:F0}{aDiagEn}   Pulls {sideCnt}\nB Pull-Cord : {pullEn}  Travel {c.PullPosition,4:P0}   Pulses {pullCnt}\nC Left Stalk: {lpEn}  Travel {c.LeftPaddleTravel,4:P0}   Count {lpCnt}\nD RightStalk: {rpEn}  Travel {c.RightPaddleTravel,4:P0}   Count {rpCnt}\nE Left Knob : State {lCodeEn}   CW {lCw} / CCW {lCcw}\nF Right Knob: State {rCodeEn}   CW {rCw} / CCW {rCcw}");
            return;
        }

        var lockBadge = c.ReferenceLocked
            ? (cfLive is not null ? $"已锁定 320×240 硬件聚类 ({cfLive.Clusters.Length} 亮斑)" : $"已锁定四点基准 (背景灰度 {c.BackgroundLevel})")
            : $"等待四点基准 ({c.GeometryStatus})";
        var rText = rHeld ? "【按下】" : "松开";
        var zrText = zrHeld ? "【按下】" : "松开";
        var lpState = c.LeftPaddleActive ? "【拨动触发】" : "中位松开    ";
        var rpState = c.RightPaddleActive ? "【拨动触发】" : "中位松开    ";
        var lCode = c.LeftKnobCode?.ToString(CultureInfo.InvariantCulture) ?? "—";
        var rCode = c.RightKnobCode?.ToString(CultureInfo.InvariantCulture) ?? "—";
        var sideState = c.SideLeverActive ? "【下拨刹住 100%】" : "朝上松开 0%    ";
        var pullState = c.PullActive ? "【拉出触发】" : "松开复位    ";
        var aMetricLabel = cfLive is not null ? "贴片面积" : "贴片对比";
        var aDiag = cfLive is null ? ""
            : aBaseReady ? FormattableString.Invariant($"（本角度基线 {aBase:F0}，≤{aDownThr:F0} 判下拨，已学 {aBins}/24 角度，区内 {aZoneBlobs} 斑）") : "（学习静止基线中…）";
        CarMechanismsText.Text = FormattableString.Invariant(
            $"IR定位状态 : {lockBadge}\n钥匙实体键 : 顶部R键={rText}   肩键ZR={zrText}   面板X/Y/A/B/+均已启用\nA 左侧拨杆 : {sideState}  {aMetricLabel} {c.SideLeverContrast,4:F0}{aDiag}   下拨 {sideCnt} 次\nB 右侧拉手 : {pullState}  拉绳行程 {c.PullPosition,4:P0}   触发 {pullCnt} 次\nC 左上拨杆 : {lpState}  位移 {c.LeftPaddleTravel,4:P0}   触发 {lpCnt} 次\nD 右上拨杆 : {rpState}  位移 {c.RightPaddleTravel,4:P0}   触发 {rpCnt} 次\nE 左上旋钮 : 档位 {lCode}   正转 {lCw} 步 / 反转 {lCcw} 步\nF 右上旋钮 : 档位 {rCode}   正转 {rCw} 步 / 反转 {rCcw} 步");
    }

    private static int ClosestOptionIndex(double[] options, double value)
    {
        var bestIdx = 0;
        var bestDiff = double.MaxValue;
        for (var i = 0; i < options.Length; i++)
        {
            var diff = Math.Abs(options[i] - value);
            if (diff < bestDiff) { bestDiff = diff; bestIdx = i; }
        }
        return bestIdx;
    }
}
