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

        public ButtonBindBehavior Behavior
        {
            get => behavior;
            set { if (behavior == value) return; behavior = value; OnChanged(nameof(Behavior)); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public BindingRowViewModel(LogicalBinding model, bool english)
        {
            ActionId = model.ActionId;
            var txt = ControllerMappingProfile.GetActionText(model.ActionId);
            zhDefaultName = string.IsNullOrEmpty(txt.ZhName) ? model.DisplayName : txt.ZhName;
            enDefaultName = string.IsNullOrEmpty(txt.EnName) ? model.DisplayName : txt.EnName;
            zhDefaultFunction = txt.ZhFunction;
            enDefaultFunction = txt.EnFunction;

            displayName = english ? enDefaultName : zhDefaultName;
            ets2Function = LocalizeFunctionText(model.Ets2Function, english);
            vJoyButton = model.VJoyButton;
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

        public LogicalBinding ToModel() => new(ActionId, displayName, ets2Function, vJoyButton, behavior);
        private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed record BehaviorOption(ButtonBindBehavior Value, string Label);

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

    private readonly object drivingLock = new();
    private readonly DrivingControllerAggregator drivingAggregator = DrivingControllerAggregator.CreateForDriving();
    private readonly OutputSafetyGate localSafetyGate = OutputSafetyGate.CreateForDriving();
    private readonly ObservableCollection<BindingRowViewModel> bindingRows = [];
    private OutputClient? outputClient;
    private Process? outputHostProcess;
    private CancellationTokenSource? outputPumpCts;
    private Task? outputPumpTask;
    private OutputState latestOutputState = OutputState.Neutral;
    private string latestGateStatus = "disarmed";
    private string latestReadinessText = "等待连接手柄";
    private int detectedVJoyButtons;
    private bool suppressProfileEvents;

    private static string MappingProfilePath() => Path.Combine(ProjectRoot(), "profiles", "ets2-mapping.json");

    private void InitializeDrivingPanel(UiLang? forcedLang = null)
    {
        ControllerMappingProfile profile;
        try { profile = ControllerMappingProfile.LoadOrDefault(MappingProfilePath()); }
        catch { profile = ControllerMappingProfile.CreateDefaultEts2(); }

        uiLang = forcedLang ?? UiLocalizer.ParseLanguage(profile.UiLanguage);
        CurrentUiIsEnglish = IsEnglish;
        suppressLanguageEvents = true;
        try { LanguagePicker.SelectedIndex = IsEnglish ? 1 : 0; }
        finally { suppressLanguageEvents = false; }

        BehaviorColumn.ItemsSource = IsEnglish ? BehaviorOptionsEn : BehaviorOptionsZh;
        BehaviorColumn.DisplayMemberPath = nameof(BehaviorOption.Label);
        BehaviorColumn.SelectedValuePath = nameof(BehaviorOption.Value);
        MappingsGrid.ItemsSource = bindingRows;

        ApplyStaticTexts();
        ApplyProfileToUi(profile);
    }

    private void ApplyUiLanguage()
    {
        suppressProfileEvents = true;
        try
        {
            ApplyStaticTexts();
            BehaviorColumn.ItemsSource = IsEnglish ? BehaviorOptionsEn : BehaviorOptionsZh;
            foreach (var rowVm in bindingRows)
                rowVm.RefreshLanguage(IsEnglish);
            MappingsGrid.Items.Refresh();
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
            "Labo PC Driver — 欧卡2 (ETS2) 原槽方向盘与全机关控制台",
            "Labo PC Driver — Euro Truck Simulator 2 (ETS2) Toy-Con 03 Cockpit Console");
        HeaderTitleText.Text = Tr(
            "Labo Toy-Con 03 欧卡2 (ETS2) 驾驶控制台",
            "Labo Toy-Con 03 — Euro Truck Simulator 2 Driving Console");
        HeaderSubtitleText.Text = Tr(
            "默认主力：简易自动挡（左拨杆 A 下拨刹停 + 摁住自动转倒车，飞机套件免校准专做裸露按键中控台 + 射击键提升桥）；下拉框仍完整保留原飞机摇杆换挡模式。",
            "Default: Simple Automatic (Lever A brakes + hold to auto-reverse; Plane acts as zero-calibration button box + Lift Axle trigger); Plane tilt-shifter modes remain selectable.");
        LangLabelText.Text = Tr("🌐 语言 / Lang:", "🌐 Lang / 语言:");
        OpenVJoyConfigButton.Content = Tr("打开 Configure vJoy (建议设32键)", "Configure vJoy (Set 32 Buttons)");
        DiagnoseVJoyButton.Content = Tr("诊断 vJoy", "Check vJoy");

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

        DriveModeLabelText.Text = Tr("驾驶模式：", "Setup:");
        SetupMode3Item.Content = Tr("3手柄：方向盘+踏板+飞机中控", "3 Joy-Cons: Wheel + Pedal + Plane");
        SetupMode2Item.Content = Tr("2手柄：方向盘+踏板 (充电备用)", "2 Joy-Cons: Wheel + Pedal (Charging)");
        BrakeSourceLabelText.Text = Tr("刹车源：", "Brake:");
        BrakeSideLeverItem.Content = Tr("左侧拨杆 A 下拨刹车 (推荐)", "Car Lever A Pull-Down (Rec.)");
        BrakePullItem.Content = Tr("右侧拉手 B 线性刹车 (Rz)", "Car Pull-Cord B Analog (Rz)");
        BrakeAuxItem.Content = Tr("飞机摇杆前推刹车 (仅3手柄)", "Plane Stick Push Forward (3-JC)");
        BrakeNoneItem.Content = Tr("键盘 / 独立按钮刹车 (Rz=0)", "Keyboard / Button Brake (Rz=0)");
        TransmissionLabelText.Text = Tr("欧卡挡位：", "Gearbox:");
        TransSimpleItem.Content = Tr("简易自动挡 (左拨杆刹+倒车，推荐)", "Simple Auto (Lever A Brake+Rev, Rec.)");
        TransRealItem.Content = Tr("真实自动挡 (保留飞机右D·左N/R)", "Real Auto (Plane Right=D, Left=N/R)");
        TransSeqItem.Content = Tr("序列式手动挡 (保留飞机拨1-12挡)", "Sequential (Plane Tilt Gears 1-12)");
        HoldToReverseBox.Content = Tr("摁住左拨杆转倒车", "Hold Lever A -> Reverse");
        HoldToReverseBox.ToolTip = Tr(
            "简易自动挡下，下拨保持左侧拨杆 A 时，刹停后自动补发一次松刹再踩脉冲，无需来回拨动即可直接进入倒车",
            "In Simple Automatic mode, holding Car Left Lever A down brakes to a stop and automatically pulses Rz to engage Reverse");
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
        RightKnobFallbackBox.Content = Tr("F右旋钮贴纸容错模式（任意换挡触发灯光步进）", "F Right Knob Sticker Fallback (any step cycles lights)");
        LeftKnobFallbackBox.Content = Tr("E左旋钮单键模式", "E Left Knob Single-Button Fallback");

        TabMappings.Header = Tr("2. 欧卡2 键位映射表", "2. ETS2 Key & Button Mappings");
        ApplyEts2Button.Content = Tr("一键写入欧卡2配置 (自动备份 controls.sii)", "1-Click Apply ETS2 Config (Auto-Backups controls.sii)");
        PulseNowButton.Content = Tr("立即脉冲测试选中项", "Test Pulse Now");
        PulseDelayedButton.Content = Tr("3秒后发绑键信号 (手动绑键助手)", "Pulse in 3s (In-Game Bind Assist)");
        SaveMappingButton.Content = Tr("保存键位配置", "Save Mapping");
        ResetMappingButton.Content = Tr("恢复默认键位", "Reset Defaults");
        MappingTipText.Text = Tr(
            "提示：可直接点“一键写入欧卡2配置”（退出欧卡2设置界面或重启游戏生效）；若想在欧卡2界面手动改键，选中下方一行点“3秒后发绑键信号”，再切去欧卡点槽位即可稳绑！建议在 Steam 右键欧卡2 → 属性 → 控制器 → 选“禁用 Steam 输入”。",
            "Tip: Close ETS2 first and click '1-Click Apply ETS2 Config' to auto-bind all axes & buttons! For manual binding inside ETS2, select a row, click 'Pulse in 3s', then click the slot in ETS2. Recommended: Steam -> ETS2 Properties -> Controller -> Disable Steam Input.");
        ColMapPhysical.Header = Tr("实物机关", "Labo Physical Input");
        ColMapFunction.Header = Tr("欧卡2 建议绑定功能 (可改备注)", "ETS2 Bound Function (Editable Note)");
        ColMapVJoyBtn.Header = Tr("vJoy按钮(0-32)", "vJoy Btn (0-32)");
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

    private void ApplyProfileToUi(ControllerMappingProfile profile)
    {
        suppressProfileEvents = true;
        try
        {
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
            InvertAuxShiftBox.IsChecked = profile.InvertAuxShiftDirections;
            SwapPaddlesBox.IsChecked = profile.SwapLeftRightPaddles;
            RightKnobFallbackBox.IsChecked = profile.RightKnobSinglePulseFallback;
            LeftKnobFallbackBox.IsChecked = profile.LeftKnobSinglePulseFallback;

            bindingRows.Clear();
            foreach (var b in profile.Bindings)
            {
                var vm = new BindingRowViewModel(b, IsEnglish);
                vm.PropertyChanged += (_, _) => SyncProfileFromUi();
                bindingRows.Add(vm);
            }
        }
        finally { suppressProfileEvents = false; }

        SyncProfileFromUi();
    }

    private void SyncProfileFromUi()
    {
        if (suppressProfileEvents) return;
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

        var prevEnableAuxIr = drivingAggregator.Profile.EnableAuxPlaneTriggerIr;
        var updated = new ControllerMappingProfile
        {
            Version = 1,
            UiLanguage = UiLocalizer.ToCode(uiLang),
            SetupMode = mode,
            TwoControllerBrake = twoBrake,
            Transmission = transmission,
            SimpleAutoHoldToReverse = HoldToReverseBox?.IsChecked != false,
            InvertAuxShiftDirections = InvertAuxShiftBox.IsChecked == true,
            EnableAuxPlaneTriggerIr = prevEnableAuxIr,
            SwapLeftRightPaddles = SwapPaddlesBox.IsChecked == true,
            RightKnobSinglePulseFallback = RightKnobFallbackBox.IsChecked == true,
            LeftKnobSinglePulseFallback = LeftKnobFallbackBox.IsChecked == true,
            Bindings = bindingRows.Select(r => r.ToModel()).ToList()
        };

        lock (drivingLock) drivingAggregator.UpdateProfile(updated);
        var wheelRow = rows.FirstOrDefault(r => r.Role == "wheel");
        if (wheelRow is not null)
            lock (wheelRow.WheelGate) wheelRow.CarDecoder.UpdateConfig(updated.ToMechanismConfig());

        ValidateMappingWarnings(updated);
    }

    private void ValidateMappingWarnings(ControllerMappingProfile profile)
    {
        var warnings = new List<string>(profile.FindConflicts(IsEnglish));
        if (detectedVJoyButtons > 0)
        {
            var overLimit = profile.Bindings.Where(b => b.VJoyButton > detectedVJoyButtons).ToArray();
            if (overLimit.Length > 0)
            {
                warnings.Add(Tr(
                    $"当前 vJoy 设备仅开启 {detectedVJoyButtons} 个按钮，按钮 {detectedVJoyButtons + 1}..32 上的功能暂不会输出；点击右上角“打开 Configure vJoy”将 Number of Buttons 设为 32 后确定即可解锁全部按钮。",
                    $"Current vJoy device only has {detectedVJoyButtons} buttons enabled — buttons {detectedVJoyButtons + 1}..32 will not output yet. Click 'Configure vJoy' at the top-right and set Number of Buttons to 32."));
            }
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
            ValidateMappingWarnings(drivingAggregator.Profile);
            if (!info.Enabled)
                Log(Tr(
                    "提示：检测到 vJoy 驱动当前未启用，请在设备管理器启用 vJoy Device。",
                    "Note: vJoy driver is not currently enabled. Please install or enable vJoy Device in Device Manager."));
            else if (info.Buttons < 32)
                Log(Tr(
                    $"vJoy 已就绪（X/Y/Rz 三轴正常，当前按钮数 {info.Buttons}）。前 {info.Buttons} 号核心键位已可直接使用；建议点击右上角“打开 Configure vJoy”将按钮数改为 32。",
                    $"vJoy ready (X/Y/Rz axes OK, {info.Buttons} buttons active). Click 'Configure vJoy' at top-right and set Number of Buttons to 32 to unlock all 32 cabin controls."));
            else
                Log(Tr(
                    $"vJoy 已就绪（X/Y/Rz 三轴 + {info.Buttons} 个按钮全部可用）。",
                    $"vJoy ready (X/Y/Rz axes + all {info.Buttons} buttons available)."));
        }
        catch (Exception ex) { Log(Tr($"vJoy 检查：{ex.GetBaseException().Message}", $"vJoy check: {ex.GetBaseException().Message}")); }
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
                "真实自动挡 (g_trans=1，保留原模式：飞机摇杆右拨挂D、左拨挂N/R，左倾触发角已调灵至 ~5.3°)",
                "Real Automatic (g_trans=1: Plane Stick tilt right=Drive D, tilt left=Neutral N / Reverse R)"),
            Ets2TransmissionOption.Sequential => Tr(
                "序列式手动挡 (g_trans=2，保留原模式：飞机摇杆全程手拨1-12挡)",
                "Sequential Manual (g_trans=2: Plane Stick tilt right/left shifts gears 1–12)"),
            _ => Tr("简易自动挡", "Simple Automatic")
        };
        Log(Tr(
            $"已选择欧卡2变速箱模式：{modeName}。点击第2页“一键写入欧卡2配置”即可写入游戏存档。",
            $"Selected ETS2 Gearbox mode: {modeName}. Click '1-Click Apply ETS2 Config' on Tab 2 to write to your ETS2 profile."));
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
            drivingAggregator.Profile.Save(MappingProfilePath());
            Log(Tr($"键位与模式配置已保存至 {MappingProfilePath()}。", $"Mapping profile saved to {MappingProfilePath()}."));
        }
        catch (Exception ex) { Log(Tr($"保存配置失败：{ex.GetBaseException().Message}", $"Failed to save mapping: {ex.GetBaseException().Message}")); }
    }

    private void ResetDefaultMapping_Click(object sender, RoutedEventArgs e)
    {
        var def = ControllerMappingProfile.CreateDefaultEts2();
        def.UiLanguage = UiLocalizer.ToCode(uiLang);
        def.SetupMode = drivingAggregator.Profile.SetupMode;
        def.TwoControllerBrake = drivingAggregator.Profile.TwoControllerBrake;
        ApplyProfileToUi(def);
        Log(Tr("已恢复默认欧卡2键位映射（点击“保存键位配置”可持久化）。", "Restored default ETS2 32-button mapping (click 'Save Mapping' to persist)."));
    }

    private void ApplyToEts2_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Process.GetProcessesByName("eurotrucks2").Length > 0)
            {
                var answer = MessageBox.Show(
                    this,
                    Tr(
                        "检测到欧卡2 (eurotrucks2.exe) 当前正在运行！\n\n欧卡2在运行期间会把旧的按键设置保存在内存里，退出游戏或切换存档时会把磁盘上的 controls.sii 覆盖回去（导致拉手刹车轴等设置失效）。\n\n请先关闭欧卡2（或在游戏内退回到“选择个人资料/启动台”界面），然后再点击【确定】立即写入配置。",
                        "Euro Truck Simulator 2 (eurotrucks2.exe) is currently running!\n\nWhile running, ETS2 caches old bindings in memory and overwrites controls.sii on exit.\n\nPlease close ETS2 (or exit back to the Profile Launchpad screen) FIRST, then click [OK] to write the configuration."),
                    Tr("请先关闭欧卡2或退回存档选择页", "Close ETS2 Before Applying Config"),
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning);
                if (answer != MessageBoxResult.OK)
                {
                    Log(Tr("已取消写入：请先关闭欧卡2或退回个人资料选择界面，再点击“一键写入欧卡2配置”。", "Cancelled: please close ETS2 first, then click '1-Click Apply ETS2 Config'."));
                    return;
                }
            }
            SyncProfileFromUi();
            drivingAggregator.Profile.Save(MappingProfilePath());
            var results = Ets2ConfigInstaller.BackupAndApplyAll(drivingAggregator.Profile, enableSteeringCamera: true);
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
                    $"已自动备份并写入欧卡2存档 {Path.GetFileName(r.ProfileDirectory)}：绑定 {r.BoundButtonsCount} 个vJoy按钮，刹车轴={(r.BrakeAxisBound ? "joy.rz" : "未占用")}，变速箱={transLabel}，已开启转向视角跟随并剥离 Steam Input 干扰。备份：{Path.GetFileName(r.ControlsBackupPath)}",
                    $"Backed up & patched ETS2 profile {Path.GetFileName(r.ProfileDirectory)}: {r.BoundButtonsCount} vJoy buttons bound, brake={(r.BrakeAxisBound ? "joy.rz" : "unbound")}, gearbox={transLabel}, steering camera enabled & Steam Input isolated. Backup: {Path.GetFileName(r.ControlsBackupPath)}"));
            }
            if (Process.GetProcessesByName("eurotrucks2").Length > 0)
                Log(Tr(
                    "警告：欧卡2进程仍在运行！请勿直接退出游戏覆盖配置，建议在启动台重新进入存档，或退出欧卡2后再点一次“一键写入欧卡2配置”。",
                    "Warning: eurotrucks2.exe is still running! Reload your profile from the Launchpad or close ETS2 and click Apply once more."));
            else
                Log(Tr(
                    "配置写入已完成！现在直接启动欧卡2进入存档即可使用全部轴与拨杆功能。",
                    "ETS2 configuration applied! Launch Euro Truck Simulator 2 to drive with all axes & cabin controls."));
        }
        catch (Exception ex) { Log(Tr($"写入欧卡2配置失败：{ex.GetBaseException().Message}", $"Failed to apply ETS2 config: {ex.GetBaseException().Message}")); }
    }

    private async void PulseSelectedNow_Click(object sender, RoutedEventArgs e) =>
        await TriggerSelectedBindingPulseAsync(delaySeconds: 0);

    private async void PulseSelectedDelayed_Click(object sender, RoutedEventArgs e) =>
        await TriggerSelectedBindingPulseAsync(delaySeconds: 3);

    private async Task TriggerSelectedBindingPulseAsync(int delaySeconds)
    {
        try
        {
            if (MappingsGrid.SelectedItem is not BindingRowViewModel selected)
                throw new InvalidOperationException(Tr("请先在下方键位映射表中点击选中一行要测试或绑定的功能。", "Select a binding row in the table first."));
            if (selected.VJoyButton is < 1 or > 32)
                throw new InvalidOperationException(Tr("该行 vJoy 按钮号为 0（已禁用），请先设为 1–32。", "Selected row has vJoy Button = 0 (disabled). Set it to 1–32 first."));

            await EnsureOutputPumpRunningAsync(preserveArmedState: true);
            var btn = selected.VJoyButton;
            var name = selected.DisplayName;
            if (delaySeconds > 0)
            {
                Log(Tr(
                    $"【手动绑键助手】将在 {delaySeconds} 秒后触发 vJoy 按钮 B{btn}（{name}），请立即切到欧卡2点击目标按键槽位…",
                    $"[Bind Assist] Pulsing vJoy Button B{btn} ({name}) in {delaySeconds}s — switch to ETS2 and click the target keybind slot now…"));
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), closingToken.Token);
            }
            lock (drivingLock)
                drivingAggregator.TriggerBindAssistPulse(btn, MonotonicClock.NowUs, durationUs: 450_000);
            Log(Tr(
                $"已发送 vJoy 按钮 B{btn}（{name}）450ms 绑键脉冲信号。",
                $"Sent 450ms bind-assist pulse on vJoy Button B{btn} ({name})."));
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
            Log(Tr(result.Message + " — 现在可以切入欧卡2驾驶！", result.Message + " — Ready to drive in ETS2!"));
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
            Log(Tr(
                "vJoy 输出服务已重新连接（当前处于安全解除状态，请点击“启用驾驶输出”恢复）。",
                "vJoy OutputHost reconnected (currently Disarmed — click 'Arm Output' to resume driving)."));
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
        if (outputPumpTask is { IsCompleted: false } && outputClient is not null) return;
        var keepArmed = false;
        if (preserveArmedState)
            lock (drivingLock) keepArmed = drivingAggregator.Armed;
        await ShutdownDrivingOutputAsync();
        if (keepArmed)
        {
            var inputs = ReadCurrentInputs(consumePulses: false);
            lock (drivingLock) drivingAggregator.TryArm(inputs.Wheel, inputs.Pedal, inputs.Aux, inputs.Car, MonotonicClock.NowUs);
        }

        OutputClient? client = null;
        try
        {
            using var quickCts = new CancellationTokenSource(350);
            client = await OutputClient.ConnectAsync("LaboPc.Output", quickCts.Token);
            Log(Tr("已连接到正在运行的 LaboPc.OutputHost 服务。", "Connected to running LaboPc.OutputHost service."));
        }
        catch
        {
            var exe = FindOutputHostExecutable()
                ?? throw new FileNotFoundException(Tr("未找到 LaboPc.OutputHost.exe，请先运行 build.ps1 -Publish。", "LaboPc.OutputHost.exe not found. Run build.ps1 -Publish first."));
            var psi = new ProcessStartInfo(exe, "--vjoy")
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
                    $"OutputHost 启动后退出 (代码 {proc.ExitCode})，请检查 vJoy 是否被其他程序占用。",
                    $"OutputHost exited immediately (code {proc.ExitCode}). Check whether vJoy is locked by another application."));
            client = await OutputClient.ConnectAsync("LaboPc.Output", closingToken.Token);
            Log(Tr("已自动启动并连接 vJoy 输出守护进程 (100Hz 实时安全门控)。", "Started & connected to vJoy OutputHost watchdog (100Hz safety gate)."));
        }

        outputClient = client;
        outputPumpCts = CancellationTokenSource.CreateLinkedTokenSource(closingToken.Token);
        outputPumpTask = Task.Run(() => RunOutputPumpAsync(client, outputPumpCts.Token));
    }

    private async Task RunOutputPumpAsync(OutputClient client, CancellationToken ct)
    {
        try
        {
            // Always send an initial disarmed snapshot first so OutputSafetyGate clears needsDisarm cleanly.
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
                // A sensor callback can publish a newer sample while this reader waits for the lock.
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
        lock (drivingLock) { latestOutputState = OutputState.Neutral; latestGateStatus = "disarmed"; }
    }

    private void UpdateDrivingView()
    {
        var previewInputs = ReadCurrentInputs(consumePulses: false);
        string gateStatus;
        OutputState outState;
        bool isArmed;
        string readinessReason;

        lock (drivingLock)
        {
            isArmed = drivingAggregator.Armed;
            var check = drivingAggregator.CheckReadiness(previewInputs.Wheel, previewInputs.Pedal, previewInputs.Aux, previewInputs.Car, MonotonicClock.NowUs, requireNeutral: false, english: IsEnglish);
            readinessReason = check.Reason;
            gateStatus = outputPumpTask is { IsCompleted: false } ? latestGateStatus : "disarmed";
            outState = outputPumpTask is { IsCompleted: false } ? latestOutputState : OutputState.Neutral;
        }

        if (isArmed && gateStatus == "armed")
        {
            DrivingStatusText.Text = Tr(
                $"输出状态：正在向 vJoy 稳定输出 (Armed) · {readinessReason}（游戏内同时长按钥匙 R+ZR 1.2秒可免切屏重归中）",
                $"Output: ARMED -> vJoy · {readinessReason} (Hold Car Key R+ZR for 1.2s in-game to recenter without Alt-Tab)");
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
                $"输出状态：安全解除 (Disarmed) · 准备检查：{readinessReason}",
                $"Output: Disarmed · Readiness: {readinessReason}");
            DrivingStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x85, 0x5B, 0x14));
        }

        var activeBtns = new List<int>();
        for (var b = 1; b <= 32; b++)
            if ((outState.Buttons & (1u << (b - 1))) != 0) activeBtns.Add(b);
        var btnText = activeBtns.Count == 0 ? Tr("无", "None") : string.Join(",", activeBtns.Select(b => $"B{b}"));
        LiveOutputAxesText.Text = IsEnglish
            ? FormattableString.Invariant($"Axes  Steer X: {outState.Steering,+6:F3} | Throttle Y: {outState.Throttle,4:P0} | Brake Rz: {outState.Brake,4:P0} | Btns: {btnText}")
            : FormattableString.Invariant($"输出轴  转向X: {outState.Steering,+6:F3} | 油门Y: {outState.Throttle,4:P0} | 刹车Rz: {outState.Brake,4:P0} | 按钮: {btnText}");

        // Update Aux live summary right under WheelPreview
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
                    ? Tr($"【射击键扣下! 提升桥触发】({trigCnt}次)", $"[TRIGGER PULLED! Lift Axle] ({trigCnt}x)")
                    : Tr($"射击键就绪({trigCnt}次)", $"Trigger Ready ({trigCnt}x)"))
                : Tr("射击键红外待锁定", "Trigger IR Locking…");
            if (drivingAggregator.Profile.Transmission == Ets2TransmissionOption.SimpleAutomatic
                && drivingAggregator.Profile.TwoControllerBrake != TwoControllerBrakeMode.AuxPlaneAnalog)
            {
                AuxLiveSummaryText.Text = Tr(
                    $"飞机中控 (aux) 已激活 [简易自动挡·免摇杆挂挡]：{trigLabel} · 裸露钥匙按键与摇杆后视镜直接可用（无需校准姿态）",
                    $"Plane Console (aux) Active [Simple Auto · Zero Tilt Calib]: {trigLabel} · Exposed buttons & mirror look stick ready");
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

        // Update Car mechanisms monitor panel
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
        lock (wheelRow.WheelGate)
        {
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
            CarMechanismsText.Text = FormattableString.Invariant(
                $"IR Tracking : {lockEn}\nCar Key Btns: Top R (Horn)={rEn}   ZR (Recenter)={zrEn}   Face X/Y/A/B/+ Enabled\nA Side Lever: {sideEn}  {aMetricEn} {c.SideLeverContrast,4:F0}   Brake Edges {sideCnt}\nB Pull-Cord : {pullEn}  Travel {c.PullPosition,4:P0}   Ignition Pulses {pullCnt}\nC Left Stalk: {lpEn}  Travel {c.LeftPaddleTravel,4:P0}   Left Blinker {lpCnt}\nD RightStalk: {rpEn}  Travel {c.RightPaddleTravel,4:P0}   Right Blinker {rpCnt}\nE Left Knob : State {lCodeEn}   Wipers CW {lCw} / CCW {lCcw}\nF Right Knob: State {rCodeEn}   Lights CW {rCw} / CCW {rCcw}");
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
        var pullState = c.PullActive ? "【拉出点火触发】" : "松开复位        ";
        var aMetricLabel = cfLive is not null ? "贴片面积" : "贴片对比";
        CarMechanismsText.Text = FormattableString.Invariant(
            $"IR定位状态 : {lockBadge}\n钥匙实体键 : 顶部R键(电喇叭)={rText}   肩键ZR(回正)={zrText}   面板X/Y/A/B/+均已启用\nA 左侧拨杆 : {sideState}  {aMetricLabel} {c.SideLeverContrast,4:F0}   刹车切换 {sideCnt} 次\nB 右侧拉手 : {pullState}  拉绳行程 {c.PullPosition,4:P0}   点火/熄火 {pullCnt} 次\nC 左上拨杆 : {lpState}  位移 {c.LeftPaddleTravel,4:P0}   左转向累计 {lpCnt} 次\nD 右上拨杆 : {rpState}  位移 {c.RightPaddleTravel,4:P0}   右转向累计 {rpCnt} 次\nE 左上旋钮 : 档位 {lCode}   雨刷正转 {lCw} 步 / 反转 {lCcw} 步\nF 右上旋钮 : 档位 {rCode}   灯光正转 {rCw} 步 / 反转 {rCcw} 步");
    }
}
