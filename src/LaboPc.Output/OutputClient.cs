using System.IO.Pipes;
using System.Text.Json;
using LaboPc.Core;

namespace LaboPc.Output;

public sealed class OutputClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream pipe;
    private readonly StreamWriter writer;
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private bool disposed;

    private OutputClient(NamedPipeClientStream pipe)
    {
        this.pipe = pipe; writer = new(pipe, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
    }

    public static async Task<OutputClient> ConnectAsync(string pipeName = "LaboPc.Output", CancellationToken ct = default)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
        try { await pipe.ConnectAsync(2000, ct); return new(pipe); }
        catch { pipe.Dispose(); throw; }
    }

    public async Task SendAsync(ControlSnapshot snapshot, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var json = JsonSerializer.Serialize(snapshot); // First-use metadata/JIT must not consume the pipe I/O deadline.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(500);
        await writeGate.WaitAsync(timeout.Token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await writer.WriteLineAsync(json.AsMemory(), timeout.Token);
            await writer.FlushAsync(timeout.Token);
        }
        finally { writeGate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        await writeGate.WaitAsync();
        try { await writer.DisposeAsync(); pipe.Dispose(); }
        finally { writeGate.Release(); }
    }
}
