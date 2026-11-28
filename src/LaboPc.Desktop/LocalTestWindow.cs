using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LaboPc.Core;
using LaboPc.JoyCon;
using LaboPc.Recording;

namespace LaboPc.Desktop;

public sealed class LocalTestWindow : Window
{
    private sealed record DeviceChoice(JoyConDevice Device, string Label)
    {
        public override string ToString() => Label;
    }
    private readonly ComboBox component = new() { Width = 125 };
    private readonly ComboBox planPicker = new() { Width = 340 };
    private readonly ComboBox devicePicker = new() { Width = 270 };
    private readonly ComboBox face = new() { Width = 235 };
    private readonly ComboBox wheelReference = new() { Width = 180 };
    private readonly ComboBox irWidth = new() { Width = 115 };
    private readonly CheckBox prepared = new() { Content = "已按上述要求安装、固定底座并保持初始姿态", Margin = new(4) };
    private readonly CheckBox audio = new() { Content = "声音提示", IsChecked = true };
    private readonly TextBlock setup = new() { TextWrapping = TextWrapping.Wrap, FontSize = 15, Margin = new(4) };
    private readonly TextBlock cueText = new() { Text = "选择组件与项目，先看完整步骤，再点击开始。", FontSize = 29,
        TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkSlateGray, Margin = new(8) };
    private readonly TextBlock progress = new() { Text = "尚未采集", FontSize = 16, Margin = new(8, 0, 8, 0) };
    private readonly TextBlock countdown = new() { FontSize = 35, Margin = new(8) };
    private readonly TextBlock live = new() { Text = "本向导只记录与诊断，不发送游戏输入。", FontSize = 14,
        TextWrapping = TextWrapping.Wrap, Margin = new(8) };
    private readonly Image irImage = new() { Width = 240, Height = 180, Stretch = Stretch.Uniform };
    private readonly ListBox checklist = new() { FontSize = 14, Margin = new(4) };
    private readonly ComboBox human = new() { Width = 225 };
    private readonly TextBox cycles = new() { Width = 60, Margin = new(4) };
    private readonly TextBox notes = new() { MinWidth = 280, Width = 320, Margin = new(4) };
    private readonly Button start = MakeButton("开始本项");
    private readonly Button stop = MakeButton("立即停止");
    private readonly Button confirm = MakeButton("保存确认并下一项");
    private readonly Button skip = MakeButton("跳过本项");
    private readonly TextBlock resultPath = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(4) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly bool selfCheck;
    private readonly bool irResearch;
    private readonly IReadOnlyList<LocalTestPlan> availablePlans;
    private readonly string projectRoot;
    private readonly List<Control> lockedControls = [];
    private BatchRunStore? store;
    private BatchAttempt? pendingConfirmation;
    private LocalTestPlan? pendingPlan;
    private CancellationTokenSource? cancellation;
    private Task? running;
    private BatchSensorCapture? sensor;
    private LocalSpeech? speech;
    private long deadlineUs;
    private bool closing;
    private bool closeComplete;
    private bool selecting;
    private bool active;

    public LocalTestWindow(bool selfCheck = false, bool irResearch = false)
    {
        this.selfCheck = selfCheck; this.irResearch = irResearch;
        availablePlans = irResearch ? TestPlanCatalog.IrResearch : TestPlanCatalog.All;
        projectRoot = FindProjectRoot();
        Title = irResearch ? "Labo 汽车 IR 与 IMU 研究 · 本地采集" : "Labo 本地测试向导 · 原槽采集";
        Width = 1180; Height = 870;
        MinWidth = 1050; MinHeight = 740; Background = Brushes.White;
        var root = new Grid { Margin = new(12), Background = Brushes.White };
        for (var i = 0; i < 7; i++) root.RowDefinitions.Add(new() { Height = i == 4 ? new(1, GridUnitType.Star) : GridLength.Auto });
        Content = root;
        var toolbar = new WrapPanel();
        AddLabeled(toolbar, "组件", component); AddLabeled(toolbar, "项目", planPicker);
        AddLabeled(toolbar, "手柄", devicePicker);
        var scan = MakeButton("刷新手柄"); scan.Click += (_, _) => Scan(); toolbar.Children.Add(scan);
        var sound = MakeButton("试听"); sound.Click += (_, _) => Speak("本地测试提示。听到开始后，按屏幕步骤操作。", true); toolbar.Children.Add(sound);
        toolbar.Children.Add(audio);
        root.Children.Add(toolbar);

        var options = new WrapPanel();
        AddLabeled(options, "钥匙安装面", face); AddLabeled(options, "汽车IR固定轮角", wheelReference); AddLabeled(options, "IR诊断", irWidth);
        var folder = MakeButton("打开结果目录");
        folder.Click += (_, _) => { if (store is not null) Process.Start(new ProcessStartInfo(store.DirectoryPath) { UseShellExecute = true }); };
        options.Children.Add(folder); Grid.SetRow(options, 1); root.Children.Add(options);
        var installation = new StackPanel(); installation.Children.Add(setup); installation.Children.Add(prepared);
        Grid.SetRow(installation, 2); root.Children.Add(installation);
        var instruction = new StackPanel(); instruction.Children.Add(cueText); instruction.Children.Add(progress); instruction.Children.Add(countdown);
        Grid.SetRow(instruction, 3); root.Children.Add(instruction);
        var middle = new Grid(); middle.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star) });
        middle.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        middle.Children.Add(checklist);
        var monitor = new StackPanel(); monitor.Children.Add(live); monitor.Children.Add(irImage); Grid.SetColumn(monitor, 1); middle.Children.Add(monitor);
        Grid.SetRow(middle, 4); root.Children.Add(middle);
        var feedback = new WrapPanel { Margin = new(0, 10, 0, 4) };
        AddLabeled(feedback, "实际完成", human); AddLabeled(feedback, "实际轮/次数", cycles); AddLabeled(feedback, "倾倒/额外动作/说明", notes);
        Grid.SetRow(feedback, 5); root.Children.Add(feedback);
        var bottom = new StackPanel();
        var actions = new WrapPanel(); foreach (var b in new[] { start, stop, confirm, skip }) actions.Children.Add(b);
        bottom.Children.Add(actions); bottom.Children.Add(resultPath); Grid.SetRow(bottom, 6); root.Children.Add(bottom);
        component.ItemsSource = availablePlans.Select(p => p.Component).Distinct().ToArray();
        face.ItemsSource = new[] { "A：本轮首次安装方向", "B：整把钥匙翻面180度" }; face.SelectedIndex = 0;
        wheelReference.ItemsSource = new[] { "参考中心", "相对中心顺时针90度", "相对中心180度", "相对中心逆时针90度" }; wheelReference.SelectedIndex = 0;
        irWidth.ItemsSource = new[] { "80×60", "40×30" }; irWidth.SelectedIndex = 0;
        if (irResearch) confirm.Content = "保存确认，准备下一份记录";
        human.ItemsSource = new[] { "按提示完成，没有额外动作", "有额外动作/倾倒/中断", "机构无法完成该动作", "主动跳过" };
        lockedControls.AddRange(new Control[] { component, planPicker, devicePicker, face, wheelReference, irWidth, prepared, scan });
        component.SelectionChanged += (_, _) => SelectComponent();
        planPicker.SelectionChanged += (_, _) => ShowPlan();
        wheelReference.SelectionChanged += (_, _) => ShowPlan();
        component.SelectedIndex = 0;
        start.Click += (_, _) => StartClicked(); stop.Click += (_, _) => cancellation?.Cancel();
        confirm.Click += (_, _) => ConfirmClicked(); skip.Click += (_, _) => SkipClicked();
        timer.Tick += (_, _) => Tick();
        Loaded += (_, _) =>
        {
            if (selfCheck) return;
            speech = new(); Scan(); timer.Start();
            progress.Text = speech.ChineseAvailable ? "可用中文语音；建议先试听。" : "没有可用中文语音，使用提示音和大字步骤；建议先试听。";
        };
        Closing += OnClosing;
        SetActive(false);
    }

    private static Button MakeButton(string label) => new() { Content = label, Padding = new(12, 7, 12, 7), Margin = new(4), FontSize = 14 };
    private static void AddLabeled(Panel parent, string label, FrameworkElement control)
    {
        parent.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(6) });
        parent.Children.Add(control);
    }
    private LocalTestPlan SelectedPlan => planPicker.SelectedItem as LocalTestPlan ?? throw new InvalidOperationException("请选择测试项目。");
    private void SelectComponent()
    {
        if (selecting) return;
        selecting = true;
        planPicker.ItemsSource = availablePlans.Where(p => p.Component == component.SelectedItem?.ToString()).ToArray();
        planPicker.SelectedIndex = 0; selecting = false; ShowPlan();
        if (!selfCheck && IsLoaded) Scan();
    }
    private void ShowPlan()
    {
        if (planPicker.SelectedItem is not LocalTestPlan plan) return;
        var reference = plan.Component == "汽车IR机关" ? $"\n本项固定轮角：{wheelReference.SelectedItem}。" : "";
        var installation = irResearch && plan.Id == "car-pull"
            ? "右Joy-Con装原钥匙及汽车原槽。固定外壳，按所选轮角摆好轮面；只有右侧拉手动作，其他机关复位。"
            : plan.Setup;
        setup.Text = installation + reference + "\n" + plan.ExpectedSignals +
            "\n安装面A/B只记录你本轮的插法。更换插法必须先停止、确认安装，再开始新项。";
        if (irResearch) setup.Text += "\n完全退出Steam。先做中心拉手对照，再选“汽车IR组合”做只转向/同时拉放；最后选“汽车IR通信”观察18分钟。默认80×60。";
        checklist.ItemsSource = plan.Cues.Select((c, i) =>
            $"{i + 1:D2}. {(c.Repetition > 0 ? $"第{c.Repetition}轮 " : "")}{c.Text} · {c.DurationMs / 1000}秒").ToArray();
        irWidth.IsEnabled = !active && pendingConfirmation is null && plan.Infrared;
        wheelReference.IsEnabled = !active && pendingConfirmation is null && plan.Component == "汽车IR机关";
        prepared.IsChecked = false;
    }
    private void Scan()
    {
        try
        {
            var old = (devicePicker.SelectedItem as DeviceChoice)?.Device.Path;
            var expectedSide = SelectedPlan.Role == "pedal" ? JoyConSide.Left : JoyConSide.Right;
            var devices = HidTransport.Enumerate().Where(d => d.Side == expectedSide).Select((d, i) =>
            {
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(d.Path)))[..6];
                return new DeviceChoice(d, $"{d.Name} · 设备{i + 1} · {hash}");
            }).ToArray();
            devicePicker.ItemsSource = devices;
            devicePicker.SelectedItem = devices.FirstOrDefault(d => d.Device.Path == old) ?? devices.FirstOrDefault();
            if (devices.Length == 0) progress.Text = "未发现对应手柄：先在Windows蓝牙配对、按普通按钮唤醒，再刷新。";
        }
        catch (Exception e) { progress.Text = "扫描失败：" + e.GetBaseException().Message; }
    }
    private BatchRunStore EnsureStore()
    {
        store ??= new(projectRoot); resultPath.Text = "结果保存到：" + store.DirectoryPath; return store;
    }
    private void StartClicked()
    {
        if (active || pendingConfirmation is not null || closing) return;
        try
        {
            if (prepared.IsChecked != true) throw new InvalidOperationException("先确认安装、底座和初始姿态。");
            if (irResearch)
            {
                var steamProcesses = Process.GetProcessesByName("steam");
                var steamRunning = steamProcesses.Length > 0;
                foreach (var process in steamProcesses) process.Dispose();
                if (steamRunning) throw new InvalidOperationException("Steam正在运行，曾主动关闭空闲Joy-Con。请从Steam菜单完全退出（关闭主窗口不够），再开始研究采集。");
            }
            var plan = SelectedPlan;
            var device = (devicePicker.SelectedItem as DeviceChoice)?.Device ?? throw new InvalidOperationException("请选择已唤醒的手柄。");
            var width = irWidth.SelectedIndex == 1 ? 40 : 80;
            var attempt = EnsureStore().Add(plan, face.SelectedItem!.ToString()!,
                plan.Component == "汽车IR机关" ? wheelReference.SelectedItem!.ToString()! : "按计划从参考中心运动");
            pendingPlan = plan; pendingConfirmation = attempt;
            cancellation = new(); SetActive(true);
            human.SelectedIndex = -1; cycles.Clear(); notes.Clear();
            running = RunAttemptAsync(plan, device, width, attempt, cancellation.Token);
        }
        catch (Exception e) { progress.Text = e.GetBaseException().Message; }
    }
    private async Task RunAttemptAsync(LocalTestPlan plan, JoyConDevice device, int width, BatchAttempt attempt, CancellationToken ct)
    {
        JoyConSession? session = null;
        SessionRecorder? recorder = null;
        StreamWriter? cueWriter = null;
        BatchSensorCapture? capture = null;
        try
        {
            cueText.Text = "正在连接，保持初始姿态不动";
            progress.Text = "关闭其他占用手柄的映射/采集工具。连接后显示该手柄MAC，可用于区别两只右手柄。";
            var pedal = PedalProfileStore.Load(Path.Combine(store!.ProfileDirectory, "pedal.json"));
            var aux = AuxProfileStore.Load(Path.Combine(store.ProfileDirectory, "aux-plane-wide-zero-candidate-20261006.json"));
            session = await Task.Run(() => new JoyConSession(device), ct);
            recorder = new SessionRecorder(Path.Combine(attempt.DirectoryPath, "recordings"), plan.Role, session);
            attempt.RecordingPath = recorder.DirectoryPath;
            capture = new(session, plan, pedal, aux); sensor = capture;
            cueWriter = new(Path.Combine(attempt.DirectoryPath, "cues.csv"), false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            cueWriter.WriteLine("index,event,display_requested_us,interval_started_us,interval_ended_us,target,phase,repetition,duration_ms,text");
            attempt.Status = "Connecting"; store.Save();
            IrSettings? settings = plan.Infrared ? new(width, width * 3 / 4) : null;
            await session.InitializeAsync(settings, ct);
            attempt.DeviceMac = session.Identity?.Mac;
            recorder.Label("capture-start");
            var waitStart = MonotonicClock.NowUs;
            string reason = "";
            while (!capture.TryStationary(out _, out reason) || (plan.Infrared && capture.View().Frame is null))
            {
                ct.ThrowIfCancellationRequested();
                if (session.LastError is not null) throw new IOException(session.LastError);
                if (recorder.Error is not null) throw new IOException(recorder.Error);
                if (MonotonicClock.NowUs - waitStart > 30_000_000)
                    throw new TimeoutException("静止/IR预检等待30秒仍未就绪：" + reason);
                progress.Text = "静止预检：" + reason + "；MAC " + attempt.DeviceMac;
                await Task.Delay(100, ct);
            }
            capture.Begin(); attempt.Status = "Running"; store.Save();
            var runner = new LocalCueRunner(new LocalTestClock());
            var countdownCues = Enumerable.Range(1, 5).Select(i => new TestCue("countdown", "countdown", $"倒计时{6 - i}，保持不动", 1000)).ToArray();
            async Task Display(CueNotice notice)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    cueText.Text = notice.Cue.Text;
                    progress.Text = $"MAC {attempt.DeviceMac} · {(notice.Cue.Repetition > 0 ? $"第{notice.Cue.Repetition}轮 · " : "")}步骤{notice.Index + 1}/{notice.Total}";
                    deadlineUs = MonotonicClock.NowUs + notice.Cue.DurationMs * 1000L;
                    checklist.SelectedIndex = notice.Cue.Target == "countdown" ? -1 : notice.Index;
                    if (checklist.SelectedItem is not null) checklist.ScrollIntoView(checklist.SelectedItem);
                    UpdateLayout();
                    Speak(SpokenCue(notice.Cue));
                    var evidence = new CueEvidence { Index = attempt.Cues.Count, Cue = notice.Cue, DisplayRequestedUs = notice.DisplayedUs,
                        IntervalStartedUs = MonotonicClock.NowUs };
                    attempt.Cues.Add(evidence);
                    cueWriter.WriteLine(FormattableString.Invariant(
                        $"{evidence.Index},display,{evidence.DisplayRequestedUs},{evidence.IntervalStartedUs},,{notice.Cue.Target},{notice.Cue.Phase},{notice.Cue.Repetition},{notice.Cue.DurationMs},\"{notice.Cue.Text.Replace("\"", "\"\"")}\""));
                    recorder.LabelAt($"cue-{evidence.Index:D3}-{notice.Cue.Target}-{notice.Cue.Phase}", evidence.IntervalStartedUs.Value);
                    store.Save();
                }).Task;
            }
            string? Fault() => recorder.Error ?? capture.CheckFault();
            Task Completed(CueNotice notice, long endedUs)
            {
                var evidence = attempt.Cues[^1];
                evidence.IntervalStartedUs = notice.DisplayedUs; evidence.IntervalEndedUs = endedUs;
                cueWriter.WriteLine(FormattableString.Invariant(
                    $"{evidence.Index},end,{evidence.DisplayRequestedUs},{evidence.IntervalStartedUs},{endedUs},{notice.Cue.Target},{notice.Cue.Phase},{notice.Cue.Repetition},{notice.Cue.DurationMs},\"{notice.Cue.Text.Replace("\"", "\"\"")}\""));
                store.Save(); return Task.CompletedTask;
            }
            await runner.RunAsync(countdownCues, Display, Fault, Completed, ct);
            recorder.Label("test-action-start");
            await runner.RunAsync(plan.Cues, Display, Fault, Completed, ct);
            attempt.Status = "Completed";
        }
        catch (OperationCanceledException) { attempt.Status = "Stopped"; attempt.Error = "用户停止或关闭窗口，未自动重试"; }
        catch (Exception e) { attempt.Status = "Failed"; attempt.Error = e.GetBaseException().Message; }
        finally
        {
            deadlineUs = 0;
            cueText.Text = attempt.Status == "Completed" ? "本项结束，保持松开；请填写实际完成情况" : "本项已停止，请停止动作；记录保留";
            Speak(attempt.Status == "Completed" ? "本项结束，请停止动作并填写完成情况。" : "本项已停止，请停止动作。", true);
            try { if (recorder is not null) recorder.Label("capture-stop"); }
            catch (Exception e) { attempt.Error ??= e.Message; attempt.Status = "Failed"; }
            if (capture is not null)
            {
                attempt.Signals = capture.Finish(); capture.Detach();
                try { BatchRunStore.WriteSemanticTrace(attempt.DirectoryPath, capture.CopySamples()); }
                catch (Exception e) { attempt.Error ??= e.Message; attempt.Status = "Failed"; }
            }
            try { if (session is not null) await session.DisposeAsync(); }
            catch (Exception e) { attempt.Error ??= e.Message; attempt.Status = "Failed"; }
            try { if (recorder is not null) await recorder.DisposeAsync(); }
            catch (Exception e) { attempt.Error ??= e.Message; attempt.Status = "Failed"; }
            try { cueWriter?.Dispose(); }
            catch (Exception e) { attempt.Error ??= e.Message; attempt.Status = "Failed"; }
            attempt.Assessment = BatchRunStore.Assess(plan, attempt.Signals, attempt.Status);
            if (capture is not null) live.Text = capture.View().Text;
            sensor = null;
            try { store!.Save(); }
            catch (Exception e) { attempt.Error ??= "结果清单保存失败：" + e.Message; }
            progress.Text = $"采集：{StatusText(attempt.Status)} · {AssessmentText(attempt.Assessment)} · {attempt.Error}";
            SetActive(false);
        }
    }
    private static string StatusText(string status) => status switch
    {
        "Completed" => "已完成", "Stopped" => "已停止", "Failed" => "异常停止", "Skipped" => "已跳过", _ => status
    };
    private static string AssessmentText(string assessment) => assessment switch
    {
        "SignalsMatchExpected" => "信号符合预期，仍需实际完成确认",
        "CalibrationMismatchDiagnostic" => "标定未匹配，只保存诊断数据",
        "IrDiagnosticOnly" => "IR结构诊断已保存，映射待分析",
        "DiagnosticOnly" => "姿态诊断已保存",
        "NoIrFrames" => "未收到完整IR画面",
        "CommunicationFailure" => "通信异常",
        "ButtonMismatch" => "按键计数不符，需要分析",
        "MappingFailure" => "映射结果不符，需要分析",
        "CaptureIncomplete" => "本项未完整完成",
        "NeedsOfflineReview" => "数据已保存，待完整回放检查",
        _ => assessment
    };
    private void Tick()
    {
        if (sensor is not null)
        {
            var view = sensor.View(); live.Text = view.Text;
            if (view.Frame is not null)
            {
                var f = view.Frame;
                irImage.Source = BitmapSource.Create(f.Width, f.Height, 96, 96, PixelFormats.Gray8, null, f.Pixels, f.Width);
            }
        }
        countdown.Text = deadlineUs > 0 ? $"{Math.Max(0, (deadlineUs - MonotonicClock.NowUs + 999_999) / 1_000_000)} 秒" : "";
    }
    private void SetActive(bool value)
    {
        active = value;
        foreach (var control in lockedControls) control.IsEnabled = !value && pendingConfirmation is null;
        start.IsEnabled = !value && pendingConfirmation is null;
        stop.IsEnabled = value;
        confirm.IsEnabled = !value && pendingConfirmation is not null;
        skip.IsEnabled = !value && pendingConfirmation is null;
        human.IsEnabled = cycles.IsEnabled = notes.IsEnabled = !value;
        if (!value) ShowPlan();
    }
    private void ConfirmClicked()
    {
        if (pendingConfirmation is null || active || pendingPlan is null) return;
        try
        {
            var humanStatus = human.SelectedIndex switch {
                0 => "CompletedAsPrompted", 1 => "Deviation", 2 => "MechanicalImpossible", 3 => "Skipped",
                _ => throw new InvalidOperationException("请选择实际完成情况，不会用程序提示替你确认。")
            };
            int? count = null;
            if (!string.IsNullOrWhiteSpace(cycles.Text))
            {
                if (!int.TryParse(cycles.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                    throw new InvalidOperationException("实际轮/次数请填非负整数。");
                count = parsed;
            }
            if (humanStatus == "CompletedAsPrompted" && pendingPlan.ExpectedCycles is not null && count is null)
                throw new InvalidOperationException($"请填写实际完成次数；本项提示次数是{pendingPlan.ExpectedCycles}。");
            if (humanStatus != "CompletedAsPrompted" && string.IsNullOrWhiteSpace(notes.Text))
                throw new InvalidOperationException("请简短说明中断、倾倒、无法完成或跳过的原因。");
            if (humanStatus == "CompletedAsPrompted" && pendingPlan.ExpectedCycles is int expected && count != expected)
                humanStatus = "Deviation";
            BatchRunStore.Confirm(pendingConfirmation, humanStatus, count, notes.Text);
            store!.Save(); pendingConfirmation = null; pendingPlan = null;
            human.SelectedIndex = -1; cycles.Clear(); notes.Clear();
            SetActive(false);
            if (irResearch)
            {
                prepared.IsChecked = false;
                cueText.Text = "本份已保存。按操作说明选择下一项目或安装面，再勾选安装确认。";
                progress.Text = "完成所列项目后关闭窗口并反馈；失败项最多另试一次，不自动启动。";
            }
            else if (planPicker.SelectedIndex + 1 < planPicker.Items.Count) planPicker.SelectedIndex++;
            else { cueText.Text = "本组件项目已完成。可选择其他组件，或关闭窗口稍后反馈整批结果。"; progress.Text = "结果已经保存，不必等待聊天回复。"; }
        }
        catch (Exception e) { progress.Text = e.GetBaseException().Message; }
    }
    private void SkipClicked()
    {
        if (active || pendingConfirmation is not null) return;
        try
        {
            if (string.IsNullOrWhiteSpace(notes.Text)) throw new InvalidOperationException("先在说明中填写跳过原因，例如机构无法同时偏转。");
            var plan = SelectedPlan; var attempt = EnsureStore().Add(plan, face.SelectedItem!.ToString()!, wheelReference.SelectedItem!.ToString()!);
            attempt.Status = "Skipped"; attempt.Assessment = "Skipped";
            BatchRunStore.Confirm(attempt, "Skipped", null, notes.Text); store!.Save(); notes.Clear();
            if (planPicker.SelectedIndex + 1 < planPicker.Items.Count) planPicker.SelectedIndex++;
            progress.Text = "已记录跳过及原因。";
        }
        catch (Exception e) { progress.Text = e.GetBaseException().Message; }
    }
    private static string SpokenCue(TestCue cue)
    {
        if (cue.Phase == "countdown") return cue.Text.Split('，')[0];
        if (cue.Phase == "hold") return "保持";
        if (cue.Phase is "rest" or "released") return "保持松开";
        if (cue.Target == "wheel-turn-released") return "拉手不动，缓慢顺时针九十度";
        if (cue.Target == "wheel-return-released") return "拉手不动，缓慢逆时针回中";
        if (cue.Target.EndsWith("-released", StringComparison.Ordinal)) return "慢慢松开";
        return cue.Target switch
        {
            "plane-center" => "回设计中心",
            "plane-forward" => "前推",
            "plane-left" => "回中，向左",
            "plane-right" => "向右",
            "plane-forward-left" => "保持前推，向左",
            "plane-forward-right" => "保持前推，向右",
            "plane-forward-center" => "保持前推，左右回中",
            "pedal-full" => "踩到底",
            "pedal-quarter" => "踩四分之一",
            "pedal-half" => "踩半程",
            "pedal-three-quarter" => "踩四分之三",
            "key-r" => "按钥匙按钮",
            "plane-trigger" => "按扳机",
            "sub-button" => "按潜艇按钮",
            "wheel-ccw90" => "逆时针九十度",
            "wheel-cw90" => "顺时针九十度",
            "wheel-cw360" => "顺时针一圈",
            "wheel-cw720" => "顺时针两圈",
            "wheel-center" when cue.DurationMs == 8000 => "逆时针两圈回中",
            "wheel-center" when cue.Text.Contains("一整圈") => "逆时针一圈回中",
            "wheel-center" => "回参考中心",
            "wheel-turn-pulling" => "缓慢顺时针九十度，同时拉满拉手",
            "wheel-return-releasing" => "缓慢逆时针回中，同时松开拉手",
            "idle-motion" => "不按按钮，慢转轮面并拉放拉手，最后回中松开",
            "car-side-lever" => "下拨左侧拨杆",
            "car-pull" => "拉满右侧拉手",
            "car-left-paddle" => "拨左上拨杆",
            "car-right-paddle" => "拨右上拨杆",
            _ when cue.Target.StartsWith("car-left-knob") => cue.Target.Contains("-ccw-") ? "左旋钮逆时针一步" : "左旋钮顺时针一步",
            _ when cue.Target.StartsWith("car-right-knob") => cue.Target.Contains("-ccw-") ? "右旋钮逆时针一步" : "右旋钮顺时针一步",
            _ when cue.Target.StartsWith("sub-left-") => cue.Target.Contains("-backward-") ? "左轮向后四分之一圈" : "左轮向前四分之一圈",
            _ when cue.Target.StartsWith("sub-right-") => cue.Target.Contains("-backward-") ? "右轮向后四分之一圈" : "右轮向前四分之一圈",
            _ => cue.Text
        };
    }
    private void Speak(string text, bool end = false)
    {
        if (audio.IsChecked == true) speech?.Say(text, end);
    }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closeComplete) return;
        if (active || running is { IsCompleted: false })
        {
            e.Cancel = true; if (closing) return; closing = true; cancellation?.Cancel();
            if (running is not null) await running;
            closeComplete = true; timer.Stop(); speech?.Dispose(); Close(); return;
        }
        timer.Stop(); speech?.Dispose(); cancellation?.Dispose(); closeComplete = true;
    }
    public static string FindProjectRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "LaboPc.sln"))
                || File.Exists(Path.Combine(directory.FullName, "launch.cmd")))
                return directory.FullName;
            directory = directory.Parent;
        }
        return AppContext.BaseDirectory;
    }
}

internal sealed class LocalSpeech : IDisposable
{
    private object? voice;
    public bool ChineseAvailable { get; private set; }
    public LocalSpeech()
    {
        try
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (type is null) return;
            voice = Activator.CreateInstance(type);
            if (voice is null) return;
            dynamic speaker = voice;
            dynamic tokens = speaker.GetVoices();
            for (var i = 0; i < (int)tokens.Count; i++)
            {
                dynamic token = tokens.Item(i);
                var language = ((string)token.GetAttribute("Language")).Split(';');
                if (!language.Any(value => value.Equals("804", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("404", StringComparison.OrdinalIgnoreCase))) continue;
                speaker.Voice = token; speaker.Rate = 2; speaker.Volume = 90; ChineseAvailable = true; break;
            }
        }
        catch { ChineseAvailable = false; }
    }
    public void Say(string text, bool end)
    {
        try
        {
            if (ChineseAvailable && voice is not null) { dynamic speaker = voice; speaker.Speak(text, 3); }
            else if (end) System.Media.SystemSounds.Exclamation.Play();
            else System.Media.SystemSounds.Beep.Play();
        }
        catch { ChineseAvailable = false; System.Media.SystemSounds.Beep.Play(); }
    }
    public void Dispose()
    {
        if (voice is null) return;
        try { dynamic speaker = voice; speaker.Speak("", 3); System.Runtime.InteropServices.Marshal.FinalReleaseComObject(voice); }
        catch { }
        voice = null;
    }
}
