using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using LaboPc.Core;
using LaboPc.Recording;

namespace LaboPc.Desktop;

public partial class MainWindow
{
    private AuxTiltCalibration? savedAuxCalibration;
    private static string AuxProfilePath() => Path.Combine(ProjectRoot(), "profiles", "aux-plane-candidate.json");
    private static string AuxWideZeroProfilePath() => Path.Combine(ProjectRoot(), "profiles", "aux-plane-wide-zero-candidate-20261006.json");
    private static readonly (string Key, string ZhName, string EnName)[] AuxReferences =
    [
        ("center", "设计中心", "Center"),
        ("released", "自然松开", "Released"),
        ("forward", "前推满", "Full Fwd"),
        ("left", "左端", "Left"),
        ("right", "右端", "Right")
    ];

    private void LoadAuxProfile()
    {
        try
        {
            var preferred = File.Exists(AuxWideZeroProfilePath()) ? AuxWideZeroProfilePath() : AuxProfilePath();
            savedAuxCalibration = AuxProfileStore.Load(preferred) ?? AuxProfileStore.Load(AuxProfilePath());
            if (savedAuxCalibration is null) return;
            ShowAuxDeadzones(savedAuxCalibration);
            Log(IsEnglish
                ? FormattableString.Invariant($"Loaded Plane calibration ({Path.GetFileName(preferred)}), fwd span {savedAuxCalibration.ForwardSpanDegrees:F1}°, start DZ {savedAuxCalibration.BrakeDeadzone:P0}.")
                : FormattableString.Invariant($"已载入飞机辅助标定 ({Path.GetFileName(preferred)})，前推 {savedAuxCalibration.ForwardSpanDegrees:F1}°，零区 {savedAuxCalibration.BrakeDeadzone:P0}。"));
        }
        catch (Exception ex) { Log(Tr($"辅助候选档未载入：{ex.GetBaseException().Message}。", $"Plane calibration not loaded: {ex.GetBaseException().Message}.")); }
    }

    private void LoadWideZeroAuxPreset_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var preset = AuxProfileStore.Load(AuxWideZeroProfilePath())
                ?? throw new FileNotFoundException(Tr("未找到 profiles/aux-plane-wide-zero-candidate-20261006.json。", "profiles/aux-plane-wide-zero-candidate-20261006.json not found."));
            savedAuxCalibration = preset;
            ShowAuxDeadzones(preset);
            var auxRow = rows.FirstOrDefault(r => r.Role == "aux");
            if (auxRow is not null)
                lock (auxRow.AuxGate) { auxRow.AuxTracker = AuxTiltTracker.CreateForDriving(preset); auxRow.AuxGesture.Reset(); }
            Log(Tr(
                "已载入防误刹宽零区预设（40%起始死区 + 居中前推接通保护）。请保持飞机摇杆自然松开并点击“恢复辅助预览”。",
                "Loaded Wide-Zero preset (40% start deadzone + shift-onset filter). Keep Plane Stick naturally released and click 'Resume Plane Preview'."));
        }
        catch (Exception ex) { Log(Tr($"载入预设：{ex.GetBaseException().Message}", $"Load preset: {ex.GetBaseException().Message}")); }
    }

    private void RoleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IrEnabled is null || RolePicker.SelectedItem is not ComboBoxItem item) return;
        var r = item.Content?.ToString();
        if (r is "pedal" or "aux") IrEnabled.IsChecked = false;
        else if (r == "wheel") IrEnabled.IsChecked = true;
    }

    private void ResetAuxCalibration_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = SelectedAux();
            lock (row.AuxGate)
            {
                row.AuxTracker = null; row.AuxPending.Clear(); row.AuxGesture.Reset();
                row.AuxShiftsUp = row.AuxShiftsDown = 0;
            }
            row.Recorder?.Label("aux-new-calibration");
            Log(Tr(
                "辅助新标定：固定底座，分别静止记录设计中心、自然松开、前推满、左端和右端。",
                "Started new Plane Stick calibration: hold base steady and record Center, Released, Full Fwd, Left, and Right."));
        }
        catch (Exception ex) { Log(Tr($"辅助标定：{ex.GetBaseException().Message}", $"Plane calibration: {ex.GetBaseException().Message}")); }
    }

    private void CaptureAuxReference_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = SelectedAux();
            var key = (sender as Button)?.Tag?.ToString() ?? "";
            var refDef = AuxReferences.FirstOrDefault(r => r.Key == key);
            if (refDef.Key is null) throw new InvalidOperationException(Tr("未知辅助参考。", "Unknown Plane reference point."));
            AuxTiltCalibration? completed = null;
            lock (row.AuxGate)
            {
                if (!row.AuxWindow.TryAverage(MonotonicClock.NowUs, out var reference, out var reason))
                    throw new InvalidOperationException(reason);
                row.AuxTracker = null; row.AuxGesture.Reset();
                row.AuxPending[key] = reference.Gravity;
                if (AuxReferences.All(r => row.AuxPending.ContainsKey(r.Key)))
                {
                    var p = row.AuxPending;
                    completed = AuxCalibrationWithDeadzones(p["center"], p["forward"], p["left"], p["right"], p["released"]);
                    row.AuxTracker = AuxTiltTracker.CreateForDriving(completed); row.AuxPending.Clear();
                    row.AuxShiftsUp = row.AuxShiftsDown = 0;
                }
            }
            row.Recorder?.Label("aux-calibration-" + key);
            Log(Tr($"已记录辅助{refDef.ZhName}。", $"Recorded Plane reference: {refDef.EnName}."));
            if (completed is null) return;
            savedAuxCalibration = completed;
            Log(IsEnglish
                ? FormattableString.Invariant($"Plane 5-point calibration complete (fwd {completed.ForwardSpanDegrees:F1}°; L/R fwd proj {completed.LeftForwardDegrees:F1}° / {completed.RightForwardDegrees:F1}°). Keep released and click Resume.")
                : FormattableString.Invariant($"辅助候选标定完成，前推 {completed.ForwardSpanDegrees:F1}°；左/右前后投影 {completed.LeftForwardDegrees:F1}° / {completed.RightForwardDegrees:F1}°。保持自然松开后恢复预览。"));
            try { AuxProfileStore.Save(AuxProfilePath(), completed); Log(Tr("辅助候选档已保存。", "Saved Plane calibration to profiles/aux-plane-candidate.json.")); }
            catch (Exception ex) { Log(Tr($"辅助标定已载入，但保存失败：{ex.GetBaseException().Message}", $"Plane calibration active, but save failed: {ex.GetBaseException().Message}")); }
        }
        catch (Exception ex) { Log(Tr($"辅助标定：{ex.GetBaseException().Message}", $"Plane calibration: {ex.GetBaseException().Message}")); }
    }

    private AuxTiltCalibration AuxCalibrationWithDeadzones(Vector3 center, Vector3 forward, Vector3 left,
        Vector3 right, Vector3 released) => new(center, forward, left, right, released,
            double.Parse(AuxBrakeDeadzoneBox.Text, CultureInfo.InvariantCulture) / 100,
            double.Parse(AuxFullDeadzoneBox.Text, CultureInfo.InvariantCulture) / 100,
            double.Parse(AuxOvertravelBox.Text, CultureInfo.InvariantCulture),
            double.Parse(AuxLateralOvertravelBox.Text, CultureInfo.InvariantCulture), AuxBrakeFilterBox.IsChecked == true);

    private void ShowAuxDeadzones(AuxTiltCalibration calibration)
    {
        AuxBrakeDeadzoneBox.Text = (calibration.BrakeDeadzone * 100).ToString("F1", CultureInfo.InvariantCulture);
        AuxFullDeadzoneBox.Text = (calibration.FullBrakeDeadzone * 100).ToString("F1", CultureInfo.InvariantCulture);
        AuxOvertravelBox.Text = calibration.ForwardOvertravelDegrees.ToString("F1", CultureInfo.InvariantCulture);
        AuxLateralOvertravelBox.Text = calibration.LateralOvertravelDegrees.ToString("F1", CultureInfo.InvariantCulture);
        AuxBrakeFilterBox.IsChecked = calibration.FilterBrakeOnset;
    }

    private void ApplyAuxDeadzone_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = SelectedAux();
            AuxTiltCalibration calibration;
            lock (row.AuxGate)
            {
                var old = row.AuxTracker?.Calibration ?? throw new InvalidOperationException(Tr("先载入或完成五参考标定。", "Load or complete 5-point Plane calibration first."));
                calibration = AuxCalibrationWithDeadzones(old.CenterGravity, old.ForwardGravity, old.LeftGravity,
                    old.RightGravity, old.ReleasedGravity);
                row.AuxTracker = AuxTiltTracker.CreateForDriving(calibration); row.AuxGesture.Reset();
                row.AuxShiftsUp = row.AuxShiftsDown = 0;
            }
            savedAuxCalibration = calibration;
            row.Recorder?.Label("aux-deadzones-changed");
            Log(Tr("辅助死区、行程余量与刹车起始过滤已应用；保持自然松开后恢复预览。", "Plane deadzones & margins applied; keep released and click Resume."));
            try { AuxProfileStore.Save(AuxProfilePath(), calibration); }
            catch (Exception ex) { Log(Tr($"辅助死区已载入，但保存失败：{ex.GetBaseException().Message}", $"Plane settings active, but save failed: {ex.GetBaseException().Message}")); }
        }
        catch (Exception ex)
        {
            Log(Tr(
                $"辅助死区：{ex.GetBaseException().Message}。起始允许0–50%，满量允许0–10%，前推/左右行程余量允许0–20°。",
                $"Plane settings: {ex.GetBaseException().Message} (Start DZ 0–50%, Full DZ 0–10%, margins 0–20°)."));
        }
    }

    private void ResumeAux_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = SelectedAux();
            var nowUs = MonotonicClock.NowUs;
            AuxTracking result;
            lock (row.AuxGate)
            {
                var tracker = row.AuxTracker
                    ?? (savedAuxCalibration is not null ? (row.AuxTracker = AuxTiltTracker.CreateForDriving(savedAuxCalibration)) : null)
                    ?? throw new InvalidOperationException(Tr("未找到辅助标定档 profiles/aux-plane-candidate.json。", "Plane calibration profile not found — click 'New Calib' to record 5 endpoints."));

                StationaryReference reference;
                if (!row.AuxWindow.TryAverage(nowUs, out reference, out var reason))
                {
                    var latest = Volatile.Read(ref row.Latest);
                    var srcUs = Interlocked.Read(ref row.LastInputUs);
                    if (latest?.Imu.Length is > 0 && nowUs - srcUs <= 600_000)
                    {
                        var cal = row.Session.Calibration.Apply(latest.Imu[^1]);
                        if (cal.GyroDps.Length() <= 20f && AuxTiltCalibration.GravityValid(cal.AccelerationG))
                            reference = new(cal.AccelerationG, cal.GyroDps, srcUs, latest.Timer);
                        else
                            throw new InvalidOperationException(Tr("飞机摇杆正在晃动，请自然松开静止半秒后再点恢复。", "Plane Stick is moving — let it rest naturally for 0.5s and try again."));
                    }
                    else
                    {
                        throw new InvalidOperationException(Tr($"{reason}（请按一下飞机右手柄任意键唤醒）", $"{reason} (press any button on the Plane Right Joy-Con to wake it)"));
                    }
                }

                result = tracker.ResumeForDriving(reference, drivingAggregator.Profile.InvertAuxShiftDirections);
                row.AuxTriggerDecoder.CalibrateRest();
                row.AuxGesture.Reset();
                if (result.Valid) row.AuxShiftsUp = row.AuxShiftsDown = 0;
                row.PendingAuxShift = null;
                row.PendingAuxTriggerPulse = false;
            }
            if (!result.Valid) throw new InvalidOperationException(AuxReason(result.Reason, IsEnglish));
            row.Recorder?.Label("aux-preview-resumed");
            Log(Tr(
                "飞机摇杆与前扳机 (aux) 已恢复就绪！（已自动适配纸板前倾静止位：轻拨右升挡/左降挡，扣前扳机升降提升桥）",
                "Plane Stick & Front Trigger (aux) resumed! (Sag-compensated rest active: tilt right/left to shift, pull trigger for Lift Axle)"));
        }
        catch (Exception ex) { Log(Tr($"辅助恢复失败：{ex.GetBaseException().Message}", $"Resume Plane failed: {ex.GetBaseException().Message}")); }
    }

    private SessionRow SelectedAux()
    {
        var row = Selected;
        if (row.Role != "aux") throw new InvalidOperationException(Tr("请选择aux角色的右手柄。", "Select the 'aux' controller row first."));
        return row;
    }

    private void AuxShiftInvert_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || suppressProfileEvents) return;
        SyncProfileFromUi();
        var auxRow = rows.FirstOrDefault(r => r.Role == "aux");
        if (auxRow is not null)
        {
            lock (auxRow.AuxGate)
            {
                if (auxRow.AuxTracker is { Current.Valid: true } trk)
                {
                    var latest = Volatile.Read(ref auxRow.Latest);
                    var srcUs = Interlocked.Read(ref auxRow.LastInputUs);
                    if (latest?.Imu.Length is > 0)
                    {
                        var cal = auxRow.Session.Calibration.Apply(latest.Imu[^1]);
                        if (cal.GyroDps.Length() <= 20f && AuxTiltCalibration.GravityValid(cal.AccelerationG))
                        {
                            trk.ResumeForDriving(new StationaryReference(cal.AccelerationG, cal.GyroDps, srcUs, latest.Timer),
                                drivingAggregator.Profile.InvertAuxShiftDirections);
                            auxRow.AuxGesture.Reset();
                        }
                    }
                }
            }
        }
        Log(drivingAggregator.Profile.InvertAuxShiftDirections
            ? Tr("已对调飞机左右换挡方向（适配钥匙反面插入）。", "Inverted Plane Left/Right shift directions (for reversed key insertion).")
            : Tr("已恢复飞机标准左右换挡方向（向右拨升挡 / 向左拨降挡）。", "Restored standard Plane shift directions (tilt right = Up, tilt left = Down)."));
    }

    private void UpdateAuxView(SessionRow row)
    {
        AuxControls.Visibility = row.Role == "aux" ? Visibility.Visible : Visibility.Collapsed;
        if (row.Role != "aux") return;
        lock (row.AuxGate)
        {
            var sep = IsEnglish ? ", " : "、";
            AuxReferenceProgress.Text = row.AuxPending.Count > 0
                ? Tr("参考进度：", "Progress: ") + string.Join(sep, AuxReferences.Select(r => (IsEnglish ? r.EnName : r.ZhName) + (row.AuxPending.ContainsKey(r.Key) ? "✓" : "…")))
                : row.AuxTracker is null
                    ? Tr("请静止记录五个参考位置。设计中心与自然松开分别记录。", "Hold steady to record all 5 reference poses (Center & Released recorded separately).")
                    : Tr("已载入候选标定（支持纸板自然前倾自适应）。", "Plane calibration loaded (forward-sag compensation active).");
            if (row.AuxTracker is null)
            {
                AuxPreview.Text = Tr("等待五参考候选标定。", "Awaiting 5-point Plane Stick calibration.");
                return;
            }
            var nowUs = MonotonicClock.NowUs;
            var value = row.AuxTracker.CheckFresh(nowUs);
            var trig = row.AuxTriggerDecoder.CheckFresh(nowUs);
            if (!value.Valid) row.AuxGesture.Reset();
            var trigText = trig.ReferenceLocked
                ? (IsEnglish
                    ? FormattableString.Invariant($"{(trig.TriggerActive ? "[PULLED]" : "Released")} (disp {trig.DisplacementPx:F1}px / area {trig.TriggerArea:F0}px / {row.AuxTriggerCount}x)")
                    : FormattableString.Invariant($"{(trig.TriggerActive ? "【扣下触发】" : "松开")} (偏移 {trig.DisplacementPx:F1}px / 面积 {trig.TriggerArea:F0}px / 累计 {row.AuxTriggerCount} 次)"))
                : Tr("等待底座聚类基准", "Awaiting T-reference lock");
            AuxPreview.Text = value.Valid
                ? (IsEnglish
                    ? FormattableString.Invariant($"Brake {value.Position.Brake:P0}  Roll Shift {value.Position.Shift:+0.00;-0.00;0.00} (±0.38 trigger)\nFwd Pitch {value.Position.ForwardDegrees:F1}°  Lateral Roll {value.Position.LateralDegrees:F1}°\nShifts: Up {row.AuxShiftsUp} / Down {row.AuxShiftsDown}   Front Trigger: {trigText}")
                    : FormattableString.Invariant($"刹车 {value.Position.Brake:P0}  左右换挡量 {value.Position.Shift:+0.00;-0.00;0.00} (±0.38触发)\n前后相对角 {value.Position.ForwardDegrees:F1}°  左右横滚角 {value.Position.LateralDegrees:F1}°\n换挡累计：升 {row.AuxShiftsUp} / 降 {row.AuxShiftsDown}   前扳机(射击键)：{trigText}"))
                : Tr($"辅助预览已释放：{AuxReason(value.Reason, false)}。保持自然松开后恢复。", $"Plane preview paused ({AuxReason(value.Reason, true)}) — keep naturally released and click Resume.");
        }
    }

    private static string AuxReason(string reason, bool english)
    {
        if (english) return reason;
        return reason switch
        {
            var r when r.Contains("sample gap") => "接收时间不连续或间隔超过150 ms",
            var r when r.Contains("timer gap") => "传感器时间不连续",
            var r when r.Contains("timer stopped") => "传感器数据停更",
            var r when r.Contains("expired") => "输入已过期",
            var r when r.Contains("gravity unavailable") => "重力信号暂不可用",
            var r when r.Contains("outside calibrated") => "姿态超出标定范围",
            var r when r.Contains("natural released") => "请回到已标定的自然松开位置",
            var r when r.Contains("resume required") => "请保持自然松开后恢复预览",
            _ => reason
        };
    }
}
