using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using LaboPc.Core;
using LaboPc.JoyCon;

namespace LaboPc.Recording;

public sealed class SessionRecorder : IAsyncDisposable
{
    private abstract record Item;
    private sealed record RawItem(RawReport Report) : Item;
    private sealed record TimingItem(TransportTiming Timing) : Item;
    private sealed record InputItem(InputReport Report, long TimeUs, ImuCalibration Calibration) : Item;
    private sealed record FrameItem(IrFrame Frame) : Item;
    private sealed record LabelItem(long TimeUs, string Label) : Item;
    private readonly JoyConSession session;
    private readonly string role;
    private readonly Channel<Item> queue = Channel.CreateBounded<Item>(new BoundedChannelOptions(4096)
        { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    private readonly Task writer;
    private readonly long startUs = MonotonicClock.NowUs;
    private volatile bool disposed;
    public string DirectoryPath { get; }
    public string? Error { get; private set; }
    public long RawCount { get; private set; }
    public long FrameCount { get; private set; }

    public SessionRecorder(string root, string role, JoyConSession session)
    {
        if (role is not ("wheel" or "pedal" or "aux" or "probe")) throw new ArgumentException("Invalid recording role.");
        this.role = role; this.session = session;
        DirectoryPath = Path.Combine(Path.GetFullPath(root), $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{role}-{Guid.NewGuid().ToString("N")[..6]}");
        Directory.CreateDirectory(Path.Combine(DirectoryPath, "ir"));
        writer = Task.Run(WriteLoopAsync);
        session.Raw += OnRaw; session.Input += OnInput; session.Infrared += OnFrame; session.Timing += OnTiming;
        WriteManifest(false);
    }

    public void Label(string label) => LabelAt(label, MonotonicClock.NowUs);
    public void LabelAt(string label, long timestampUs)
    {
        label = label.Trim();
        if (label.Length is < 1 or > 200) throw new ArgumentException("Action label must contain 1–200 characters.");
        if (timestampUs <= 0) throw new ArgumentOutOfRangeException(nameof(timestampUs));
        Enqueue(new LabelItem(timestampUs, label));
    }
    private void OnRaw(RawReport raw) => Enqueue(new RawItem(raw));
    private void OnTiming(TransportTiming timing) => Enqueue(new TimingItem(timing));
    private void OnInput(InputReport input, long time) => Enqueue(new InputItem(input, time, session.Calibration));
    private void OnFrame(IrFrame frame) => Enqueue(new FrameItem(frame));
    private void Enqueue(Item item)
    {
        if (disposed) return;
        if (Error is not null) throw new IOException(Error);
        if (!queue.Writer.TryWrite(item)) throw new IOException("Recording queue is full; capture stopped to avoid silently losing evidence.");
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            using var rawFile = new BinaryWriter(File.Create(Path.Combine(DirectoryPath, "hid.bin")));
            using var imu = new StreamWriter(Path.Combine(DirectoryPath, "imu.csv"), false, new UTF8Encoding(false));
            using var input = new StreamWriter(Path.Combine(DirectoryPath, "input.csv"), false, new UTF8Encoding(false));
            using var timings = new StreamWriter(Path.Combine(DirectoryPath, "transport-timing.csv"), false, new UTF8Encoding(false));
            using var frames = new StreamWriter(Path.Combine(DirectoryPath, "frames.csv"), false, new UTF8Encoding(false));
            using var actions = new StreamWriter(Path.Combine(DirectoryPath, "actions.csv"), false, new UTF8Encoding(false)) { AutoFlush = true };
            rawFile.Write(Encoding.ASCII.GetBytes("LABORAW1"));
            imu.WriteLine("received_us,device_timer,sample_index,sample_relative_ms,ax_raw,ay_raw,az_raw,gx_raw,gy_raw,gz_raw,ax_g,ay_g,az_g,gx_dps,gy_dps,gz_dps,calibration");
            input.WriteLine("received_us,report_id,device_timer,battery_level,charging,buttons_hex,stick_x_raw,stick_y_raw");
            frames.WriteLine("sequence,first_fragment_us,completed_us,assembly_ms,width,height,file");
            actions.WriteLine("time_us,label");
            timings.WriteLine("read_started_us,read_completed_us,dispatch_completed_us,report_length,report_id,device_timer,timed_out");
            await foreach (var item in queue.Reader.ReadAllAsync())
            {
                switch (item)
                {
                    case RawItem r:
                        rawFile.Write(r.Report.ReceivedUs); rawFile.Write(r.Report.Output);
                        rawFile.Write(r.Report.Data.Length); rawFile.Write(r.Report.Data); RawCount++;
                        break;
                    case InputItem r:
                        input.WriteLine(FormattableString.Invariant($"{r.TimeUs},{r.Report.Id:X2},{r.Report.Timer},{r.Report.BatteryLevel},{r.Report.Charging},{r.Report.Buttons:X6},{r.Report.StickX},{r.Report.StickY}"));
                        for (var i = 0; i < r.Report.Imu.Length; i++)
                        {
                            var s = r.Report.Imu[i]; var c = r.Calibration.Apply(s);
                            imu.WriteLine(FormattableString.Invariant($"{r.TimeUs},{r.Report.Timer},{i},{(i - 2) * 5},{s.Ax},{s.Ay},{s.Az},{s.Gx},{s.Gy},{s.Gz},{c.AccelerationG.X:R},{c.AccelerationG.Y:R},{c.AccelerationG.Z:R},{c.GyroDps.X:R},{c.GyroDps.Y:R},{c.GyroDps.Z:R},{r.Calibration.Source}"));
                        }
                        break;
                    case TimingItem t:
                        var timing = t.Timing;
                        timings.WriteLine(FormattableString.Invariant($"{timing.ReadStartedUs},{timing.ReadCompletedUs},{timing.DispatchCompletedUs},{timing.ReportLength},{timing.ReportId:X2},{timing.DeviceTimer},{timing.TimedOut}"));
                        break;
                    case FrameItem f:
                        var name = $"ir/{f.Frame.Sequence:D8}.pgm";
                        SavePgm(Path.Combine(DirectoryPath, name), f.Frame);
                        frames.WriteLine(FormattableString.Invariant($"{f.Frame.Sequence},{f.Frame.FirstFragmentUs},{f.Frame.CompletedUs},{(f.Frame.CompletedUs - f.Frame.FirstFragmentUs) / 1000.0:R},{f.Frame.Width},{f.Frame.Height},{name}"));
                        FrameCount++;
                        break;
                    case LabelItem l:
                        actions.WriteLine($"{l.TimeUs},{Csv(l.Label)}");
                        break;
                }
            }
        }
        catch (Exception e) { Error = $"Recording writer failed: {e.Message}"; queue.Writer.TryComplete(e); }
    }

    private void WriteManifest(bool complete)
    {
        var manifest = new
        {
            format = "labo-recording-v1", role, createdAt = DateTimeOffset.Now, startUs,
            timestamp = "Windows performance counter in microseconds; not UTC and not sensor exposure time",
            imuSampleTime = "Relative -10/-5/0 ms describes nominal packet sample order; wireless latency is unknown",
            transportTiming = "transport-timing.csv records host Read start/return and callback completion; not radio delivery or sensor exposure time",
            readerScheduling = "dedicated long-running task on default scheduler",
            appVersion = typeof(SessionRecorder).Assembly.GetName().Version?.ToString(), os = Environment.OSVersion.ToString(),
            identity = session.Identity, ir = session.InfraredSettings,
            calibration = new { session.Calibration.Source, accelerationScale = Vector(session.Calibration.AccelerationScale),
                gyroOffset = Vector(session.Calibration.GyroOffset), gyroScale = Vector(session.Calibration.GyroScale) },
            complete, RawCount, FrameCount, error = Error, sessionError = session.LastError,
            droppedIrFrames = session.DroppedIrFrames, duplicateIrFragments = session.DuplicateIrFragments
        };
        File.WriteAllText(Path.Combine(DirectoryPath, "manifest.json"), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }
    private static float[] Vector(System.Numerics.Vector3 v) => [v.X, v.Y, v.Z];
    private static string Csv(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
    public static void SavePgm(string path, IrFrame frame)
    {
        using var file = File.Create(path);
        file.Write(Encoding.ASCII.GetBytes($"P5\n{frame.Width} {frame.Height}\n255\n"));
        file.Write(frame.Pixels);
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        session.Raw -= OnRaw; session.Input -= OnInput; session.Infrared -= OnFrame; session.Timing -= OnTiming;
        queue.Writer.TryComplete();
        await writer;
        WriteManifest(Error is null);
        if (Error is not null) throw new IOException(Error);
    }
}
