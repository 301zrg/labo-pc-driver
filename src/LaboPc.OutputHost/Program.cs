using System.IO.Pipes;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.Output;

var useVjoy = args.Contains("--vjoy");
var pipeName = Value("--pipe") ?? "LaboPc.Output";
var deviceId = uint.Parse(Value("--device") ?? "1");
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var duration = Value("--duration");
if (duration is not null)
{
    var seconds = int.Parse(duration);
    if (seconds is < 1 or > 3600) throw new ArgumentException("duration must be 1-3600 seconds.");
    stop.CancelAfter(TimeSpan.FromSeconds(seconds));
}
var trace = args.Contains("--trace");
OutputState? lastState = null;
var gate = useVjoy ? OutputSafetyGate.CreateForDriving() : new OutputSafetyGate();
var gateLock = new object();
VJoyDevice? device = null;
try
{
    if (useVjoy) device = new(deviceId);
    Console.WriteLine($"OutputHost started: {(useVjoy ? "vJoy" : "dry-run")}, pipe={pipeName}. Ctrl+C to stop.");
    var receive = ReceiveAsync(stop.Token);
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
    string? lastStatus = null;
    try
    {
        while (await timer.WaitForNextTickAsync(stop.Token))
        {
            OutputState state; string status;
            lock (gateLock) { state = gate.Tick(MonotonicClock.NowUs); status = gate.Status; }
            device?.Write(state);
            if (trace && state != lastState) { Console.WriteLine(JsonSerializer.Serialize(state)); lastState = state; }
            if (status != lastStatus) { Console.WriteLine(status); lastStatus = status; }
        }
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    finally { stop.Cancel(); await receive; }
}
catch (Exception e) { Console.Error.WriteLine(e.GetBaseException().Message); Environment.ExitCode = 1; }
finally { device?.Dispose(); }

async Task ReceiveAsync(CancellationToken ct)
{
    while (!ct.IsCancellationRequested)
    {
        try
        {
            using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(ct);
            using var reader = new StreamReader(pipe);
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                if (line.Length > 16_384) throw new InvalidDataException("Oversized output message.");
                try
                {
                    var snapshot = JsonSerializer.Deserialize<ControlSnapshot>(line) ?? throw new InvalidDataException("Empty output message.");
                    lock (gateLock) gate.Accept(snapshot, MonotonicClock.NowUs);
                }
                catch (JsonException e) { Console.Error.WriteLine($"Invalid snapshot: {e.Message}"); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        catch (Exception e) { Console.Error.WriteLine($"Pipe error: {e.Message}"); try { await Task.Delay(100, ct).ConfigureAwait(false); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; } }
    }
}

string? Value(string key)
{
    var index = Array.IndexOf(args, key);
    if (index < 0) return null;
    if (index + 1 == args.Length) throw new ArgumentException($"Missing value for {key}");
    return args[index + 1];
}
