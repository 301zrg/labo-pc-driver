using System.Buffers.Binary;
using LaboPc.Core;

namespace LaboPc.JoyCon;

public sealed class JoyConSession : IAsyncDisposable
{
    private sealed record Pending(Func<byte[], bool> Matches, TaskCompletionSource<byte[]> Completion);
    private readonly IJoyConTransport transport;
    private readonly JoyConDevice device;
    private readonly CancellationTokenSource shutdown = new();
    private readonly SemaphoreSlim commandGate = new(1, 1);
    private readonly object writeGate = new();
    private readonly object pendingGate = new();
    private readonly List<Pending> pending = [];
    private readonly Task readTask;
    private byte packetCounter;
    private IrAssembler? assembler;
    private IrClusterAssembler? clusterAssembler;
    private volatile bool irStreaming;
    private volatile bool stopping;
    public DeviceIdentity? Identity { get; private set; }
    public string? BodyColorHex { get; private set; }
    public string? BodyColorName { get; private set; }
    public byte PlayerLedMask { get; private set; } = 0x01;
    public ImuCalibration Calibration { get; private set; } = ImuCalibration.Default;
    public IrSettings? InfraredSettings { get; private set; }
    public bool Ready { get; private set; }
    public string? LastError { get; private set; }
    public event Action<RawReport>? Raw;
    public event Action<TransportTiming>? Timing;
    public event Action<InputReport, long>? Input;
    public event Action<IrFrame>? Infrared;
    public event Action<IrClusterFrame>? ClusterInfrared;
    public event Action<string>? Fault;
    public long DroppedIrFrames => assembler?.DroppedFrames ?? 0;
    public long DuplicateIrFragments => assembler?.DuplicateFragments ?? 0;

    public JoyConSession(JoyConDevice device, IJoyConTransport? transport = null)
    {
        this.device = device; this.transport = transport ?? new HidTransport(device);
        // Synchronous HID reads live for the whole session; do not occupy a pool worker.
        readTask = Task.Factory.StartNew(ReadLoop, CancellationToken.None,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
    }

    public async Task InitializeAsync(IrSettings? ir = null, CancellationToken cancellationToken = default, byte playerLedMask = 0x01)
    {
        if (Ready) throw new InvalidOperationException("Session is already initialized.");
        if (ir is not null && device.Side != JoyConSide.Right) throw new NotSupportedException("Left Joy-Con has no IR camera.");
        Identity = ReportDecoder.ParseIdentity(await CommandAsync(JoyConCommands.Subcommand(0x02, []), 0x02, cancellationToken));
        if (Identity.Side != device.Side) throw new InvalidDataException("Device type disagrees with the HID product ID.");
        var factory = await ReadSpiAsync(0x6020, 24, cancellationToken);
        var user = await ReadSpiAsync(0x8026, 26, cancellationToken);
        Calibration = ImuCalibration.FromSpi(factory, user);
        try
        {
            var colors = await ReadSpiAsync(0x6050, 6, cancellationToken);
            if (colors.Length >= 3 && !(colors[0] == 0xFF && colors[1] == 0xFF && colors[2] == 0xFF))
            {
                BodyColorHex = $"#{colors[0]:X2}{colors[1]:X2}{colors[2]:X2}";
                BodyColorName = DescribeShellColor(colors[0], colors[1], colors[2]);
            }
        }
        catch { }
        PlayerLedMask = playerLedMask == 0 ? (byte)0x01 : playerLedMask;
        await CommandAsync(JoyConCommands.Subcommand(0x03, [0x30]), 0x03, cancellationToken);
        await CommandAsync(JoyConCommands.Subcommand(0x40, [1]), 0x40, cancellationToken);
        await CommandAsync(JoyConCommands.Subcommand(0x41, [3, 0, 1, 1]), 0x41, cancellationToken);
        await CommandAsync(JoyConCommands.Subcommand(0x30, [PlayerLedMask]), 0x30, cancellationToken);
        if (ir is not null) await EnableIrAsync(ir, cancellationToken);
        if (LastError is not null) throw new IOException(LastError);
        Ready = true;
    }

    public async Task FlashAndRumbleIdentifyAsync(CancellationToken ct = default)
    {
        WritePacket(JoyConCommands.Subcommand(0x48, [1]));
        WritePacket(JoyConCommands.Subcommand(0x30, [0xF0]));
        WritePacket(JoyConCommands.RumbleOnly(true));
        await Task.Delay(240, ct);
        WritePacket(JoyConCommands.RumbleOnly(false));
        await Task.Delay(380, ct);
        WritePacket(JoyConCommands.Subcommand(0x30, [PlayerLedMask]));
    }

    public static string DescribeShellColor(byte r, byte g, byte b)
    {
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));
        if (max - min <= 22)
            return max >= 210 ? "白色" : max <= 70 ? "深灰" : "灰色";
        if (r >= 200 && g <= 95 && b <= 95) return "霓虹红";
        if (r >= 210 && g is >= 95 and <= 185 && b <= 60) return "电光橙";
        if (r >= 200 && g >= 200 && b <= 90) return "电光黄";
        if (g >= 180 && r <= 120 && b <= 120) return "霓虹绿";
        if (b >= 180 && g >= 130 && r <= 80) return "电光蓝";
        if (b >= 170 && r >= 120 && g <= 90) return "电光紫";
        if (r >= 210 && b >= 100 && g <= 100) return "霓虹粉";
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private async Task EnableIrAsync(IrSettings settings, CancellationToken ct)
    {
        settings.Validate();
        if (device.InputLength < 359) throw new NotSupportedException($"HID input length {device.InputLength} cannot carry complete IR fragments.");
        await CommandAsync(JoyConCommands.Subcommand(0x03, [0x31]), 0x03, ct);
        await CommandAsync(JoyConCommands.Subcommand(0x22, [1]), 0x22, ct);
        var mcu = await PollMcuAsync(1, ct);
        await CommandAsync(JoyConCommands.McuConfiguration([0x21, 0, 5]), 0x21, ct);
        mcu = await PollMcuAsync(5, ct);
        var major = BinaryPrimitives.ReadUInt16LittleEndian(mcu.AsSpan(52, 2));
        var minor = BinaryPrimitives.ReadUInt16LittleEndian(mcu.AsSpan(54, 2));
        await CommandAsync(JoyConCommands.IrMode(settings, major, minor), 0x21, ct);
        foreach (var packet in JoyConCommands.IrRegisters(settings))
        {
            await CommandAsync(packet, 0x21, ct);
            await Task.Delay(30, ct);
        }
        InfraredSettings = settings;
        if (settings.Mode == IrCaptureMode.Clustering)
        {
            clusterAssembler = new IrClusterAssembler(settings);
            assembler = null;
        }
        else
        {
            assembler = new IrAssembler(settings);
            clusterAssembler = null;
        }
        irStreaming = true;
        WritePacket(JoyConCommands.IrAck(0));
    }

    public async Task<Dictionary<byte, byte[]>> ReadIrRegisterPagesAsync(byte startPage = 0, byte endPage = 4, CancellationToken ct = default)
    {
        var pages = new Dictionary<byte, byte[]>();
        await commandGate.WaitAsync(ct);
        try
        {
            for (var page = startPage; page <= endPage; page++)
            {
                var p = page;
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        var reply = await RequestAsync(
                            JoyConCommands.IrReadRegisters(p, 0, 0x7F),
                            data => data.Length >= 55 && data[0] == 0x31 && data[49] == 0x1B && data[51] == p && data[52] == 0,
                            500,
                            ct);
                        var count = Math.Min(reply[53] + 1, reply.Length - 54);
                        pages[p] = reply.AsSpan(54, Math.Max(0, count)).ToArray();
                        break;
                    }
                    catch (TimeoutException) when (attempt < 4) { }
                }
            }
        }
        finally
        {
            if (irStreaming) WritePacket(JoyConCommands.IrAck(0));
            commandGate.Release();
        }
        return pages;
    }

    private async Task<byte[]> PollMcuAsync(byte mode, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                return await RequestAsync(JoyConCommands.McuStatus(),
                    data => data.Length >= 57 && data[0] == 0x31 && data[49] == 1 && data[56] == mode, 600, ct);
            }
            catch (TimeoutException) when (attempt < 7) { }
        }
        throw new TimeoutException($"MCU did not enter mode {mode}.");
    }

    private async Task<byte[]> ReadSpiAsync(uint address, byte count, CancellationToken ct)
    {
        var request = new byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(request, address); request[4] = count;
        var response = await CommandAsync(JoyConCommands.Subcommand(0x10, request), 0x10, ct,
            data => data.Length >= 20 + count && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(15, 4)) == address && data[19] == count);
        return response.AsSpan(20, count).ToArray();
    }

    private async Task<byte[]> CommandAsync(byte[] packet, byte subcommand, CancellationToken ct, Func<byte[], bool>? extra = null)
    {
        await commandGate.WaitAsync(ct);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var response = await RequestAsync(packet,
                        data => JoyConCommands.IsReplyFor(packet, data) && (extra?.Invoke(data) ?? true),
                        800, ct);
                    if ((response[13] & 0x80) == 0) throw new IOException($"Joy-Con rejected command 0x{subcommand:X2}.");
                    return response;
                }
                catch (TimeoutException) when (attempt < 2) { }
            }
        }
        finally
        {
            if (irStreaming) WritePacket(JoyConCommands.IrAck(0));
            commandGate.Release();
        }
    }

    private async Task<byte[]> RequestAsync(byte[] packet, Func<byte[], bool> matches, int timeoutMs, CancellationToken ct)
    {
        var waiter = new Pending(matches, new(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (pendingGate) pending.Add(waiter);
        try
        {
            WritePacket(packet);
            if (packet[0] == 1 && packet[10] == 0x21 && packet[11] == 0x23 && packet[12] == 4)
                WritePacket(JoyConCommands.IrStatus());
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, shutdown.Token);
            return await waiter.Completion.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), linked.Token);
        }
        finally { lock (pendingGate) pending.Remove(waiter); }
    }

    private void WritePacket(byte[] packet)
    {
        if (shutdown.IsCancellationRequested) throw new ObjectDisposedException(nameof(JoyConSession));
        lock (writeGate)
        {
            var outgoing = (byte[])packet.Clone();
            outgoing[1] = (byte)(packetCounter++ & 15);
            transport.Write(outgoing);
            Raw?.Invoke(new(MonotonicClock.NowUs, true, outgoing));
        }
    }

    private void ReadLoop()
    {
        var buffer = new byte[Math.Max(device.InputLength, 0x170)];
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                var readStartedUs = MonotonicClock.NowUs;
                int length;
                try { length = transport.Read(buffer); }
                catch (TimeoutException)
                {
                    var completedUs = MonotonicClock.NowUs;
                    Timing?.Invoke(new(readStartedUs, completedUs, completedUs, 0, 0, null, true));
                    continue;
                }
                var timestamp = MonotonicClock.NowUs;
                if (length == 0)
                {
                    Timing?.Invoke(new(readStartedUs, timestamp, timestamp, 0, 0, null, false));
                    continue;
                }
                var data = buffer.AsSpan(0, length).ToArray();
                Raw?.Invoke(new(timestamp, false, data));
                lock (pendingGate)
                    foreach (var waiter in pending.ToArray())
                        if (waiter.Matches(data)) waiter.Completion.TrySetResult(data);
                var input = ReportDecoder.Decode(data, device.Side);
                if (input is not null) Input?.Invoke(input, timestamp);
                if (irStreaming)
                {
                    if (clusterAssembler is not null)
                    {
                        var clusterResult = clusterAssembler.Accept(data, timestamp);
                        if (clusterResult.AckFragment is byte clusterAck) WritePacket(JoyConCommands.IrAck(clusterAck));
                        if (clusterResult.Frame is not null) ClusterInfrared?.Invoke(clusterResult.Frame);
                    }
                    else if (assembler is not null)
                    {
                        var result = assembler.Accept(data, timestamp);
                        if (result.AckFragment is byte ack) WritePacket(JoyConCommands.IrAck(ack));
                        if (result.ResendFragment is byte resend) WritePacket(JoyConCommands.IrAck(resend, true));
                        if (result.Frame is not null) Infrared?.Invoke(result.Frame);
                    }
                }
                Timing?.Invoke(new(readStartedUs, timestamp, MonotonicClock.NowUs, length,
                    data[0], input?.Timer, false));
            }
        }
        catch (Exception e)
        {
            Ready = false;
            if (!stopping) { LastError = e.Message; Fault?.Invoke(e.Message); }
            lock (pendingGate) foreach (var waiter in pending) waiter.Completion.TrySetException(e);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (stopping) return;
        stopping = true; Ready = false; irStreaming = false;
        if (LastError is null)
        {
            foreach (var packet in new[] { JoyConCommands.Subcommand(0x22, [0]), JoyConCommands.Subcommand(0x40, [0]), JoyConCommands.Subcommand(0x03, [0x3F]) })
                try { WritePacket(packet); } catch (Exception) { }
        }
        shutdown.Cancel();
        transport.Dispose();
        await readTask;
        shutdown.Dispose(); commandGate.Dispose();
    }
}
