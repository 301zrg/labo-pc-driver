using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using LaboPc.JoyCon;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class SessionTests
{
    private static JoyConDevice FakeDevice => new("fake-only", JoyConSide.Right, "Synthetic Joy-Con", 368, 49);

    [Fact]
    public async Task SessionHandlesInterleavedReportsWithoutCompetingReaders()
    {
        using var transport = new FakeTransport();
        await using var session = new JoyConSession(FakeDevice, transport);
        await session.InitializeAsync();
        Assert.True(session.Ready); Assert.Equal("factory", session.Calibration.Source);
        Assert.Equal(JoyConSide.Right, session.Identity!.Side);
        Assert.Contains(transport.Written, packet => packet[10] == 0x41 && packet[11..15].SequenceEqual(new byte[] { 3, 0, 1, 1 }));
        var counter = transport.Written.ToArray();
        for (var i = 0; i < counter.Length; i++) Assert.Equal((byte)(i & 15), counter[i][1]);
        Assert.Equal(1, transport.Readers);
    }

    [Fact]
    public async Task RecorderAndReplayPreserveReportsLabelsAndIrFrames()
    {
        using var scratch = new ScratchDirectory(); using var transport = new FakeTransport();
        await using var session = new JoyConSession(FakeDevice, transport);
        var recorder = new SessionRecorder(scratch.Path, "wheel", session);
        await session.InitializeAsync(new());
        var completed = new TaskCompletionSource<IrFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Infrared += frame => completed.TrySetResult(frame);
        recorder.LabelAt("test,label with \"quotes\"", 123456);
        for (byte i = 0; i < 4; i++) transport.Inject(ProtocolTests.Fragment(i, (byte)(i + 1)));
        var frame = await completed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1200, frame.Pixels.Length);
        await session.DisposeAsync();
        await recorder.DisposeAsync();
        var raw = RawReplay.Read(System.IO.Path.Combine(recorder.DirectoryPath, "hid.bin")).ToArray();
        Assert.Contains(raw, item => !item.Output && item.Data[0] == 0x31 && item.Data[49] == 3);
        Assert.Contains(raw, item => item.Output && item.Data[0] == 0x11 && item.Data[10] == 3);
        using var manifest = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(recorder.DirectoryPath, "manifest.json")));
        Assert.True(manifest.RootElement.GetProperty("complete").GetBoolean());
        Assert.Equal(1, manifest.RootElement.GetProperty("FrameCount").GetInt64());
        Assert.Contains("123456,\"test,label with \"\"quotes\"\"\"", File.ReadAllText(System.IO.Path.Combine(recorder.DirectoryPath, "actions.csv")));
        var timings = File.ReadLines(System.IO.Path.Combine(recorder.DirectoryPath, "transport-timing.csv"))
            .Skip(1).Select(line => line.Split(',')).ToArray();
        Assert.NotEmpty(timings);
        foreach (var timing in timings)
        {
            var startedUs = long.Parse(timing[0]); var returnedUs = long.Parse(timing[1]);
            var dispatchedUs = long.Parse(timing[2]);
            Assert.True(startedUs > 0 && startedUs <= returnedUs && returnedUs <= dispatchedUs);
        }
        var timedFrame = Assert.Single(timings, timing =>
            timing[1] == frame.CompletedUs.ToString() && timing[4] == "31");
        Assert.Equal("False", timedFrame[6]);
        Assert.Single(Directory.GetFiles(System.IO.Path.Combine(recorder.DirectoryPath, "ir"), "*.pgm"));
        Assert.NotNull(RawReplay.Summarize(System.IO.Path.Combine(recorder.DirectoryPath, "hid.bin"), JoyConSide.Right, new()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ReplayRejectsUnsupportedTruncatedAndOversizedRecords(int kind)
    {
        using var scratch = new ScratchDirectory(); var path = System.IO.Path.Combine(scratch.Path, "invalid.bin");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write(Encoding.ASCII.GetBytes(kind == 0 ? "INVALID!" : "LABORAW1"));
            if (kind == 1) writer.Write((byte)1);
            if (kind == 2) { writer.Write(1L); writer.Write(false); writer.Write(1025); }
        }
        Assert.Throws<InvalidDataException>(() => RawReplay.Read(path).ToArray());
    }

    private sealed class FakeTransport : IJoyConTransport
    {
        private readonly BlockingCollection<byte[]> incoming = new();
        public ConcurrentQueue<byte[]> Written { get; } = new();
        private int readerThread; public int Readers { get; private set; }
        private byte mode = 1; private bool disposed;
        public void Inject(byte[] data) => incoming.Add(data);
        public int Read(byte[] buffer)
        {
            var thread = Environment.CurrentManagedThreadId;
            if (readerThread != thread) { readerThread = thread; Readers++; }
            if (!incoming.TryTake(out var packet, 150)) throw new TimeoutException();
            packet.CopyTo(buffer, 0); return packet.Length;
        }
        public void Write(byte[] buffer)
        {
            Written.Enqueue((byte[])buffer.Clone());
            if (buffer[0] == 0x11)
            {
                if (buffer[10] != 1) return;
                var status = new byte[368]; status[0] = 0x31; status[49] = 1; status[56] = mode;
                BinaryPrimitives.WriteUInt16LittleEndian(status.AsSpan(52), 5);
                BinaryPrimitives.WriteUInt16LittleEndian(status.AsSpan(54), 18);
                Inject(status); return;
            }
            if (buffer[0] != 1) return;
            var reply = new byte[49]; reply[0] = 0x21; reply[13] = 0x80; reply[14] = buffer[10];
            if (buffer[10] == 2) { reply[15] = 4; reply[16] = 1; reply[17] = 2; }
            if (buffer[10] == 0x10)
            {
                buffer.AsSpan(11, 5).CopyTo(reply.AsSpan(15));
                var address = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(11));
                if (address == 0x6020) ProtocolTests.CalibrationBytes().CopyTo(reply, 20);
            }
            if (buffer[10] == 0x21)
            {
                reply[13] = 0xA0; reply[14] = 0x20;
                if (buffer[11] == 0x21) { mode = buffer[13]; reply[15] = 1; reply[22] = 1; }
                else reply[15] = buffer[12] == 1 ? (byte)0x0B : (byte)0x23;
            }
            var motion = new byte[49]; motion[0] = 0x30; Inject(motion);
            var unrelated = new byte[15]; unrelated[0] = 0x21; unrelated[13] = 0x80; unrelated[14] = 0x7F;
            Inject(unrelated); Inject(reply);
        }
        public void Dispose() { if (disposed) return; disposed = true; incoming.Dispose(); }
    }

    private sealed class ScratchDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LaboPc.Tests-" + Guid.NewGuid().ToString("N"));
        public ScratchDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            var full = System.IO.Path.GetFullPath(Path);
            if (!full.StartsWith(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected temporary path.");
            Directory.Delete(full, recursive: true);
        }
    }
}
