using System.Numerics;

namespace LaboPc.Core;

public readonly record struct StationaryReference(Vector3 Gravity, Vector3 Gyro, long SourceUs, byte DeviceTimer);

/// <summary>Collects a real, stationary sensor interval rather than calibrating from one noisy packet.</summary>
public sealed class StationaryImuWindow
{
    private readonly Queue<StationaryReference> samples = [];
    private long lastSourceUs;
    private byte? lastTimer;

    public void Add(Vector3 gravity, Vector3 gyro, long sourceUs, byte deviceTimer)
    {
        if (sourceUs <= 0) return;
        var step = lastTimer.HasValue ? (deviceTimer - lastTimer.Value + 256) & 255 : 1;
        if (sourceUs <= lastSourceUs || sourceUs - lastSourceUs > 150_000 || step > 30)
            samples.Clear();
        if (step == 0) return; // A repeated sensor report is not another observation.
        lastTimer = deviceTimer; lastSourceUs = sourceUs;
        samples.Enqueue(new(gravity, gyro, sourceUs, deviceTimer));
        while (samples.Count > 0 && sourceUs - samples.Peek().SourceUs > 750_000) samples.Dequeue();
    }

    public bool TryAverage(long nowUs, out StationaryReference reference, out string reason)
    {
        reference = default;
        reason = "保持静止至少半秒后再标定";
        if (samples.Count < 20 || lastSourceUs - samples.Peek().SourceUs < 500_000) return false;
        if (nowUs < lastSourceUs || nowUs - lastSourceUs > 150_000) { reason = "传感器数据已过期"; return false; }
        var gravity = Vector3.Zero; var gyro = Vector3.Zero;
        foreach (var sample in samples)
        {
            var g = sample.Gravity; var w = sample.Gyro;
            if (!Finite(g) || !Finite(w) || g.Length() is < 0.8f or > 1.2f || w.Length() > 8)
            { reason = "正在运动或重力不稳定，请固定底座并静止"; return false; }
            gravity += g; gyro += w;
        }
        gravity /= samples.Count; gyro /= samples.Count;
        if (samples.Any(sample => Vector3.Distance(sample.Gravity, gravity) > 0.025f))
        { reason = "姿态仍在变化，请保持静止"; return false; }
        reference = new(gravity, gyro, lastSourceUs, lastTimer!.Value);
        reason = "stationary interval"; return true;
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
