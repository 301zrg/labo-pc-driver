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
    private PedalCalibration? savedPedalCalibration;
    private static string PedalProfilePath() => Path.Combine(ProjectRoot(), "profiles", "pedal.json");

    private void LoadPedalProfile()
    {
        try
        {
            savedPedalCalibration = PedalProfileStore.Load(PedalProfilePath());
            if (savedPedalCalibration is not null)
            {
                ShowPedalDeadzones(savedPedalCalibration);
                Log(IsEnglish
                    ? FormattableString.Invariant($"Loaded saved Pedal calibration (span {savedPedalCalibration.SpanDegrees:F1}°); connect 'pedal', keep released, and click Resume Pedal.")
                    : FormattableString.Invariant($"已载入踏板两点标定，行程 {savedPedalCalibration.SpanDegrees:F1}°；连接后保持松开并点恢复。"));
            }
        }
        catch (Exception ex)
        {
            Log(Tr($"踏板配置未载入：{ex.GetBaseException().Message}，请重新标定。", $"Pedal profile not loaded: {ex.GetBaseException().Message}. Please recalibrate."));
        }
    }

    private void CapturePedalReference_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = Selected;
            if (row.Role != "pedal") throw new InvalidOperationException(Tr("请选择 pedal 角色。", "Select the 'pedal' controller row first."));
            var released = (sender as Button)?.Tag?.ToString() == "released";
            PedalCalibration? completed = null;
            lock (row.PedalGate)
            {
                if (!row.PedalWindow.TryAverage(MonotonicClock.NowUs, out var reference, out var reason))
                    throw new InvalidOperationException(reason);
                row.PedalTracker = null;
                if (released) row.PendingReleased = reference.Gravity;
                else row.PendingPressed = reference.Gravity;
                if (row.PendingReleased.HasValue && row.PendingPressed.HasValue)
                {
                    completed = CalibrationWithDeadzones(row.PendingReleased.Value, row.PendingPressed.Value);
                    row.PedalTracker = PedalAngleTracker.CreateForDriving(completed);
                    row.PendingReleased = null; row.PendingPressed = null;
                }
            }
            row.Recorder?.Label(released ? "pedal-calibration-released" : "pedal-calibration-full");
            if (completed is null)
            {
                Log(released
                    ? Tr("已记录踏板松开，请踩满并记录另一端。", "Recorded Pedal Released — now press fully and click 'Record Full Press'.")
                    : Tr("已记录踏板踩满，请松开并记录另一端。", "Recorded Pedal Full Press — now release fully and click 'Record Released'."));
                return;
            }
            savedPedalCalibration = completed;
            Log(IsEnglish
                ? FormattableString.Invariant($"Pedal two-point calibration complete (span {completed.SpanDegrees:F1}°). Release the pedal and click 'Resume Pedal'.")
                : FormattableString.Invariant($"踏板两点标定完成，角度行程 {completed.SpanDegrees:F1}°。请松开后点恢复踏板。"));
            try { PedalProfileStore.Save(PedalProfilePath(), completed); Log(Tr("标定已保存到 profiles/pedal.json。", "Saved pedal calibration to profiles/pedal.json.")); }
            catch (Exception ex) { Log(Tr($"本次标定已生效，但保存失败：{ex.GetBaseException().Message}", $"Calibration active, but failed to save: {ex.GetBaseException().Message}")); }
        }
        catch (Exception ex) { Log(Tr($"踏板标定：{ex.GetBaseException().Message}", $"Pedal calibration: {ex.GetBaseException().Message}")); }
    }

    private PedalCalibration CalibrationWithDeadzones(Vector3 released, Vector3 pressed) =>
        new(released, pressed, double.Parse(ReleasedDeadzoneBox.Text, CultureInfo.InvariantCulture) / 100,
            double.Parse(PressedDeadzoneBox.Text, CultureInfo.InvariantCulture) / 100);

    private void ShowPedalDeadzones(PedalCalibration calibration)
    {
        ReleasedDeadzoneBox.Text = (calibration.Deadzone * 100).ToString("F1", CultureInfo.InvariantCulture);
        PressedDeadzoneBox.Text = (calibration.PressedDeadzone * 100).ToString("F1", CultureInfo.InvariantCulture);
    }

    private void ApplyPedalDeadzone_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = Selected;
            if (row.Role != "pedal") throw new InvalidOperationException(Tr("请选择 pedal 角色。", "Select the 'pedal' controller row first."));
            PedalCalibration calibration;
            lock (row.PedalGate)
            {
                var current = row.PedalTracker?.Calibration ?? throw new InvalidOperationException(Tr("请先标定两端位置。", "Calibrate both Released and Full Press endpoints first."));
                calibration = CalibrationWithDeadzones(current.ReleasedGravity, current.PressedGravity);
                row.PedalTracker = PedalAngleTracker.CreateForDriving(calibration);
            }
            savedPedalCalibration = calibration;
            row.Recorder?.Label("pedal-deadzones-changed");
            Log(IsEnglish
                ? FormattableString.Invariant($"Deadzones applied: Released {calibration.Deadzone:P0}, Full {calibration.PressedDeadzone:P0}. Keep released and click 'Resume Pedal'.")
                : FormattableString.Invariant($"死区已应用：松开 {calibration.Deadzone:P0}，踩满 {calibration.PressedDeadzone:P0}。请保持松开并点恢复踏板。"));
            try { PedalProfileStore.Save(PedalProfilePath(), calibration); }
            catch (Exception ex) { Log(Tr($"死区已生效但保存失败：{ex.GetBaseException().Message}", $"Deadzones active, but failed to save: {ex.GetBaseException().Message}")); }
        }
        catch (Exception ex) { Log(Tr($"死区设置：{ex.GetBaseException().Message}。两端各允许0–10%。", $"Deadzones: {ex.GetBaseException().Message} (0–10% allowed at each end).")); }
    }

    private void ResumePedal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var row = Selected;
            if (row.Role != "pedal") throw new InvalidOperationException(Tr("请选择 pedal 角色。", "Select the 'pedal' controller row first."));
            var nowUs = MonotonicClock.NowUs;
            PedalTracking result;
            lock (row.PedalGate)
            {
                var tracker = row.PedalTracker ?? throw new InvalidOperationException(Tr("请先完成松开和踩满两点标定。", "Complete Released and Full Press calibration first."));
                if (!row.PedalWindow.TryAverage(nowUs, out var reference, out var reason))
                {
                    var latest = Volatile.Read(ref row.Latest);
                    var srcUs = Interlocked.Read(ref row.LastInputUs);
                    if (latest?.Imu.Length is > 0 && nowUs - srcUs <= 600_000)
                    {
                        var cal = row.Session.Calibration.Apply(latest.Imu[^1]);
                        if (cal.GyroDps.Length() <= 15f)
                            reference = new(cal.AccelerationG, cal.GyroDps, srcUs, latest.Timer);
                        else
                            throw new InvalidOperationException(Tr("踏板正在移动，请完全松开静止半秒后再点恢复。", "Pedal is moving — release completely for 0.5s and click Resume Pedal again."));
                    }
                    else
                    {
                        throw new InvalidOperationException(reason);
                    }
                }
                result = tracker.ResumeAtReleased(reference.Gravity, reference.Gyro, reference.SourceUs, reference.DeviceTimer);
            }
            if (!result.Valid) throw new InvalidOperationException(result.Reason);
            row.Recorder?.Label("pedal-preview-resumed");
            Log(Tr("踏板油门 (pedal) 已恢复就绪，松开为 0%、踩满为 100%。", "Foot Pedal (pedal) resumed — 0% at rest, 100% at full press."));
        }
        catch (Exception ex) { Log(Tr($"踏板恢复：{ex.GetBaseException().Message}", $"Resume Pedal: {ex.GetBaseException().Message}")); }
    }

    private void UpdatePedalView(SessionRow row)
    {
        PedalControls.Visibility = row.Role == "pedal" ? Visibility.Visible : Visibility.Collapsed;
        if (row.Role != "pedal") return;
        lock (row.PedalGate)
        {
            if (row.PedalTracker is null)
            {
                PedalPreview.Text = Tr(
                    "请保持每个端点静止至少半秒，分别记录松开与踩满位置。",
                    "Hold the pedal steady for 0.5s at each endpoint to record Released and Full Press.");
                return;
            }
            var value = row.PedalTracker.CheckFresh(MonotonicClock.NowUs);
            PedalPreview.Text = value.Valid
                ? (IsEnglish
                    ? FormattableString.Invariant($"Throttle {value.Throttle:P0}  Angle {value.Degrees:F1}° / {row.PedalTracker.Calibration.SpanDegrees:F1}°\nKeep pedal base flat on the floor")
                    : FormattableString.Invariant($"油门预览 {value.Throttle:P0}  角度 {value.Degrees:F1}° / {row.PedalTracker.Calibration.SpanDegrees:F1}°\n底座平放；标定仅对应当前安装与机构"))
                : Tr($"踏板预览已释放：{value.Reason}。保持松开后点恢复。", $"Pedal awaiting resume ({value.Reason}) — keep released and click 'Resume Pedal'.");
        }
    }
}
