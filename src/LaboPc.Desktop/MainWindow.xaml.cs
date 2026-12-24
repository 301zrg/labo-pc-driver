using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LaboPc.Core;
using LaboPc.JoyCon;
using LaboPc.Output;
using LaboPc.Recording;

namespace LaboPc.Desktop;

public partial class MainWindow : Window
{
    public sealed class SessionRow
    {
        public required string Role { get; init; }
        public required JoyConDevice Device { get; init; }
        public required JoyConSession Session { get; init; }
        public readonly object WheelGate = new();
        public readonly StationaryImuWindow WheelWindow = new();
        public readonly WheelAngleTracker WheelTracker = WheelAngleTracker.CreateForDriving();
        public readonly CarMechanismDecoder CarDecoder = new();
        private readonly (long TimeUs, double PhaseDegrees, float GyroXDps)[] wheelImuHistory = new (long, double, float)[128];
        private int wheelImuHistoryCount;
        private int wheelImuHistoryWriteIndex;
        public Vector3 LastWheelGravity;
        public long ReCenterChordSinceUs;

        public void RecordWheelImu(long timeUs, double phaseDegrees, float gyroXDps)
        {
            wheelImuHistory[wheelImuHistoryWriteIndex] = (timeUs, phaseDegrees, gyroXDps);
            wheelImuHistoryWriteIndex = (wheelImuHistoryWriteIndex + 1) & 127;
            if (wheelImuHistoryCount < 128) wheelImuHistoryCount++;
        }

        public (double? PhaseAtExposure, double MaxAbsGyroDps, double PhaseSpanDegrees) QueryFrameMotion(
            long firstFragmentUs, long completedUs)
        {
            var exposureTargetUs = firstFragmentUs > 20_000 ? firstFragmentUs - 20_000 : firstFragmentUs;
            var windowStartUs = firstFragmentUs > 35_000 ? firstFragmentUs - 35_000 : 0;
            double? bestPhase = null;
            var bestDt = long.MaxValue;
            var maxAbsGyro = 0.0;
            double? minDelta = null;
            double? maxDelta = null;

            for (var i = 0; i < wheelImuHistoryCount; i++)
            {
                var sample = wheelImuHistory[i];
                if (double.IsFinite(sample.PhaseDegrees))
                {
                    var dt = Math.Abs(sample.TimeUs - exposureTargetUs);
                    if (dt < bestDt && dt <= 200_000)
                    {
                        bestDt = dt;
                        bestPhase = sample.PhaseDegrees;
                    }
                }
                if (sample.TimeUs >= windowStartUs && sample.TimeUs <= completedUs + 10_000)
                {
                    maxAbsGyro = Math.Max(maxAbsGyro, Math.Abs(sample.GyroXDps));
                }
            }

            if (bestPhase is double anchorPhase)
            {
                for (var i = 0; i < wheelImuHistoryCount; i++)
                {
                    var sample = wheelImuHistory[i];
                    if (!double.IsFinite(sample.PhaseDegrees)) continue;
                    if (sample.TimeUs < windowStartUs || sample.TimeUs > completedUs + 10_000) continue;
                    var d = CarMechanismDecoder.ShortestSignedDegrees(sample.PhaseDegrees, anchorPhase);
                    minDelta = minDelta is null ? d : Math.Min(minDelta.Value, d);
                    maxDelta = maxDelta is null ? d : Math.Max(maxDelta.Value, d);
                }
            }

            var spanDeg = minDelta is not null && maxDelta is not null ? maxDelta.Value - minDelta.Value : 0.0;
            return (bestPhase, maxAbsGyro, spanDeg);
        }
        public bool PendingPullPulse;
        public bool PendingSideLeverEdge;
        public bool PendingLeftPaddlePulse;
        public bool PendingRightPaddlePulse;
        public KnobStep PendingLeftKnobStep;
        public KnobStep PendingRightKnobStep;
        public int PullCount, SideLeverCount, LeftPaddleCount, RightPaddleCount;
        public int LeftKnobCwCount, LeftKnobCcwCount, RightKnobCwCount, RightKnobCcwCount;

        public readonly object PedalGate = new();
        public readonly StationaryImuWindow PedalWindow = new();
        public PedalAngleTracker? PedalTracker;
        public Vector3? PendingReleased;
        public Vector3? PendingPressed;

        public readonly object AuxGate = new();
        public readonly StationaryImuWindow AuxWindow = new();
        public readonly Dictionary<string, Vector3> AuxPending = new(StringComparer.Ordinal);
        public AuxTiltTracker? AuxTracker;
        public readonly ShiftGesture AuxGesture = ShiftGesture.CreateForDriving();
        public readonly PlaneTriggerDecoder AuxTriggerDecoder = new();
        public ShiftDirection? PendingAuxShift;
        public bool PendingAuxTriggerPulse;
        public int AuxShiftsUp;
        public int AuxShiftsDown;
        public int AuxTriggerCount;
        public float LastAuxGyroMagnitude;
        public int AuxCalmFrames;
        public Vector3 AuxCalmGravitySum;
        public Vector3 AuxCalmGyroSum;
        public bool AuxAutoResumed;

        public SessionRecorder? Recorder;
        public InputReport? Latest;
        public IrFrame? Frame;
        public IrClusterFrame? ClusterFrame;
        public long LastInputUs;
        public long FirstFrameUs;
        public long DisplayedFrame;
        public string Side => UiLocalizer.TranslateSide(Device.Side.ToString(), CurrentUiIsEnglish);
        public string VisualIdentity
        {
            get
            {
                var cn = UiLocalizer.TranslateColor(Session.BodyColorName, CurrentUiIsEnglish);
                return $"{(cn is not null ? cn + " · " : "")}{KnownControllerStore.LedTextForRole(Role, CurrentUiIsEnglish)}";
            }
        }
        public string Mac => Session.Identity?.Mac ?? "—";
        public string Status => Session.LastError ?? (InputAgeNumber > 600
            ? (CurrentUiIsEnglish ? "Waiting / Stale" : "数据等待/过期")
            : (CurrentUiIsEnglish ? $"Connected ({Session.Calibration.Source})" : $"已连接，校准 {Session.Calibration.Source}"));
        private double InputAgeNumber => LastInputUs == 0 ? double.PositiveInfinity : (MonotonicClock.NowUs - LastInputUs) / 1000.0;
        public string InputAge => double.IsInfinity(InputAgeNumber) ? "—" : InputAgeNumber.ToString("F0", CultureInfo.InvariantCulture);
        public string IrFps => ClusterFrame is { } cf && FirstFrameUs > 0
            ? ((cf.Sequence - 1) / Math.Max(0.001, (cf.ReceivedUs - FirstFrameUs) / 1_000_000.0)).ToString("F1", CultureInfo.InvariantCulture)
            : Frame is null || FirstFrameUs == 0 ? "—"
            : ((Frame.Sequence - 1) / Math.Max(0.001, (Frame.CompletedUs - FirstFrameUs) / 1_000_000.0)).ToString("F1", CultureInfo.InvariantCulture);
        public string IrAge => ClusterFrame is { } cfa
            ? ((MonotonicClock.NowUs - cfa.ReceivedUs) / 1000.0).ToString("F0", CultureInfo.InvariantCulture)
            : Frame is null ? "—" : ((MonotonicClock.NowUs - Frame.FirstFragmentUs) / 1000.0).ToString("F0", CultureInfo.InvariantCulture);
        public long Dropped => Session.DroppedIrFrames;
        public string Recording => Recorder is null
            ? (CurrentUiIsEnglish ? "No" : "否")
            : Recorder.Error is null
                ? (CurrentUiIsEnglish ? "Yes" : "是")
                : (CurrentUiIsEnglish ? "Err" : "失败");
    }

    public static bool CurrentUiIsEnglish { get; private set; }

    private readonly ObservableCollection<SessionRow> rows = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly CancellationTokenSource closingToken = new();
    private readonly bool isSelfCheckMode;
    private KnownControllerStore knownControllers = new();
    private UiLang uiLang = UiLocalizer.DetectDefaultLanguage();
    private bool suppressLanguageEvents;
    private Task? connecting;
    private bool closing;
    private bool closeComplete;

    public bool IsEnglish => uiLang == UiLang.En;
    private string Tr(string zh, string en) => IsEnglish ? en : zh;

    private static string KnownDevicesPath() => Path.Combine(ProjectRoot(), "profiles", "device-roles.json");

    public MainWindow() : this(null, false) { }

    public MainWindow(UiLang? forcedLang, bool isSelfCheck = false)
    {
        isSelfCheckMode = isSelfCheck;
        InitializeComponent();
        knownControllers = KnownControllerStore.LoadOrDefault(KnownDevicesPath());
        SessionsGrid.ItemsSource = rows;
        InitializeDrivingPanel(forcedLang);
        timer.Tick += (_, _) => UpdateView();
        timer.Start();
        Loaded += (_, _) => { Scan(); RefreshVJoySummary(); };
        Closing += OnClosing;
        Log(Tr(
            "准备就绪。支持自动识别两只右手柄历史角色与外壳颜色（连接后 wheel=1号灯●○○○、pedal=2号灯○●○○、aux=3号灯○○●○；拿不准可点“闪灯震动识别”或直接点“一键连齐手柄”）。",
            "Ready. Automatically remembers controller roles & shell colors (wheel=LED1 ●○○○, pedal=LED2 ○●○○, aux=LED3 ○○●○; use 'Flash & Rumble' or 'Auto-Connect All')."));
        LoadPedalProfile();
        LoadAuxProfile();
    }

    public void SwitchLanguageForSelfCheck(UiLang lang)
    {
        uiLang = lang;
        CurrentUiIsEnglish = IsEnglish;
        suppressLanguageEvents = true;
        try { LanguagePicker.SelectedIndex = IsEnglish ? 1 : 0; }
        finally { suppressLanguageEvents = false; }
        ApplyUiLanguage();
    }

    private void LanguagePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressLanguageEvents || LanguagePicker is null) return;
        var next = LanguagePicker.SelectedIndex == 1 ? UiLang.En : UiLang.Zh;
        if (next == uiLang && CurrentUiIsEnglish == (next == UiLang.En)) return;
        uiLang = next;
        CurrentUiIsEnglish = IsEnglish;
        ApplyUiLanguage();
        if (!isSelfCheckMode && IsLoaded)
        {
            SyncProfileFromUi();
            SaveActiveProfileAndSettings();
            Log(Tr("界面已切换为简体中文（设置已记住）。", "UI language switched to English (preference saved)."));
        }
    }

    private SessionRow Selected => SessionsGrid.SelectedItem as SessionRow
        ?? throw new InvalidOperationException(Tr("请先在列表中选中一行已连接手柄。", "Please select a connected controller row in the table first."));
    private void Log(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => Log(message)); return; }
        if (closeComplete) return;
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
        if (LogBox.Text.Length > 24_000) LogBox.Text = LogBox.Text[^12_000..];
        LogBox.ScrollToEnd();
    }

    private void ResolutionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ExposureBox is null || GainBox is null || LedBox is null) return;
        var tag = (ResolutionPicker.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
        if (tag == "320-cluster")
        {
            ExposureBox.Text = "110"; GainBox.Text = "1"; LedBox.Text = "10";
        }
        else if (tag == "40-car")
        {
            ExposureBox.Text = "115"; GainBox.Text = "1"; LedBox.Text = "10";
        }
        else if (tag == "80-car")
        {
            ExposureBox.Text = "130"; GainBox.Text = "2"; LedBox.Text = "10";
        }
        else if (tag is "40" or "80" or "160")
        {
            ExposureBox.Text = "100"; GainBox.Text = "1"; LedBox.Text = "8";
        }
    }

    private void Scan_Click(object sender, RoutedEventArgs e) => Scan();

    private void RefreshDeviceLabels(JoyConDevice[] devices)
    {
        var rightTotal = devices.Count(d => d.Side == JoyConSide.Right);
        var hasKnownWheel = devices.Any(d => d.Side == JoyConSide.Right && knownControllers.Match(d)?.LastRole == "wheel");
        var hasKnownAux = devices.Any(d => d.Side == JoyConSide.Right && knownControllers.Match(d)?.LastRole == "aux");
        var rightOrdinal = 0;

        foreach (var d in devices)
        {
            var isRight = d.Side == JoyConSide.Right;
            if (isRight) rightOrdinal++;
            var connectedRow = rows.FirstOrDefault(r => r.Device.Path == d.Path);
            var match = knownControllers.Match(d);
            var numTag = isRight && rightTotal > 1 ? $"#{rightOrdinal} " : "";

            if (connectedRow is not null)
            {
                var cn = UiLocalizer.TranslateColor(connectedRow.Session.BodyColorName, IsEnglish);
                var colorPart = cn is not null ? $"{cn} · " : "";
                var tail = connectedRow.Mac.Length >= 4
                    ? (IsEnglish ? $"..{connectedRow.Mac[^4..]}" : $"尾号{connectedRow.Mac[^4..]}")
                    : d.EffectiveShortId;
                d.DisplayLabel = IsEnglish
                    ? $"{d.Name} {numTag}[Connected:{connectedRow.Role}] [{colorPart}{tail}]"
                    : $"{d.Name} {numTag}【已连:{connectedRow.Role}】 [{colorPart}{tail}]";
            }
            else if (match is not null)
            {
                var cn = UiLocalizer.TranslateColor(match.BodyColorName, IsEnglish);
                var colorPart = !string.IsNullOrEmpty(cn) ? $"{cn} · " : "";
                var tail = match.Mac.Length >= 4
                    ? (IsEnglish ? $"..{match.Mac[^4..]}" : $"尾号{match.Mac[^4..]}")
                    : d.EffectiveShortId;
                d.DisplayLabel = IsEnglish
                    ? $"{d.Name} {numTag}★Saved:{KnownControllerStore.RoleBadge(match.LastRole, true)} [{colorPart}{tail}]"
                    : $"{d.Name} {numTag}★记忆:{KnownControllerStore.RoleBadge(match.LastRole, false)} [{colorPart}{tail}]";
            }
            else if (isRight && rightTotal == 2 && (hasKnownWheel ^ hasKnownAux))
            {
                var inferred = hasKnownWheel
                    ? Tr("aux 飞机摇杆", "aux Plane Console")
                    : Tr("wheel 汽车方向盘", "wheel Car Wheel");
                d.DisplayLabel = IsEnglish
                    ? $"{d.Name} {numTag}☆Inferred:{inferred} [{d.EffectiveShortId}]"
                    : $"{d.Name} {numTag}☆推断:{inferred} [{d.EffectiveShortId}]";
            }
            else if (d.Side == JoyConSide.Left)
            {
                d.DisplayLabel = IsEnglish
                    ? $"{d.Name} ☆pedal Foot Pedal [{d.EffectiveShortId}]"
                    : $"{d.Name} ☆pedal脚踏板 [{d.EffectiveShortId}]";
            }
            else
            {
                d.DisplayLabel = $"{d.Name} {numTag}[{d.EffectiveShortId}]";
            }
        }
    }

    private string? SuggestRoleForDevice(JoyConDevice d, IReadOnlyCollection<JoyConDevice> allDevices)
    {
        if (d.Side == JoyConSide.Left) return "pedal";
        var match = knownControllers.Match(d);
        if (match is not null) return match.LastRole;
        var rights = allDevices.Where(x => x.Side == JoyConSide.Right).ToArray();
        if (rights.Length == 2)
        {
            var other = rights.FirstOrDefault(x => x.Path != d.Path);
            var otherRole = other is null ? null : knownControllers.Match(other)?.LastRole;
            if (otherRole == "wheel") return "aux";
            if (otherRole == "aux") return "wheel";
        }
        return rows.All(r => r.Role != "wheel") ? "wheel" : "aux";
    }

    private void SelectRoleInPicker(string role)
    {
        foreach (ComboBoxItem item in RolePicker.Items)
        {
            if (item.Content?.ToString() == role)
            {
                RolePicker.SelectedItem = item;
                break;
            }
        }
        if (IrEnabled is not null)
            IrEnabled.IsChecked = role == "wheel";
    }

    private void DevicePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DevicePicker.SelectedItem is not JoyConDevice dev) return;
        var all = (DevicePicker.ItemsSource as IEnumerable<JoyConDevice>)?.ToArray() ?? [dev];
        var suggested = SuggestRoleForDevice(dev, all);
        if (suggested is not null && rows.All(r => r.Role != suggested))
            SelectRoleInPicker(suggested);
    }

    private JoyConDevice[] Scan()
    {
        try
        {
            var prevPath = (DevicePicker.SelectedItem as JoyConDevice)?.Path;
            var devices = HidTransport.Enumerate();
            RefreshDeviceLabels(devices);
            DevicePicker.ItemsSource = devices;
            var pick = devices.FirstOrDefault(d => rows.All(r => r.Device.Path != d.Path))
                ?? devices.FirstOrDefault(d => d.Path == prevPath)
                ?? devices.FirstOrDefault();
            DevicePicker.SelectedItem = pick;
            Log(devices.Length == 0
                ? Tr(
                    "未发现已连接手柄：Windows 蓝牙配对后，按手柄任意键唤醒并点击扫描手柄。",
                    "No paired Joy-Cons found: pair via Windows Bluetooth, press any button to wake, then click Scan.")
                : Tr(
                    $"发现 {devices.Length} 只初代 Joy-Con（已按历史角色/MAC尾号标注，拿不准两只右手柄可点“闪灯震动识别”或直接点“一键连齐手柄”）。",
                    $"Found {devices.Length} Joy-Con(s) (labeled with saved roles & MAC tail; click 'Flash & Rumble' to tell two Right Joy-Cons apart or 'Auto-Connect All')."));
            return devices;
        }
        catch (Exception e)
        {
            Log(Tr($"扫描失败：{e.GetBaseException().Message}", $"Scan failed: {e.GetBaseException().Message}"));
            return [];
        }
    }

    private async void IdentifyDevice_Click(object sender, RoutedEventArgs e)
    {
        IdentifyButton.IsEnabled = false;
        try
        {
            var dev = DevicePicker.SelectedItem as JoyConDevice
                ?? throw new InvalidOperationException(Tr("请先扫描并在下拉框选中要识别的手柄。", "Scan and select a Joy-Con in the dropdown first."));
            var existing = rows.FirstOrDefault(r => r.Device.Path == dev.Path);
            if (existing is not null)
            {
                await existing.Session.FlashAndRumbleIdentifyAsync(closingToken.Token);
                Log(Tr(
                    $"已向【{existing.Role}】({existing.VisualIdentity}，MAC {existing.Mac}) 发送闪灯+轻震信号！",
                    $"Sent Flash & Rumble pulse to [{existing.Role}] ({existing.VisualIdentity}, MAC {existing.Mac})!"));
            }
            else
            {
                var all = (DevicePicker.ItemsSource as IEnumerable<JoyConDevice>)?.ToArray() ?? [dev];
                var roleHint = SuggestRoleForDevice(dev, all) ?? "wheel";
                var mask = KnownControllerStore.LedMaskForRole(roleHint);
                await Task.Run(() => HidTransport.PulseIdentifyAsync(dev, mask, closingToken.Token), closingToken.Token);
                Log(Tr(
                    $"已向选中手柄【{dev}】发送闪灯+轻震识别信号，请看手里或纸板槽里哪只手柄刚震动闪灯！",
                    $"Sent Flash & Rumble identify signal to [{dev}] — check which Joy-Con just buzzed and flashed!"));
            }
        }
        catch (Exception ex) { Log(Tr($"识别手柄失败：{ex.GetBaseException().Message}", $"Identify failed: {ex.GetBaseException().Message}")); }
        finally { IdentifyButton.IsEnabled = true; }
    }

    private async void AutoConnectRemembered_Click(object sender, RoutedEventArgs e)
    {
        if (connecting is { IsCompleted: false }) return;
        connecting = AutoConnectRememberedCoreAsync();
        await connecting;
    }

    private async Task AutoConnectRememberedCoreAsync()
    {
        AutoConnectButton.IsEnabled = false;
        try
        {
            var devices = Scan();
            if (devices.Length == 0) return;

            var wantRoles = drivingAggregator.Profile.SetupMode == ControllerSetupMode.ThreeController
                ? new[] { "wheel", "pedal", "aux" }
                : new[] { "wheel", "pedal" };

            foreach (var targetRole in wantRoles)
            {
                if (rows.Any(r => r.Role == targetRole)) continue;
                var unconnected = devices.Where(d => rows.All(r => r.Device.Path != d.Path)).ToArray();
                JoyConDevice? candidate = null;
                if (targetRole == "pedal")
                {
                    candidate = unconnected.FirstOrDefault(d => d.Side == JoyConSide.Left && knownControllers.Match(d)?.LastRole == "pedal")
                        ?? unconnected.FirstOrDefault(d => d.Side == JoyConSide.Left);
                }
                else
                {
                    candidate = unconnected.FirstOrDefault(d => d.Side == JoyConSide.Right && knownControllers.Match(d)?.LastRole == targetRole)
                        ?? unconnected.FirstOrDefault(d => d.Side == JoyConSide.Right && SuggestRoleForDevice(d, devices) == targetRole)
                        ?? unconnected.FirstOrDefault(d => d.Side == JoyConSide.Right);
                }

                if (candidate is null)
                {
                    Log(Tr(
                        $"一键连接提示：未找到可用的 {targetRole} 手柄，请按该手柄任意键唤醒后再点一次。",
                        $"Auto-Connect: no available Joy-Con found for '{targetRole}'. Press any button on it to wake and try again."));
                    continue;
                }

                SelectRoleInPicker(targetRole);
                DevicePicker.SelectedItem = candidate;
                await ConnectDeviceAsync(candidate, targetRole);
            }

            RefreshDeviceLabels(devices);
            DevicePicker.Items.Refresh();
        }
        finally { AutoConnectButton.IsEnabled = true; }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (connecting is { IsCompleted: false }) return;
        var device = DevicePicker.SelectedItem as JoyConDevice;
        var role = (RolePicker.SelectedItem as ComboBoxItem)?.Content?.ToString();
        if (device is null || string.IsNullOrEmpty(role))
        {
            Log(Tr("请先扫描并选择手柄与角色。", "Please scan and select a controller and role first."));
            return;
        }
        connecting = ConnectDeviceAsync(device, role);
        await connecting;
    }

    private IrSettings BuildSelectedIrSettings()
    {
        var tag = ((ComboBoxItem)ResolutionPicker.SelectedItem).Tag?.ToString() ?? "320-cluster";
        var exposure = int.Parse(ExposureBox.Text, CultureInfo.InvariantCulture);
        var gain = int.Parse(GainBox.Text, CultureInfo.InvariantCulture);
        var led = int.Parse(LedBox.Text, CultureInfo.InvariantCulture);
        return tag switch
        {
            "320-cluster" => IrSettings.CarClustering320x240(exposure, gain, led),
            "40-car" => IrSettings.CarDriving40x30(exposure, gain, led),
            "80-car" => IrSettings.CarDetail80x60(exposure, gain, led),
            _ => new IrSettings(int.Parse(tag, CultureInfo.InvariantCulture),
                int.Parse(tag, CultureInfo.InvariantCulture) * 3 / 4, exposure, gain, led)
        };
    }

    private async Task ConnectDeviceAsync(JoyConDevice device, string role)
    {
        JoyConSession? session = null;
        ConnectButton.IsEnabled = false;
        try
        {
            if (rows.Any(r => r.Device.Path == device.Path))
                throw new InvalidOperationException(Tr("该手柄已经连接。", "This Joy-Con is already connected."));
            if (rows.Any(r => r.Role == role))
                throw new InvalidOperationException(Tr($"角色 {role} 已被使用。", $"Role '{role}' is already assigned."));
            if ((role is "wheel" or "aux") && device.Side != JoyConSide.Right)
                throw new InvalidOperationException(Tr("汽车/飞机原装钥匙必须使用右 Joy-Con (R)。", "Car Wheel and Plane slots require a Right Joy-Con (R)."));
            if (role == "pedal" && device.Side != JoyConSide.Left)
                throw new InvalidOperationException(Tr("原装踏板必须使用左 Joy-Con (L)。", "The Foot Pedal slot requires a Left Joy-Con (L)."));
            IrSettings? settings = role switch
            {
                "wheel" or "probe" when IrEnabled.IsChecked == true && device.Side == JoyConSide.Right => BuildSelectedIrSettings(),
                "aux" when drivingAggregator.Profile.EnableAuxPlaneTriggerIr && device.Side == JoyConSide.Right => IrSettings.PlaneClustering320x240(),
                _ => null
            };
            settings?.Validate();
            Log(Tr($"正在连接 {device.Name}，分配角色 {role}…", $"Connecting {device.Name} as '{role}'…"));
            session = await Task.Run(() => new JoyConSession(device), closingToken.Token);
            var row = new SessionRow { Role = role, Device = device, Session = session };
            row.CarDecoder.UpdateConfig(drivingAggregator.Profile.ToMechanismConfig());
            if (role == "pedal" && savedPedalCalibration is not null) row.PedalTracker = PedalAngleTracker.CreateForDriving(savedPedalCalibration);
            if (role == "aux" && savedAuxCalibration is not null) row.AuxTracker = AuxTiltTracker.CreateForDriving(savedAuxCalibration);
            session.Input += (input, time) =>
            {
                Volatile.Write(ref row.Latest, input); Interlocked.Exchange(ref row.LastInputUs, time);
                if (role == "pedal" && input.Imu.Length > 0 && row.Session.Ready)
                    lock (row.PedalGate)
                    {
                        var motion = row.Session.Calibration.Apply(input.Imu[^1]);
                        row.PedalWindow.Add(motion.AccelerationG, motion.GyroDps, time, input.Timer);
                        if (row.PedalTracker is { } tracker)
                        {
                            var gravity = row.Session.Calibration.SelectPedalGravity(input.Imu, motion.AccelerationG, tracker.Calibration);
                            tracker.Update(gravity, motion.GyroDps, time, input.Timer);
                        }
                    }
                if (role == "aux" && input.Imu.Length > 0 && row.Session.Ready)
                    lock (row.AuxGate)
                    {
                        var motion = row.Session.Calibration.Apply(input.Imu[^1]);
                        row.LastAuxGyroMagnitude = motion.GyroDps.Length();
                        row.AuxWindow.Add(motion.AccelerationG, motion.GyroDps, time, input.Timer);
                        if (!row.AuxAutoResumed && row.AuxTracker is { } autoTrk)
                        {
                            StationaryReference? calmRef = null;
                            if (row.AuxWindow.TryAverage(time, out var winRef, out _))
                            {
                                calmRef = winRef;
                            }
                            else if (row.LastAuxGyroMagnitude <= 10f && AuxTiltCalibration.GravityValid(motion.AccelerationG))
                            {
                                row.AuxCalmGravitySum += motion.AccelerationG;
                                row.AuxCalmGyroSum += motion.GyroDps;
                                if (++row.AuxCalmFrames >= 10)
                                {
                                    calmRef = new StationaryReference(
                                        row.AuxCalmGravitySum / row.AuxCalmFrames,
                                        row.AuxCalmGyroSum / row.AuxCalmFrames,
                                        time,
                                        input.Timer);
                                }
                            }
                            else
                            {
                                row.AuxCalmFrames = 0;
                                row.AuxCalmGravitySum = Vector3.Zero;
                                row.AuxCalmGyroSum = Vector3.Zero;
                            }

                            if (calmRef is { } autoRef)
                            {
                                try
                                {
                                    var invert = drivingAggregator.Profile.InvertAuxShiftDirections;
                                    var autoRes = autoTrk.ResumeForDriving(autoRef, invert);
                                    if (autoRes.Valid)
                                    {
                                        row.AuxAutoResumed = true;
                                        row.AuxGesture.Reset();
                                        Log(Tr(
                                            "飞机摇杆 (aux) 已检测到自然静止（含纸板前倾自适应）并自动完成换挡零位恢复！",
                                            "Plane Stick (aux) detected natural rest (with sag compensation) and auto-resumed shifter neutral!"));
                                    }
                                }
                                catch { row.AuxAutoResumed = true; }
                            }
                        }
                        var tracking = row.AuxTracker?.Update(motion.AccelerationG, motion.GyroDps, time, input.Timer);
                        if (tracking is { } value)
                        {
                            var shift = row.AuxGesture.Update(value.Position.Shift, value.SourceUs, value.Valid);
                            if (shift == ShiftDirection.Up) { row.AuxShiftsUp++; row.PendingAuxShift = ShiftDirection.Up; }
                            if (shift == ShiftDirection.Down) { row.AuxShiftsDown++; row.PendingAuxShift = ShiftDirection.Down; }
                        }
                    }
                if (role == "wheel" && input.Imu.Length > 0)
                    lock (row.WheelGate)
                    {
                        var imu = row.Session.Calibration.Apply(input.Imu[^1]);
                        row.LastWheelGravity = imu.AccelerationG;
                        row.WheelWindow.Add(imu.AccelerationG, imu.GyroDps, time, input.Timer);
                        var trackedWheel = row.WheelTracker.Update(imu.AccelerationG, time, imu.GyroDps.X, input.Timer);
                        var histPhase = trackedWheel.Valid
                            ? trackedWheel.PhaseDegrees
                            : CarMechanismDecoder.TryComputeGravityPhaseDegrees(imu.AccelerationG, out var gp) ? gp : double.NaN;
                        row.RecordWheelImu(time, histPhase, imu.GyroDps.X);
                        const uint chord = DrivingControllerAggregator.RightButtonR | DrivingControllerAggregator.RightButtonZR;
                        if ((input.Buttons & chord) == chord && Math.Abs(imu.GyroDps.X) <= 15)
                        {
                            if (row.ReCenterChordSinceUs == 0) row.ReCenterChordSinceUs = time;
                            else if (time - row.ReCenterChordSinceUs >= 1_200_000)
                            {
                                var recentered = row.WheelTracker.CenterAt(imu.AccelerationG, time, imu.GyroDps.X, input.Timer);
                                if (recentered.Valid)
                                {
                                    row.CarDecoder.CalibrateNeutral();
                                    row.ReCenterChordSinceUs = time + 5_000_000;
                                    Log(Tr(
                                        "已通过手柄组合键 (长按 R+ZR) 完成游戏内免切屏方向盘重归中与机关零位校准！",
                                        "In-game chord (hold R+ZR) recentered the wheel and calibrated Car mechanism neutral!"));
                                }
                            }
                        }
                        else if ((input.Buttons & chord) != chord)
                        {
                            row.ReCenterChordSinceUs = 0;
                        }
                    }
            };
            session.Infrared += frame =>
            {
                if (Interlocked.Read(ref row.FirstFrameUs) == 0) Interlocked.Exchange(ref row.FirstFrameUs, frame.CompletedUs);
                Volatile.Write(ref row.Frame, frame);
                if (role == "wheel")
                {
                    lock (row.WheelGate)
                    {
                        var (exposurePhase, maxAbsGyroDps, phaseSpanDeg) = row.QueryFrameMotion(frame.FirstFragmentUs, frame.CompletedUs);
                        double? phaseDeg = exposurePhase
                            ?? (row.WheelTracker.Current.Valid
                                ? row.WheelTracker.Current.PhaseDegrees
                                : CarMechanismDecoder.TryComputeGravityPhaseDegrees(row.LastWheelGravity, out var rawPhase) ? rawPhase : null);
                        var state = row.CarDecoder.Update(
                            frame.Pixels, frame.Width, frame.Height,
                            phaseDeg, frame.CompletedUs,
                            maxAbsGyroDps, phaseSpanDeg);
                        RecordDecodedCarEvents(row, state);
                    }
                }
            };
            session.ClusterInfrared += clusterFrame =>
            {
                if (Interlocked.Read(ref row.FirstFrameUs) == 0) Interlocked.Exchange(ref row.FirstFrameUs, clusterFrame.ReceivedUs);
                Volatile.Write(ref row.ClusterFrame, clusterFrame);
                if (role == "wheel")
                {
                    var blobs = new IrBlob[clusterFrame.Clusters.Length];
                    for (var i = 0; i < clusterFrame.Clusters.Length; i++)
                        blobs[i] = clusterFrame.Clusters[i].ToIrBlob(i, 320, 240);
                    lock (row.WheelGate)
                    {
                        var (exposurePhase, maxAbsGyroDps, phaseSpanDeg) = row.QueryFrameMotion(clusterFrame.ReceivedUs, clusterFrame.ReceivedUs);
                        double? phaseDeg = exposurePhase
                            ?? (row.WheelTracker.Current.Valid
                                ? row.WheelTracker.Current.PhaseDegrees
                                : CarMechanismDecoder.TryComputeGravityPhaseDegrees(row.LastWheelGravity, out var rawPhase) ? rawPhase : null);
                        var state = row.CarDecoder.UpdateFromClusters(
                            blobs, 320, 240,
                            phaseDeg, clusterFrame.ReceivedUs,
                            maxAbsGyroDps, phaseSpanDeg);
                        RecordDecodedCarEvents(row, state);
                    }
                }
                else if (role == "aux")
                {
                    var blobs = new IrBlob[clusterFrame.Clusters.Length];
                    for (var i = 0; i < clusterFrame.Clusters.Length; i++)
                        blobs[i] = clusterFrame.Clusters[i].ToIrBlob(i, 320, 240);
                    lock (row.AuxGate)
                    {
                        var trigState = row.AuxTriggerDecoder.UpdateFromClusters(
                            blobs,
                            clusterFrame.ReceivedUs,
                            isMovingFast: row.LastAuxGyroMagnitude > 65f);
                        if (trigState.TriggerPulse)
                        {
                            row.PendingAuxTriggerPulse = true;
                            row.AuxTriggerCount++;
                        }
                    }
                }
            };
            session.Fault += error => Log(Tr($"{role} 故障：{error}", $"{role} fault: {error}"));
            if (role == "wheel")
                lock (row.WheelGate) row.WheelTracker.SetTotalRangeDegrees(drivingAggregator.Profile.SteeringRangeDegrees);
            var ledMask = KnownControllerStore.LedMaskForRole(role);
            await session.InitializeAsync(settings, closingToken.Token, ledMask);
            knownControllers.Remember(device, session.Identity?.Mac, role, session.BodyColorName, session.BodyColorHex);
            knownControllers.Save(KnownDevicesPath());
            rows.Add(row); SessionsGrid.SelectedItem = row;
            if (DevicePicker.ItemsSource is JoyConDevice[] curDevs)
            {
                RefreshDeviceLabels(curDevs);
                DevicePicker.Items.Refresh();
            }
            AdvanceRoleSuggestion(role);
            var irDesc = settings is null
                ? Tr("纯IMU低延迟模式", "Low-latency IMU-only mode")
                : settings.Mode == IrCaptureMode.Clustering
                    ? Tr(
                        $"320×240 片上硬件聚类模式 (曝光{settings.ExposureUs}μs/增益{settings.Gain}/LED{settings.LedIntensity}/门槛{settings.MinClusterIntensity})",
                        $"320×240 On-Chip IR Clustering (Exp {settings.ExposureUs}μs / Gain {settings.Gain} / LED {settings.LedIntensity} / MinInt {settings.MinClusterIntensity})")
                    : Tr(
                        $"{settings.Width}×{settings.Height} 灰度图IR模式 (曝光{settings.ExposureUs}μs/增益{settings.Gain}/LED{settings.LedIntensity})",
                        $"{settings.Width}×{settings.Height} Grayscale IR Mode (Exp {settings.ExposureUs}μs / Gain {settings.Gain} / LED {settings.LedIntensity})");
            Log(Tr(
                $"{role} 已连接 ({row.VisualIdentity}，MAC {session.Identity?.Mac}，固件 {session.Identity?.Firmware})；{irDesc}。",
                $"{role} connected ({row.VisualIdentity}, MAC {session.Identity?.Mac}, FW {session.Identity?.Firmware}); {irDesc}."));
            session = null;
        }
        catch (Exception e) { if (!closing) Log(Tr($"连接失败：{e.GetBaseException().Message}", $"Connection failed: {e.GetBaseException().Message}")); }
        finally
        {
            if (session is not null) await session.DisposeAsync();
            ConnectButton.IsEnabled = true;
        }
    }

    private static void RecordDecodedCarEvents(SessionRow row, CarMechanismFrameState state)
    {
        if (state.PullPulse) { row.PendingPullPulse = true; row.PullCount++; }
        if (state.SideLeverChanged)
        {
            row.PendingSideLeverEdge = true;
            // Count pull-downs only (one down + one up used to show "2"); a double count now means real flicker.
            if (state.SideLeverActive) row.SideLeverCount++;
        }
        if (state.LeftPaddlePulse) { row.PendingLeftPaddlePulse = true; row.LeftPaddleCount++; }
        if (state.RightPaddlePulse) { row.PendingRightPaddlePulse = true; row.RightPaddleCount++; }
        if (state.LeftKnobStep != KnobStep.None)
        {
            row.PendingLeftKnobStep = state.LeftKnobStep;
            if (state.LeftKnobStep == KnobStep.Clockwise) row.LeftKnobCwCount++; else row.LeftKnobCcwCount++;
        }
        if (state.RightKnobStep != KnobStep.None)
        {
            row.PendingRightKnobStep = state.RightKnobStep;
            if (state.RightKnobStep == KnobStep.Clockwise) row.RightKnobCwCount++; else row.RightKnobCcwCount++;
        }
    }

    private void AdvanceRoleSuggestion(string connectedRole)
    {
        var nextRole = connectedRole switch
        {
            "wheel" when rows.All(r => r.Role != "pedal") => "pedal",
            "pedal" when drivingAggregator.Profile.SetupMode == ControllerSetupMode.ThreeController && rows.All(r => r.Role != "aux") => "aux",
            "aux" when rows.All(r => r.Role != "wheel") => "wheel",
            _ => null
        };
        if (nextRole is not null) SelectRoleInPicker(nextRole);
        if (DevicePicker.ItemsSource is JoyConDevice[] curDevs)
        {
            var nextDev = curDevs.FirstOrDefault(d => rows.All(r => r.Device.Path != d.Path)
                    && (nextRole is null || SuggestRoleForDevice(d, curDevs) == nextRole))
                ?? curDevs.FirstOrDefault(d => rows.All(r => r.Device.Path != d.Path));
            if (nextDev is not null) DevicePicker.SelectedItem = nextDev;
        }
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        try { var row = Selected; await DisconnectAsync(row); rows.Remove(row); IrImage.Source = null; }
        catch (Exception ex) { Log(ex.GetBaseException().Message); }
    }

    private async Task DisconnectAsync(SessionRow row)
    {
        await row.Session.DisposeAsync();
        if (row.Recorder is not null) { await row.Recorder.DisposeAsync(); row.Recorder = null; }
        Log(Tr($"{row.Role} 已断开。", $"{row.Role} disconnected."));
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = Selected;
            if (!row.Session.Ready) throw new InvalidOperationException(Tr("手柄未就绪。", "Controller session is not ready."));
            if (row.Recorder is not null) throw new InvalidOperationException(Tr("已在记录。", "Already recording."));
            row.Recorder = new SessionRecorder(Path.Combine(ProjectRoot(), "recordings"), row.Role, row.Session);
            RecordingPath.Text = row.Recorder.DirectoryPath;
            row.Recorder.Label("capture-start");
            Log(Tr($"开始记录 {row.Role}：{row.Recorder.DirectoryPath}", $"Recording {row.Role}: {row.Recorder.DirectoryPath}"));
        }
        catch (Exception ex) { Log(ex.GetBaseException().Message); }
    }

    private async void StopRecord_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = Selected;
            var recorder = row.Recorder ?? throw new InvalidOperationException(Tr("当前手柄没有正在进行的记录。", "Selected controller is not currently recording."));
            row.Recorder = null;
            recorder.Label("capture-stop"); await recorder.DisposeAsync();
            Log(Tr($"记录已保存：{recorder.DirectoryPath}", $"Recording saved: {recorder.DirectoryPath}"));
        }
        catch (Exception ex) { Log(ex.GetBaseException().Message); }
    }

    private void Label_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var active = rows.Where(r => r.Recorder is not null).ToArray();
            if (active.Length == 0) throw new InvalidOperationException(Tr("请先开始记录。", "Start recording first."));
            var labelTimeUs = MonotonicClock.NowUs;
            foreach (var row in active) row.Recorder!.LabelAt(LabelPicker.Text, labelTimeUs);
            Log(Tr($"已标记 {LabelPicker.Text}，记录设备数 {active.Length}", $"Labeled '{LabelPicker.Text}' across {active.Length} recording session(s)."));
        }
        catch (Exception ex) { Log(ex.GetBaseException().Message); }
    }

    private void CenterWheel_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = rows.FirstOrDefault(r => r.Role == "wheel")
                ?? throw new InvalidOperationException(Tr("请先连接 wheel 角色的右手柄。", "Connect a Right Joy-Con as 'wheel' first."));
            var input = Volatile.Read(ref row.Latest);
            var sourceUs = Interlocked.Read(ref row.LastInputUs);
            if (input?.Imu.Length is not > 0 || MonotonicClock.NowUs - sourceUs > 600_000)
                throw new InvalidOperationException(Tr("当前没有新鲜的 wheel IMU 数据，请按手柄键唤醒或重连。", "No fresh wheel IMU packet — press a button on the wheel Joy-Con to wake it or reconnect."));
            WheelTracking result;
            lock (row.WheelGate)
            {
                if (row.WheelWindow.TryAverage(MonotonicClock.NowUs, out var stationaryRef, out _))
                {
                    result = row.WheelTracker.CenterAt(stationaryRef.Gravity, stationaryRef.SourceUs,
                        stationaryRef.Gyro.X, stationaryRef.DeviceTimer);
                }
                else
                {
                    var imu = row.Session.Calibration.Apply(input.Imu[^1]);
                    result = row.WheelTracker.CenterAt(imu.AccelerationG, sourceUs, imu.GyroDps.X, input.Timer);
                }
            }
            if (!result.Valid) throw new InvalidOperationException(Tr("无法归中：请将方向盘扶正静止半秒后再点归中。", "Cannot center: hold the steering wheel steady for 0.5s and click Center Wheel again."));
            row.Recorder?.Label("wheel-preview-centered");
            var deg = drivingAggregator.Profile.SteeringRangeDegrees;
            Log(Tr(
                $"方向盘已归中（当前软件总转向范围 {deg:F0}°，支持正反双面插入与多圈追踪）。",
                $"Steering wheel centered ({deg:F0}° multi-turn fusion active, reversible key orientation supported)."));
        }
        catch (Exception ex) { Log(ex.GetBaseException().Message); }
    }

    private void VJoy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var info = VJoyDevice.Inspect();
            RefreshVJoySummary();
            Log("[vJoy] " + JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log(Tr($"vJoy 诊断：{ex.GetBaseException().Message}", $"vJoy check: {ex.GetBaseException().Message}")); }

        try
        {
            var vigem = ViGEmXboxDevice.Inspect();
            detectedViGEmAvailable = vigem.Available;
            Log(vigem.Available
                ? Tr("[ViGEmBus] 虚拟 Xbox 360 驱动已安装并就绪（地平线6/通用街机免绑键模式可用）。", "[ViGEmBus] Virtual Xbox 360 driver is installed and ready (Forza Horizon 6 Plug & Play ready).")
                : Tr($"[ViGEmBus] 未检测到驱动：{vigem.Message}（如需使用 Xbox 360 免绑键模式，请安装官方 ViGEmBus 驱动；使用 vJoy 玩欧卡2/美卡无需安装）。",
                     $"[ViGEmBus] Not available: {vigem.Message} (Install official ViGEmBus driver for Xbox 360 mode; optional if you only use vJoy)."));
            ValidateMappingWarnings(drivingAggregator.Profile);
        }
        catch (Exception ex) { Log(Tr($"ViGEmBus 诊断：{ex.GetBaseException().Message}", $"ViGEmBus check: {ex.GetBaseException().Message}")); }
    }

    private void UpdateView()
    {
        if (closing) return;
        SessionsGrid.Items.Refresh();
        UpdateDrivingView();
        var wheelRow = rows.FirstOrDefault(r => r.Role == "wheel");
        if (wheelRow is not null)
        {
            WheelTracking wheel;
            double totalDeg;
            lock (wheelRow.WheelGate)
            {
                wheel = wheelRow.WheelTracker.CheckFresh(MonotonicClock.NowUs);
                totalDeg = wheelRow.WheelTracker.TotalRangeDegrees;
            }
            WheelPreview.Text = wheel.Valid
                ? (IsEnglish
                    ? FormattableString.Invariant($"Wheel Ready: Angle {wheel.RelativeDegrees,+6:F1}°  Axis X {wheel.Steering,+6:F3} ({totalDeg:F0}° Multi-Turn)")
                    : FormattableString.Invariant($"方向盘就绪：相对角度 {wheel.RelativeDegrees,+6:F1}°  转向轴X {wheel.Steering,+6:F3} ({totalDeg:F0}°跨圈融合)"))
                : Tr($"方向盘待归中：{wheel.Reason}", $"Wheel awaiting center: {wheel.Reason}");
        }
        else
        {
            WheelPreview.Text = Tr(
                "方向盘未连接：请扫描并连接右 Joy-Con 为 wheel 角色",
                "Wheel disconnected: scan and connect a Right Joy-Con as 'wheel'");
        }

        if (SessionsGrid.SelectedItem is not SessionRow row)
        {
            PedalControls.Visibility = Visibility.Collapsed;
            AuxControls.Visibility = Visibility.Collapsed;
            return;
        }
        UpdatePedalView(row);
        UpdateAuxView(row);
        var report = Volatile.Read(ref row.Latest);
        if (report?.Imu.Length > 0)
        {
            var imu = row.Session.Calibration.Apply(report.Imu[^1]); var g = imu.AccelerationG;
            var xy = Math.Atan2(g.Y, g.X) * 180 / Math.PI;
            var xz = Math.Atan2(g.Z, g.X) * 180 / Math.PI;
            var yz = Math.Atan2(g.Z, g.Y) * 180 / Math.PI;
            SensorText.Text = IsEnglish
                ? FormattableString.Invariant($"Acceleration (g)\nX {g.X,8:F3}  Y {g.Y,8:F3}  Z {g.Z,8:F3}\n\nAngular Velocity (°/s)\nX {imu.GyroDps.X,8:F2} Y {imu.GyroDps.Y,8:F2} Z {imu.GyroDps.Z,8:F2}\n\nGravity Phase (°)\nXY {xy:F1}  XZ {xz:F1}  YZ {yz:F1}\n\nButtons 0x{report.Buttons:X6}  Raw Stick {report.StickX}/{report.StickY}\nBattery {report.BatteryLevel}/4  Calib {row.Session.Calibration.Source}")
                : FormattableString.Invariant($"加速度 g\nX {g.X,8:F3}  Y {g.Y,8:F3}  Z {g.Z,8:F3}\n\n角速度 °/s\nX {imu.GyroDps.X,8:F2} Y {imu.GyroDps.Y,8:F2} Z {imu.GyroDps.Z,8:F2}\n\n重力相位角 °\nXY {xy:F1}  XZ {xz:F1}  YZ {yz:F1}\n\n按钮 0x{report.Buttons:X6}  摇杆原值 {report.StickX}/{report.StickY}\n电量等级 {report.BatteryLevel}/4  校准 {row.Session.Calibration.Source}");
        }
        var displayRow = (row.ClusterFrame is not null || row.Frame is not null) ? row : wheelRow;
        IrFrame? frame = null;
        if (displayRow is not null)
        {
            var cf = Volatile.Read(ref displayRow.ClusterFrame);
            if (cf is not null)
            {
                if (displayRow.DisplayedFrame == cf.Sequence && IrImage.Tag == displayRow) return;
                frame = IrClusterAssembler.RenderPreviewFrame(cf);
            }
            else
            {
                frame = Volatile.Read(ref displayRow.Frame);
            }
        }
        IrPlaceholder.Visibility = frame is null ? Visibility.Visible : Visibility.Collapsed;
        if (frame is null) { IrImage.Source = null; return; }
        if (displayRow!.DisplayedFrame == frame.Sequence && IrImage.Tag == displayRow) return;
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Gray8, null, frame.Pixels, frame.Width);
        bitmap.Freeze(); IrImage.Source = bitmap; IrImage.Tag = displayRow; displayRow.DisplayedFrame = frame.Sequence;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closeComplete) return;
        if (rows.Count == 0 && connecting is not { IsCompleted: false } && outputPumpTask is null && outputHostProcess is null)
        {
            closeComplete = true; timer.Stop(); closingToken.Cancel(); closingToken.Dispose();
            return;
        }
        e.Cancel = true;
        if (closing) return;
        closing = true; timer.Stop(); closingToken.Cancel();
        try
        {
            await ShutdownDrivingOutputAsync();
            if (connecting is not null) await connecting;
            foreach (var row in rows.ToArray())
                try { await DisconnectAsync(row); } catch (Exception ex) { Log(Tr($"关闭 {row.Role} 时记录错误：{ex.GetBaseException().Message}", $"Error closing {row.Role}: {ex.GetBaseException().Message}")); }
        }
        catch (Exception ex) { Log(Tr($"关闭时记录错误：{ex.GetBaseException().Message}", $"Error during shutdown: {ex.GetBaseException().Message}")); }
        finally { closeComplete = true; closingToken.Dispose(); _ = Dispatcher.BeginInvoke(new Action(Close)); }
    }

    private static string ProjectRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "LaboPc.sln"))
                    || File.Exists(Path.Combine(directory.FullName, "launch.cmd"))
                    || (Directory.Exists(Path.Combine(directory.FullName, "docs")) && File.Exists(Path.Combine(directory.FullName, "global.json"))))
                    return directory.FullName;
        return AppContext.BaseDirectory;
    }
}
