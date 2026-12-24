using System.IO.Pipes;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.Output;

var backendArg = Value("--backend");
var backendMode = !string.IsNullOrWhiteSpace(backendArg)
    ? backendArg.Trim().ToLowerInvariant()
    : args.Contains("--xbox360")
        ? "xbox360"
        : args.Contains("--vjoy")
            ? "vjoy"
            : "dry-run";
var isLiveBackend = backendMode is "vjoy" or "xbox360";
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
string? lastStatus = null;
var gate = isLiveBackend ? OutputSafetyGate.CreateForDriving() : new OutputSafetyGate();
var gateLock = new object();
IOutputBackend? device = null;

void TickAndWrite()
{
    OutputState state;
    string status;
    var writeNeeded = false;
    string? statusToPrint = null;
    string? traceToPrint = null;

    lock (gateLock)
    {
        state = gate.Tick(MonotonicClock.NowUs);
        status = gate.Status;
        if (lastState is null || state != lastState.Value)
        {
            device?.Write(state);
            writeNeeded = true;
            if (trace) traceToPrint = JsonSerializer.Serialize(state);
            lastState = state;
        }
        if (status != lastStatus)
        {
            statusToPrint = status;
            lastStatus = status;
        }
    }

    _ = writeNeeded;
    if (traceToPrint is not null) Console.WriteLine(traceToPrint);
    if (statusToPrint is not null) Console.WriteLine(statusToPrint);
}

try
{
    device = backendMode switch
    {
        "vjoy" => new VJoyDevice(deviceId),
        "xbox360" => new ViGEmXboxDevice(),
        "dry-run" => null,
        _ => throw new ArgumentException($"Unsupported backend '{backendMode}'. Use vjoy, xbox360, or dry-run.")
    };
    Console.WriteLine($"OutputHost started: {device?.BackendName ?? "dry-run"}, pipe={pipeName}. Ctrl+C to stop.");
    var receive = ReceiveAsync(stop.Token);
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
    try
    {
        while (await timer.WaitForNextTickAsync(stop.Token))
            TickAndWrite();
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
                    var accepted = false;
                    lock (gateLock) accepted = gate.Accept(snapshot, MonotonicClock.NowUs);
                    // Event-driven immediate write cuts average pipe-to-driver latency by ~5ms while the 10ms timer remains watchdog.
                    if (accepted) TickAndWrite();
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
