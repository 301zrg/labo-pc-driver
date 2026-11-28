namespace LaboPc.JoyCon;

public sealed record IrFrame(long Sequence, long FirstFragmentUs, long CompletedUs, int Width, int Height, byte[] Pixels);
public sealed record IrReceiveResult(IrFrame? Frame, byte? AckFragment, byte? ResendFragment);

public sealed class IrAssembler
{
    private readonly IrSettings settings;
    private readonly byte[] buffer;
    private int expected;
    private bool collecting;
    private long firstUs;
    private long sequence;
    private byte lastAck;
    public long DroppedFrames { get; private set; }
    public long DuplicateFragments { get; private set; }
    public long MalformedReports { get; private set; }

    public IrAssembler(IrSettings settings)
    {
        settings.Validate(); this.settings = settings; buffer = new byte[settings.Width * settings.Height];
    }

    public IrReceiveResult Accept(ReadOnlySpan<byte> data, long receivedUs)
    {
        if (data.Length < 50 || data[0] != 0x31) return new(null, null, null);
        if (data[49] == 0xFF) return new(null, lastAck, null);
        if (data[49] == 0)
            return new(null, null, (byte)(collecting ? expected : 0));
        if (data[49] != 3) return new(null, null, null);
        if (data.Length < 359) { MalformedReports++; return new(null, null, null); }
        var fragment = data[52];
        if (fragment >= settings.FragmentCount) { MalformedReports++; return new(null, null, null); }
        // No per-frame ID is exposed. Only consecutive fragments beginning with 0 are publishable.
        // On a gap, discard the frame rather than splice a retransmission into an ambiguous image.
        if (fragment == lastAck && ((collecting && fragment == expected - 1) || (!collecting && fragment != 0)))
        {
            DuplicateFragments++; return new(null, fragment, null);
        }
        if (fragment == 0)
        {
            if (collecting) DroppedFrames++;
            collecting = true; expected = 0; firstUs = receivedUs;
        }
        if (!collecting || fragment != expected || receivedUs - firstUs > 10_000_000 || receivedUs < firstUs)
        {
            if (collecting) DroppedFrames++;
            collecting = false; expected = 0; lastAck = fragment;
            return new(null, fragment, null);
        }
        data.Slice(59, 300).CopyTo(buffer.AsSpan(fragment * 300));
        lastAck = fragment; expected++;
        if (expected != settings.FragmentCount) return new(null, fragment, null);
        collecting = false; expected = 0;
        return new(new(++sequence, firstUs, receivedUs, settings.Width, settings.Height, (byte[])buffer.Clone()), fragment, null);
    }
}
