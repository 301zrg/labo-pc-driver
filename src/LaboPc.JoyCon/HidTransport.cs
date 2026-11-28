using System.Text.RegularExpressions;
using HidSharp;

namespace LaboPc.JoyCon;

public sealed record JoyConDevice(
    string Path,
    JoyConSide Side,
    string Name,
    int InputLength,
    int OutputLength,
    string? SerialOrMac = null,
    string HardwareTag = "")
{
    public string? DisplayLabel { get; set; }

    public string EffectiveShortId =>
        !string.IsNullOrEmpty(SerialOrMac) && SerialOrMac.Length >= 4
            ? $"MAC尾号:{SerialOrMac[^4..]}"
            : !string.IsNullOrEmpty(HardwareTag)
                ? $"通道:{HardwareTag[..Math.Min(4, HardwareTag.Length)]}"
                : Side.ToString();

    public override string ToString() =>
        !string.IsNullOrWhiteSpace(DisplayLabel)
            ? DisplayLabel
            : $"{Name}  [{EffectiveShortId}]";
}

public interface IJoyConTransport : IDisposable
{
    int Read(byte[] buffer);
    void Write(byte[] buffer);
}

public sealed partial class HidTransport : IJoyConTransport
{
    [GeneratedRegex(@"#[0-9a-fA-F]+&([0-9a-fA-F]{4,12})&", RegexOptions.CultureInvariant)]
    private static partial Regex InstanceTagRegex();

    private readonly HidStream stream;
    private readonly int outputLength;

    public static JoyConDevice[] Enumerate() => DeviceList.Local.GetHidDevices(0x057E)
        .Where(d => d.ProductID is 0x2006 or 0x2007)
        .Select(d =>
        {
            var side = d.ProductID == 0x2006 ? JoyConSide.Left : JoyConSide.Right;
            var name = d.ProductID == 0x2006 ? "Joy-Con (L)" : "Joy-Con (R)";
            string? mac = null;
            try
            {
                var rawSn = d.GetSerialNumber();
                if (!string.IsNullOrWhiteSpace(rawSn))
                {
                    var hex = new string(rawSn.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
                    if (hex.Length == 12) mac = hex;
                }
            }
            catch { }

            var m = InstanceTagRegex().Match(d.DevicePath ?? "");
            var hwTag = m.Success ? m.Groups[1].Value.ToUpperInvariant() : "";
            return new JoyConDevice(d.DevicePath ?? "", side, name, d.GetMaxInputReportLength(), d.GetMaxOutputReportLength(), mac, hwTag);
        })
        .OrderBy(d => d.Side).ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase).ToArray();

    public static async Task PulseIdentifyAsync(JoyConDevice device, byte restoreLedMask = 0x01, CancellationToken ct = default)
    {
        using var transport = new HidTransport(device);
        byte counter = 0;
        void Send(byte[] packet)
        {
            var outgoing = (byte[])packet.Clone();
            outgoing[1] = (byte)(counter++ & 15);
            transport.Write(outgoing);
        }

        Send(JoyConCommands.Subcommand(0x48, [1]));
        await Task.Delay(25, ct);
        Send(JoyConCommands.Subcommand(0x30, [0xF0])); // All 4 player LEDs flash
        Send(JoyConCommands.RumbleOnly(true));
        await Task.Delay(240, ct);
        Send(JoyConCommands.RumbleOnly(false));
        await Task.Delay(380, ct);
        Send(JoyConCommands.Subcommand(0x30, [restoreLedMask]));
    }

    public HidTransport(JoyConDevice device)
    {
        var hid = DeviceList.Local.GetHidDevices(0x057E).FirstOrDefault(d => d.DevicePath == device.Path)
            ?? throw new IOException("Joy-Con is no longer connected.");
        if (!hid.TryOpen(out var opened)) throw new IOException("Cannot open Joy-Con HID. Close other controller mapping tools and wake the Joy-Con.");
        stream = opened;
        stream.ReadTimeout = 150; stream.WriteTimeout = 500;
        outputLength = hid.GetMaxOutputReportLength();
        if (outputLength < 49) { stream.Dispose(); throw new NotSupportedException($"HID output length {outputLength} is too short."); }
    }

    public int Read(byte[] buffer) => stream.Read(buffer, 0, buffer.Length);
    public void Write(byte[] buffer)
    {
        var padded = new byte[outputLength];
        if (buffer.Length > outputLength) throw new ArgumentException("Output report exceeds HID descriptor length.");
        buffer.CopyTo(padded, 0); stream.Write(padded, 0, padded.Length);
    }
    public void Dispose() => stream.Dispose();
}
