using LaboPc.Core;
using LaboPc.JoyCon;

namespace LaboPc.Probe;

/// <summary>Observes candidate auxiliary controls during capture; never publishes game input.</summary>
internal sealed class AuxCapturePreview(AuxTiltCalibration calibration)
{
    private readonly object gate = new();
    private readonly StationaryImuWindow window = new();
    private readonly AuxTiltTracker tracker = new(calibration);
    private readonly ShiftGesture gesture = new();
    public AuxTiltCalibration Calibration => tracker.Calibration;
    private bool brakePressed;
    private int presses, releases, shiftsUp, shiftsDown;

    public void Add(CalibratedImu motion, long sourceUs, byte timer)
    {
        lock (gate)
        {
            window.Add(motion.AccelerationG, motion.GyroDps, sourceUs, timer);
            var value = tracker.Update(motion.AccelerationG, motion.GyroDps, sourceUs, timer);
            var shift = gesture.Update(value.Position.Shift, value.SourceUs, value.Valid);
            if (shift == ShiftDirection.Up) shiftsUp++;
            if (shift == ShiftDirection.Down) shiftsDown++;
            if (!value.Valid) return;
            if (!brakePressed && value.Position.Brake >= 0.85) { brakePressed = true; presses++; }
            if (brakePressed && value.Position.Brake <= 0.10) { brakePressed = false; releases++; }
        }
    }

    public bool Resume(out string reason)
    {
        lock (gate)
        {
            if (!window.TryAverage(MonotonicClock.NowUs, out var reference, out reason)) return false;
            var value = tracker.ResumeAtReleased(reference);
            reason = value.Reason;
            gesture.Reset();
            if (!value.Valid) return false;
            brakePressed = false; presses = releases = shiftsUp = shiftsDown = 0;
            return true;
        }
    }

    public string Status()
    {
        lock (gate)
        {
            var value = tracker.CheckFresh(MonotonicClock.NowUs);
            if (!value.Valid) gesture.Reset();
            return FormattableString.Invariant(
                $"辅助预览 {(value.Valid ? "有效" : "无效")} | 刹车 {value.Position.Brake:P0} | 左右 {value.Position.Shift:F2} | 前后 {value.Position.ForwardDegrees:F1}° | 踩/放 {presses}/{releases} | 升/降 {shiftsUp}/{shiftsDown} | {value.Reason}");
        }
    }
}
