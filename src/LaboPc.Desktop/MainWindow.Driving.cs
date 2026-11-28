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
        private string ets2Function;
        private int vJoyButton;
        private ButtonBindBehavior behavior;

        public string ActionId { get; }
        public string DisplayName { get; }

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
        public BindingRowViewModel(LogicalBinding model)
        {
            ActionId = model.ActionId;
            DisplayName = model.DisplayName;
            ets2Function = model.Ets2Function;
            vJoyButton = model.VJoyButton;
            behavior = model.Behavior;
        }

        public LogicalBinding ToModel() => new(ActionId, DisplayName, Ets2Function, VJoyButton, Behavior);
        private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed record BehaviorOption(ButtonBindBehavior Value, string Label);

    private static readonly BehaviorOption[] BehaviorOptions =
    [
        new(ButtonBindBehavior.Hold, "按住保持 (Hold)"),
        new(ButtonBindBehavior.PulseOnPress, "单次脉冲 (220ms)"),
        new(ButtonBindBehavior.PulseOnBothEdges, "双边沿脉冲 (拨下/拨回)")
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

    private void InitializeDrivingPanel()
    {
        BehaviorColumn.ItemsSource = BehaviorOptions;
        BehaviorColumn.DisplayMemberPath = nameof(BehaviorOption.Label);
        BehaviorColumn.SelectedValuePath = nameof(BehaviorOption.Value);
        MappingsGrid.ItemsSource = bindingRows;

        ControllerMappingProfile profile;
        try { profile = ControllerMappingProfile.LoadOrDefault(MappingProfilePath()); }
        catch { profile = ControllerMappingProfile.CreateDefaultEts2(); }

        ApplyProfileToUi(profile);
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
                var vm = new BindingRowViewModel(b);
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
        var warnings = new List<string>(profile.FindConflicts());
        if (detectedVJoyButtons > 0)
        {
            var overLimit = profile.Bindings.Where(b => b.VJoyButton > detectedVJoyButtons).ToArray();
            if (overLimit.Length > 0)
                warnings.Add($"当前 vJoy 设备仅开启 {detectedVJoyButtons} 个按钮，按钮 {detectedVJoyButtons + 1}..32 上的功能暂不会输出；点击右上角“打开 Configure vJoy”将 Number of Buttons 设为 32 后确定即可解锁全部按钮。");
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
                Log("提示：检测到 vJoy 驱动当前未启用，请在设备管理器启用 vJoy Device。");
            else if (info.Buttons < 32)
                Log($"vJoy 已就绪（X/Y/Rz 三轴正常，当前按钮数 {info.Buttons}）。前 {info.Buttons} 号核心键位已可直接使用；建议点击右上角“打开 Configure vJoy”将按钮数改为 32。");
            else
                Log($"vJoy 已就绪（X/Y/Rz 三轴 + {info.Buttons} 个按钮全部可用）。");
        }
        catch (Exception ex) { Log($"vJoy 检查：{ex.GetBaseException().Message}"); }
    }

    private void OpenVJoyConfig_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var confPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vJoy", "x64", "vJoyConf.exe");
            if (!File.Exists(confPath))
                confPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vJoy", "vJoyConf.exe");
            if (!File.Exists(confPath))
                throw new FileNotFoundException("未找到 vJoyConf.exe，请在开始菜单搜索 Configure vJoy。");
            if (outputHostProcess is { HasExited: false })
                Log("提示：修改 vJoy 按钮数前会自动释放当前输出占用；改完点 Apply 后再点“启用驾驶输出”即可。");
            _ = ShutdownDrivingOutputAsync();
            Process.Start(new ProcessStartInfo(confPath) { UseShellExecute = true });
        }
        catch (Exception ex) { Log($"打开 Configure vJoy：{ex.GetBaseException().Message}"); }
    }

    private void SetupMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        SyncProfileFromUi();
        Log(drivingAggregator.Profile.SetupMode == ControllerSetupMode.ThreeController
            ? "已切换为 3手柄模式（wheel方向盘 + pedal踏板 + aux飞机左右拨升降挡；刹车由上方“刹车源”决定）。"
            : "已切换为 2手柄模式（wheel方向盘 + pedal踏板；无需连接 aux 手柄）。");
    }

    private void TwoBrake_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        SyncProfileFromUi();
    }

    private void Transmission_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        SyncProfileFromUi();
        var modeName = drivingAggregator.Profile.Transmission switch
        {
            Ets2TransmissionOption.SimpleAutomatic => "简易自动挡 (g_trans=0，推荐：不用飞机摇杆挂挡，左拨杆 A 下拨刹停+摁住自动转倒车，飞机专做中控台+射击键)",
            Ets2TransmissionOption.RealAutomatic => "真实自动挡 (g_trans=1，保留原模式：飞机摇杆右拨挂D、左拨挂N/R，左倾触发角已调灵至 ~5.3°)",
            Ets2TransmissionOption.Sequential => "序列式手动挡 (g_trans=2，保留原模式：飞机摇杆全程手拨1-12挡)",
            _ => "简易自动挡"
        };
        Log($"已选择欧卡2变速箱模式：{modeName}。点击第2页“一键写入欧卡2配置”即可写入游戏存档。");
    }

    private void MechanismOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        SyncProfileFromUi();
    }

    private void SaveMapping_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SyncProfileFromUi();
            drivingAggregator.Profile.Save(MappingProfilePath());
            Log($"键位与模式配置已保存至 {MappingProfilePath()}。");
        }
        catch (Exception ex) { Log($"保存配置失败：{ex.GetBaseException().Message}"); }
    }

    private void ResetDefaultMapping_Click(object sender, RoutedEventArgs e)
    {
        var def = ControllerMappingProfile.CreateDefaultEts2();
        def.SetupMode = drivingAggregator.Profile.SetupMode;
        def.TwoControllerBrake = drivingAggregator.Profile.TwoControllerBrake;
        ApplyProfileToUi(def);
        Log("已恢复默认欧卡2键位映射（点击“保存键位配置”可持久化）。");
    }

    private void ApplyToEts2_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Process.GetProcessesByName("eurotrucks2").Length > 0)
            {
                var answer = MessageBox.Show(
                    this,
                    "检测到欧卡2 (eurotrucks2.exe) 当前正在运行！\n\n欧卡2在运行期间会把旧的按键设置保存在内存里，退出游戏或切换存档时会把磁盘上的 controls.sii 覆盖回去（导致拉手刹车轴等设置失效）。\n\n请先关闭欧卡2（或在游戏内退回到“选择个人资料/启动台”界面），然后再点击【确定】立即写入配置。",
                    "请先关闭欧卡2或退回存档选择页",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning);
                if (answer != MessageBoxResult.OK)
                {
                    Log("已取消写入：请先关闭欧卡2或退回个人资料选择界面，再点击“一键写入欧卡2配置”。");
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
                Ets2TransmissionOption.SimpleAutomatic => "简易自动挡(g_trans=0，左拨杆刹+摁住倒车)",
                Ets2TransmissionOption.RealAutomatic => "真实自动挡(g_trans=1)",
                Ets2TransmissionOption.Sequential => "序列式手动挡(g_trans=2)",
                _ => "简易自动挡(g_trans=0)"
            };
                Log($"已自动备份并写入欧卡2存档 {Path.GetFileName(r.ProfileDirectory)}：绑定 {r.BoundButtonsCount} 个vJoy按钮，刹车轴={(r.BrakeAxisBound ? "joy.rz" : "未占用")}，变速箱={transLabel}，已开启转向视角跟随并剥离 Steam Input 干扰。备份：{Path.GetFileName(r.ControlsBackupPath)}");
            }
            if (Process.GetProcessesByName("eurotrucks2").Length > 0)
                Log("警告：欧卡2进程仍在运行！请勿直接退出游戏覆盖配置，建议在启动台重新进入存档，或退出欧卡2后再点一次“一键写入欧卡2配置”。");
            else
                Log("配置写入已完成！现在直接启动欧卡2进入存档即可使用全部轴与拨杆功能。");
        }
        catch (Exception ex) { Log($"写入欧卡2配置失败：{ex.GetBaseException().Message}"); }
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
                throw new InvalidOperationException("请先在下方键位映射表中点击选中一行要测试或绑定的功能。");
            if (selected.VJoyButton is < 1 or > 32)
                throw new InvalidOperationException("该行 vJoy 按钮号为 0（已禁用），请先设为 1–32。");

            await EnsureOutputPumpRunningAsync(preserveArmedState: true);
            var btn = selected.VJoyButton;
            var name = selected.DisplayName;
            if (delaySeconds > 0)
            {
                Log($"【手动绑键助手】将在 {delaySeconds} 秒后触发 vJoy 按钮 B{btn}（{name}），请立即切到欧卡2点击目标按键槽位…");
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), closingToken.Token);
            }
            lock (drivingLock)
                drivingAggregator.TriggerBindAssistPulse(btn, MonotonicClock.NowUs, durationUs: 450_000);
            Log($"已发送 vJoy 按钮 B{btn}（{name}）450ms 绑键脉冲信号。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log($"脉冲发送失败：{ex.GetBaseException().Message}"); }
    }

    private void CalibrateCarNeutral_Click(object sender, RoutedEventArgs e)
    {
        var wheelRow = rows.FirstOrDefault(r => r.Role == "wheel");
        if (wheelRow is null) { Log("请先连接 wheel 右手柄并开启 IR。"); return; }
        lock (wheelRow.WheelGate) wheelRow.CarDecoder.CalibrateNeutral();
        Log("已请求校准汽车纸板机关静态中位：请保持两侧拨杆、拉手松开，下一帧锁定画面将自动更新零位。");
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
        if (pedalRow is null) { Log("请先连接左 Joy-Con 为 pedal 角色。"); return; }
        SessionsGrid.SelectedItem = pedalRow;
        ResumePedal_Click(sender, e);
    }

    private void QuickResumeAux_Click(object sender, RoutedEventArgs e)
    {
        var auxRow = rows.FirstOrDefault(r => r.Role == "aux");
        if (auxRow is null) { Log("请先连接第二只右 Joy-Con 为 aux 角色（飞机槽）。"); return; }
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
                result = drivingAggregator.TryArm(inputs.Wheel, inputs.Pedal, inputs.Aux, inputs.Car, MonotonicClock.NowUs);
            if (!result.Ok)
            {
                Log($"无法启用驾驶输出：{result.Message}");
                return;
            }
            Log(result.Message + " — 现在可以切入欧卡2驾驶！");
        }
        catch (Exception ex) { Log($"启用输出失败：{ex.GetBaseException().Message}"); }
    }

    private void DisarmDriving_Click(object sender, RoutedEventArgs e)
    {
        lock (drivingLock) drivingAggregator.Disarm();
        Log("已解除驾驶输出 (Disarmed)，虚拟轴与按钮已归零。");
    }

    private void EmergencyStop_Click(object sender, RoutedEventArgs e)
    {
        lock (drivingLock) drivingAggregator.EmergencyStop();
        Log("已触发急停归零 (E-Stop)：会话已重置，需确认各机构回中松开后重新启用。");
    }

    private async void RestartOutputHost_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShutdownDrivingOutputAsync();
            await EnsureOutputPumpRunningAsync();
            RefreshVJoySummary();
            Log("vJoy 输出服务已重新连接（当前处于安全解除状态，请点击“启用驾驶输出”恢复）。");
        }
        catch (Exception ex) { Log($"重连输出服务失败：{ex.GetBaseException().Message}"); }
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
            Log("已连接到正在运行的 LaboPc.OutputHost 服务。");
        }
        catch
        {
            var exe = FindOutputHostExecutable()
                ?? throw new FileNotFoundException("未找到 LaboPc.OutputHost.exe，请先运行 build.ps1 -Publish。");
            var psi = new ProcessStartInfo(exe, "--vjoy")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!
            };
            var proc = Process.Start(psi) ?? throw new IOException("无法启动 LaboPc.OutputHost 进程。");
            proc.OutputDataReceived += (_, args) => { if (!string.IsNullOrWhiteSpace(args.Data)) Log($"[OutputHost] {args.Data}"); };
            proc.ErrorDataReceived += (_, args) => { if (!string.IsNullOrWhiteSpace(args.Data)) Log($"[OutputHost错误] {args.Data}"); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            outputHostProcess = proc;

            await Task.Delay(250, closingToken.Token);
            if (proc.HasExited)
                throw new IOException($"OutputHost 启动后退出 (代码 {proc.ExitCode})，请检查 vJoy 是否被其他程序占用。");
            client = await OutputClient.ConnectAsync("LaboPc.Output", closingToken.Token);
            Log("已自动启动并连接 vJoy 输出守护进程 (100Hz 实时安全门控)。");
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
                    Log($"输出管道短暂波动 ({sendEx.GetBaseException().Message})，正在自动重连 OutputHost…");
                    try { await activeClient.DisposeAsync(); } catch { }
                    activeClient = await OutputClient.ConnectAsync("LaboPc.Output", ct);
                    outputClient = activeClient;
                    Log("输出管道已自动恢复连接。");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (drivingLock) { drivingAggregator.Disarm(); latestGateStatus = "pipe disconnected"; }
            Log($"输出通道中断：{ex.GetBaseException().Message}");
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
            var check = drivingAggregator.CheckReadiness(previewInputs.Wheel, previewInputs.Pedal, previewInputs.Aux, previewInputs.Car, MonotonicClock.NowUs, requireNeutral: false);
            readinessReason = check.Reason;
            gateStatus = outputPumpTask is { IsCompleted: false } ? latestGateStatus : "disarmed";
            outState = outputPumpTask is { IsCompleted: false } ? latestOutputState : OutputState.Neutral;
        }

        if (isArmed && gateStatus == "armed")
        {
            DrivingStatusText.Text = $"输出状态：正在向 vJoy 稳定输出 (Armed) · {readinessReason}（游戏内同时长按钥匙 R+ZR 1.2秒可免切屏重归中）";
            DrivingStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x1B, 0x7F, 0x4B));
        }
        else if (gateStatus.StartsWith("recovering", StringComparison.Ordinal))
        {
            DrivingStatusText.Text = $"蓝牙缓冲自动恢复中：{gateStatus} — 唤醒手柄、方向盘扶正并松开踏板即可自动恢复，无需切出游戏";
            DrivingStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xB5, 0x47, 0x08));
        }
        else if (gateStatus.StartsWith("fault", StringComparison.Ordinal) || gateStatus.StartsWith("waiting", StringComparison.Ordinal))
        {
            DrivingStatusText.Text = $"输出安全保护：{gateStatus} — 请点击“解除输出”，回正松开后再点“启用驾驶输出”";
            DrivingStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0x23, 0x18));
        }
        else
        {
            DrivingStatusText.Text = $"输出状态：安全解除 (Disarmed) · 准备检查：{readinessReason}";
            DrivingStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x85, 0x5B, 0x14));
        }

        var activeBtns = new List<int>();
        for (var b = 1; b <= 32; b++)
            if ((outState.Buttons & (1u << (b - 1))) != 0) activeBtns.Add(b);
        var btnText = activeBtns.Count == 0 ? "无" : string.Join(",", activeBtns.Select(b => $"B{b}"));
        LiveOutputAxesText.Text = FormattableString.Invariant(
            $"输出轴  转向X: {outState.Steering,+6:F3} | 油门Y: {outState.Throttle,4:P0} | 刹车Rz: {outState.Brake,4:P0} | 按钮: {btnText}");

        // Update Aux live summary right under WheelPreview
        var auxRowLive = rows.FirstOrDefault(r => r.Role == "aux");
        if (auxRowLive is null)
        {
            AuxLiveSummaryText.Text = drivingAggregator.Profile.SetupMode == ControllerSetupMode.ThreeController
                ? "飞机中控 (aux)：未连接 — 请点上方“一键连齐手柄”连接飞机槽右手柄"
                : "飞机中控 (aux)：当前为 2手柄模式（无需连接 aux）";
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
                ? (tState.TriggerActive ? $"【射击键扣下! 提升桥触发】({trigCnt}次)" : $"射击键就绪({trigCnt}次)")
                : "射击键红外待锁定";
            if (drivingAggregator.Profile.Transmission == Ets2TransmissionOption.SimpleAutomatic
                && drivingAggregator.Profile.TwoControllerBrake != TwoControllerBrakeMode.AuxPlaneAnalog)
            {
                AuxLiveSummaryText.Text = $"飞机中控 (aux) 已激活 [简易自动挡·免摇杆挂挡]：{trigLabel} · 裸露钥匙按键与摇杆后视镜直接可用（无需校准姿态）";
            }
            else
            {
                AuxLiveSummaryText.Text = previewInputs.Aux is { Valid: true } av
                    ? FormattableString.Invariant($"飞机中控 (aux) 就绪：横滚换挡量 {av.Position.Shift:+0.00;-0.00;0.00} (±0.38触发，累计 升{upCnt}/降{downCnt}) · {trigLabel} · 裸露钥匙按键全激活")
                    : "飞机中控 (aux) 待恢复：请松开飞机摇杆保持自然静止，或点击上方“恢复飞机换挡与扳机 (aux)”";
            }
        }

        // Update Car mechanisms monitor panel
        var wheelRow = rows.FirstOrDefault(r => r.Role == "wheel");
        if (wheelRow is null)
        {
            CarMechanismsText.Text = "尚未连接 wheel 右手柄。连接并开启 IR 后，此处实时显示纸板全部拨杆、旋钮和拉手状态。";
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
