using LaboPc.Core;
using LaboPc.JoyCon;

namespace LaboPc.Recording;

public sealed record BatchSemanticSample(long ReceivedUs, long SourceUs, bool? Valid,
    double? Primary, double? Secondary, string Event, uint Buttons);
public sealed record BatchSensorSummary(bool AxisAnalysisRequested, bool AxisAnalysisEnabled, string AnalysisNote,
    long InputReports, double MaximumHostGapMs, int RPresses, int RReleases, int ZRPresses, int ZRReleases,
    int FullPresses, int FullReleases, int ShiftsUp, int ShiftsDown, double MaximumPrimary,
    double MinimumSecondary, double MaximumSecondary, double FinalPrimary, bool? FinalValid,
    long IrFrames, long IrFramesOver150Ms, double MaximumIrAssemblyMs, string? Fault);

/// <summary>Locked packet processing; disk writes stay outside the HID callback.</summary>
public sealed class BatchSensorCapture
{
    private readonly object gate = new();
    private readonly JoyConSession session;
    private readonly LocalTestPlan plan;
    private readonly StationaryImuWindow stationary = new();
    private readonly InputFreshnessMonitor freshness = new();
    private readonly WheelAngleTracker wheel = new();
    private readonly PedalAngleTracker? pedal;
    private readonly AuxTiltTracker? aux;
    private readonly ShiftGesture gesture = new();
    private readonly List<BatchSemanticSample> samples = [];
    private long lastUs;
    private byte lastTimer;
    private uint buttons;
    private string? fault;
    private string note = "仅采集诊断，没有启用轴判断";
    private bool analysisEnabled;
    private bool active;
    private bool full;
    private bool? finalValid;
    private double primary, secondary, maximumPrimary, minimumSecondary, maximumSecondary;
    private int rPresses, rReleases, zrPresses, zrReleases, fullPresses, fullReleases, up, down;
    private long irFrames, irOld;
    private double maximumIrAssembly;
    private IrFrame? frame;

    public BatchSensorCapture(JoyConSession session, LocalTestPlan plan, PedalCalibration? pedalCalibration, AuxTiltCalibration? auxCalibration)
    {
        this.session = session; this.plan = plan;
        if (pedalCalibration is not null) pedal = new(pedalCalibration);
        if (auxCalibration is not null) aux = new(auxCalibration);
        session.Input += OnInput; session.Infrared += OnFrame; session.Fault += OnFault;
    }
    public bool TryStationary(out StationaryReference reference, out string reason)
    {
        lock (gate)
        {
            if (plan.Id.EndsWith("-key", StringComparison.Ordinal) && (buttons & (JoyConButtons.R | JoyConButtons.ZR)) != 0)
            { reference = default; reason = "先松开钥匙R/ZR键，再保持静止"; return false; }
            return stationary.TryAverage(MonotonicClock.NowUs, out reference, out reason);
        }
    }
    public void Begin()
    {
        lock (gate)
        {
            if (!stationary.TryAverage(MonotonicClock.NowUs, out var reference, out var reason))
                throw new InvalidOperationException(reason);
            if (!session.Ready || session.LastError is not null || fault is not null)
                throw new IOException(fault ?? session.LastError ?? "手柄未就绪");
            freshness.Begin(lastUs, lastTimer);
            if (plan.AnalyzeAxes)
            {
                switch (plan.Role)
                {
                    case "wheel":
                        var w = wheel.CenterAt(reference.Gravity, reference.SourceUs, reference.Gyro.X, reference.DeviceTimer);
                        analysisEnabled = w.Valid; note = w.Reason; break;
                    case "pedal" when pedal is not null:
                        var p = pedal.ResumeAtReleased(reference.Gravity, reference.Gyro, reference.SourceUs, reference.DeviceTimer);
                        analysisEnabled = p.Valid; note = p.Reason; break;
                    case "aux" when aux is not null:
                        var a = aux.ResumeAtReleased(reference);
                        analysisEnabled = a.Valid; note = a.Reason; break;
                }
                if (!analysisEnabled) note = "旧标定未匹配本次安装，仅采集原始数据：" + note;
            }
            active = true;
        }
    }
    public string? CheckFault()
    {
        lock (gate)
        {
            if (!active) return fault ?? session.LastError;
            fault ??= freshness.Check(MonotonicClock.NowUs);
            if (analysisEnabled && fault is null)
            {
                var now = MonotonicClock.NowUs;
                if (plan.Role == "wheel" && !wheel.CheckFresh(now).Valid) fault = wheel.Current.Reason;
                if (plan.Role == "pedal" && pedal is not null && !pedal.CheckFresh(now).Valid) fault = pedal.Current.Reason;
                if (plan.Role == "aux" && aux is not null && !aux.CheckFresh(now).Valid) fault = aux.Current.Reason;
            }
            return fault ?? session.LastError;
        }
    }
    private void OnInput(InputReport report, long receivedUs)
    {
        if (!session.Ready || report.Imu.Length == 0) return;
        lock (gate)
        {
            var motion = session.Calibration.Apply(report.Imu[^1]);
            stationary.Add(motion.AccelerationG, motion.GyroDps, receivedUs, report.Timer);
            lastUs = receivedUs; lastTimer = report.Timer;
            if (!active) { buttons = report.Buttons; return; }
            freshness.Observe(receivedUs, report.Timer);
            fault ??= freshness.Check(receivedUs);
            CountButton(buttons, report.Buttons, JoyConButtons.R, ref rPresses, ref rReleases);
            CountButton(buttons, report.Buttons, JoyConButtons.ZR, ref zrPresses, ref zrReleases);
            buttons = report.Buttons;
            long sourceUs = receivedUs;
            string action = "";
            bool? valid = null;
            if (analysisEnabled && fault is null)
            {
                if (plan.Role == "wheel")
                {
                    var value = wheel.Update(motion.AccelerationG, receivedUs, motion.GyroDps.X, report.Timer);
                    valid = value.Valid; sourceUs = value.SourceUs; primary = value.RelativeDegrees; secondary = value.Steering;
                    if (!value.Valid) fault = value.Reason;
                }
                else if (plan.Role == "pedal" && pedal is not null)
                {
                    var gravity = session.Calibration.SelectPedalGravity(report.Imu, motion.AccelerationG, pedal.Calibration);
                    var value = pedal.Update(gravity, motion.GyroDps, receivedUs, report.Timer);
                    valid = value.Valid; sourceUs = value.SourceUs; primary = value.Throttle; secondary = value.Degrees;
                    if (!value.Valid) fault = value.Reason;
                }
                else if (plan.Role == "aux" && aux is not null)
                {
                    var value = aux.Update(motion.AccelerationG, motion.GyroDps, receivedUs, report.Timer);
                    valid = value.Valid; sourceUs = value.SourceUs; primary = value.Position.Brake; secondary = value.Position.Shift;
                    var shift = gesture.Update(secondary, sourceUs, value.Valid);
                    if (shift == ShiftDirection.Up) { up++; action = "up"; }
                    if (shift == ShiftDirection.Down) { down++; action = "down"; }
                    if (!value.Valid) fault = value.Reason;
                }
                finalValid = valid;
                if (valid == true)
                {
                    maximumPrimary = Math.Max(maximumPrimary, primary);
                    minimumSecondary = Math.Min(minimumSecondary, secondary);
                    maximumSecondary = Math.Max(maximumSecondary, secondary);
                    if (plan.Role != "wheel")
                    {
                        if (!full && primary >= 0.85) { full = true; fullPresses++; }
                        else if (full && primary <= 0.10) { full = false; fullReleases++; }
                    }
                }
            }
            if (samples.Count >= 250_000) { fault ??= "本项数据超过容量，已停止避免无界增长"; return; }
            samples.Add(new(receivedUs, sourceUs, valid, analysisEnabled ? primary : null,
                analysisEnabled ? secondary : null, action, report.Buttons));
        }
    }
    private static void CountButton(uint oldValue, uint newValue, uint mask, ref int presses, ref int releases)
    {
        if ((oldValue & mask) == 0 && (newValue & mask) != 0) presses++;
        if ((oldValue & mask) != 0 && (newValue & mask) == 0) releases++;
    }
    private void OnFrame(IrFrame value)
    {
        lock (gate)
        {
            frame = value;
            if (!active) return;
            irFrames++;
            var age = (value.CompletedUs - value.FirstFragmentUs) / 1000.0;
            maximumIrAssembly = Math.Max(maximumIrAssembly, age);
            if (age > 150) irOld++;
        }
    }
    private void OnFault(string reason) { lock (gate) fault ??= reason; }
    public (string Text, IrFrame? Frame) View()
    {
        lock (gate)
        {
            var age = lastUs == 0 ? -1 : (MonotonicClock.NowUs - lastUs) / 1000.0;
            var irAge = frame is null ? -1 : (MonotonicClock.NowUs - frame.FirstFragmentUs) / 1000.0;
            var irText = plan.Infrared ? $"IR帧 {irFrames}，当前首片年龄 {irAge:F0} ms（结构诊断）" : "IR关闭";
            var axisText = !analysisEnabled ? "未启用轴判断" : plan.Role switch
            {
                "wheel" => $"轮角 {primary:F1}度，转向 {secondary:F3}",
                "pedal" => $"油门 {primary:P0}",
                _ => $"刹车 {primary:P0}，左右 {secondary:F3}，升/降 {up}/{down}"
            };
            return ($"按键：{JoyConButtons.Describe(buttons, session.Identity?.Side ?? JoyConSide.Right)}\n" +
                $"输入年龄 {age:F0} ms，R {rPresses}/{rReleases}，ZR {zrPresses}/{zrReleases}\n" +
                $"{axisText}\n{irText}\n" +
                (analysisEnabled ? "使用冻结标定；逐包统计" : note), frame);
        }
    }
    public BatchSensorSummary Finish()
    {
        lock (gate)
        {
            active = false; freshness.End();
            return new(plan.AnalyzeAxes, analysisEnabled, note, freshness.Reports, freshness.MaximumGapMs,
                rPresses, rReleases, zrPresses, zrReleases, fullPresses, fullReleases, up, down,
                maximumPrimary, minimumSecondary, maximumSecondary, primary, finalValid,
                irFrames, irOld, maximumIrAssembly, fault ?? session.LastError);
        }
    }
    public BatchSemanticSample[] CopySamples() { lock (gate) return samples.ToArray(); }
    public void Detach()
    {
        session.Input -= OnInput; session.Infrared -= OnFrame; session.Fault -= OnFault;
    }
}
