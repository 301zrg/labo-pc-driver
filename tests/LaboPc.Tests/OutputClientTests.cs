using System.IO.Pipes;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.Output;
using Xunit;

namespace LaboPc.Tests;

public sealed class OutputClientTests
{
    [Fact]
    public async Task SnapshotCrossesPipeWithoutChangingSensorTimestamps()
    {
        var name = "LaboPc.Tests." + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var accepting = server.WaitForConnectionAsync(timeout.Token);
        await using var client = await OutputClient.ConnectAsync(name, timeout.Token);
        await accepting;
        using var reader = new StreamReader(server);
        var reading = reader.ReadLineAsync(timeout.Token);
        var snapshot = new ControlSnapshot(Guid.NewGuid(), 7, 1_000_000, false, 0, 0, 0,
            900_000, 800_000, 700_000, Events: [new(12, 3, 600_000)]);
        await client.SendAsync(snapshot, timeout.Token);
        var received = JsonSerializer.Deserialize<ControlSnapshot>((await reading)!);
        Assert.NotNull(received);
        Assert.Equal(snapshot.SessionId, received.SessionId); Assert.Equal(snapshot.Sequence, received.Sequence);
        Assert.Equal(snapshot.SentUs, received.SentUs);
        Assert.Equal(900_000, received.SteeringSourceUs); Assert.Equal(800_000, received.ThrottleSourceUs);
        Assert.Equal(700_000, received.BrakeSourceUs); Assert.Equal(600_000, received.Events![0].SourceUs);
    }
}
