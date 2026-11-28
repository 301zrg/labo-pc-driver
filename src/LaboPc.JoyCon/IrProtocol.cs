using System.Buffers.Binary;

namespace LaboPc.JoyCon;

public enum IrCaptureMode : byte
{
    Clustering = 0x06,
    ImageTransfer = 0x07
}

// IR register/command sequence adapted from CTCaer/jc_toolkit (MIT).
// See THIRD-PARTY-NOTICES.md and docs/PROTOCOL.md for the pinned reference.
public sealed record IrSettings(
    int Width = 40,
    int Height = 30,
    int ExposureUs = 100,
    int Gain = 1,
    int LedIntensity = 8,
    byte ExternalLightFilter = 0,
    IrCaptureMode Mode = IrCaptureMode.ImageTransfer,
    byte MinClusterIntensity = 80,
    ushort MinClusterPixels = 24,
    int MaxClusterPixels = 4000,
    int MinPollIntervalUs = 0)
{
    public static IrSettings CarClustering320x240(
        int exposureUs = 110,
        int gain = 1,
        int ledIntensity = 10,
        byte externalLightFilter = 0x00,
        byte minClusterIntensity = 75,
        ushort minClusterPixels = 14,
        int maxClusterPixels = 1200,
        int minPollIntervalUs = 15_000) =>
        new(320, 240, exposureUs, gain, ledIntensity, externalLightFilter,
            IrCaptureMode.Clustering, minClusterIntensity, minClusterPixels, maxClusterPixels, minPollIntervalUs);

    public static IrSettings PlaneClustering320x240(
        int exposureUs = 100,
        int gain = 1,
        int ledIntensity = 10,
        byte externalLightFilter = 0x00,
        byte minClusterIntensity = 72,
        ushort minClusterPixels = 12,
        int maxClusterPixels = 1600,
        int minPollIntervalUs = 45_000) =>
        new(320, 240, exposureUs, gain, ledIntensity, externalLightFilter,
            IrCaptureMode.Clustering, minClusterIntensity, minClusterPixels, maxClusterPixels, minPollIntervalUs);

    public static IrSettings CarDriving40x30(int exposureUs = 115, int gain = 1, int ledIntensity = 10) =>
        new(40, 30, exposureUs, gain, ledIntensity, 0x00);

    public static IrSettings CarDetail80x60(int exposureUs = 130, int gain = 2, int ledIntensity = 10) =>
        new(80, 60, exposureUs, gain, ledIntensity, 0x00);

    public byte ResolutionRegister => (Width, Height) switch
    {
        (40, 30) => 0x69, (80, 60) => 0x64, (160, 120) => 0x50, (320, 240) => 0x00,
        _ => throw new ArgumentException("Unsupported IR resolution.")
    };

    public int FragmentCount => Mode == IrCaptureMode.Clustering
        ? 1
        : checked(Width * Height / 300);

    public void Validate()
    {
        _ = ResolutionRegister;
        if (Mode == IrCaptureMode.Clustering && (Width != 320 || Height != 240))
            throw new ArgumentException("Hardware IR clustering requires 320x240 sensor resolution.");
        if (ExposureUs is < 1 or > 600 || Gain is < 1 or > 127 || LedIntensity is < 0 or > 16)
            throw new ArgumentException("IR exposure/gain/LED intensity outside supported range.");
    }
}

public static class JoyConCommands
{
    public static bool IsReplyFor(ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply)
    {
        if (request.Length < 14 || reply.Length < 15 || reply[0] != 0x21) return false;
        if (request[10] != 0x21) return reply[14] == request[10];
        // MCU configuration is special: documented replies use subcommand 0x20.
        // Some implementations echo 0x21. Match the MCU payload as well as the header.
        if (reply[14] is not (0x20 or 0x21)) return false;
        if ((reply[13] & 0x80) == 0) return true; // Let the caller report the NACK.
        if (reply.Length < 16) return false;
        if (request[11] == 0x21)
            return reply.Length >= 26 && reply[15] == 1 && BinaryPrimitives.ReadUInt32LittleEndian(reply[22..]) == 1;
        if (request[11] != 0x23) return false;
        if (request[12] == 1) return reply[15] == 0x0B;
        return request[12] == 4 && (reply[15] == 0x23 ||
            (reply.Length >= 18 && reply[15] == 0x13 && (reply[17] is 6 or 7 || reply[16] is 6 or 7)));
    }
    public static byte[] Subcommand(byte id, ReadOnlySpan<byte> arguments)
    {
        if (arguments.Length > 38) throw new ArgumentException("Subcommand payload too long.");
        var packet = NewPacket(0x01);
        packet[10] = id;
        arguments.CopyTo(packet.AsSpan(11));
        return packet;
    }

    public static byte[] McuConfiguration(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > 37) throw new ArgumentException("MCU payload too long.");
        var packet = Subcommand(0x21, payload);
        packet[48] = Crc8(packet.AsSpan(12, 36));
        return packet;
    }

    public static byte[] McuStatus() { var p = NewPacket(0x11); p[10] = 1; return p; }

    public static byte[] IrStatus()
    {
        var p = NewPacket(0x11); p[10] = 3; p[11] = 2;
        p[47] = Crc8(p.AsSpan(11, 36)); p[48] = 0xFF; return p;
    }

    public static byte[] IrAck(byte fragment, bool resend = false)
    {
        var p = NewPacket(0x11); p[10] = 3;
        if (resend) { p[12] = 1; p[13] = fragment; } else p[14] = fragment;
        p[47] = Crc8(p.AsSpan(11, 36)); p[48] = 0xFF;
        return p;
    }

    public static byte[] IrReadRegisters(byte page, byte offset = 0, byte count = 0x7F)
    {
        var p = NewPacket(0x11);
        p[10] = 0x03;
        p[11] = 0x03;
        p[12] = 0x01;
        p[13] = page;
        p[14] = offset;
        p[15] = count;
        p[47] = Crc8(p.AsSpan(11, 36));
        return p;
    }

    public static byte[] IrMode(IrSettings settings, ushort major, ushort minor)
    {
        settings.Validate();
        var payload = new byte[8];
        payload[0] = 0x23;
        payload[1] = 1;
        payload[2] = (byte)settings.Mode;
        payload[3] = (byte)(settings.FragmentCount - 1);
        // MCU version fields in this command are big-endian; status reply is little-endian.
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4), major);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6), minor);
        return McuConfiguration(payload);
    }

    public static byte[][] IrRegisters(IrSettings settings)
    {
        settings.Validate();
        var exposure = settings.ExposureUs * 31200 / 1000;
        var led12 = (byte)Math.Clamp(settings.LedIntensity, 0, 0x0F);
        var led34 = (byte)Math.Clamp(settings.LedIntensity, 0, 0x10);
        if (settings.Mode == IrCaptureMode.Clustering)
        {
            var maxPx = Math.Clamp(settings.MaxClusterPixels, settings.MinClusterPixels, 76800);
            return [
                Registers([(0x002E, settings.ResolutionRegister), (0x0130, (byte)exposure), (0x0131, (byte)(exposure >> 8)),
                    (0x0132, 0), (0x0010, 0), (0x012E, (byte)((settings.Gain & 15) << 4)),
                    (0x012F, (byte)(settings.Gain >> 4)), (0x000E, settings.ExternalLightFilter), (0x0143, 0xC8)]),
                Registers([(0x0020, settings.MinClusterIntensity),
                    (0x0021, (byte)(settings.MinClusterPixels & 0xFF)),
                    (0x0022, (byte)((settings.MinClusterPixels >> 8) & 0xFF)),
                    (0x0023, 0),
                    (0x0024, (byte)(maxPx & 0xFF)),
                    (0x0025, (byte)((maxPx >> 8) & 0xFF)),
                    (0x0026, (byte)((maxPx >> 16) & 0xFF))]),
                Registers([(0x0011, led12), (0x0012, led34), (0x002D, 0),
                    (0x0167, 0), (0x0168, 0x23), (0x0169, 0x44), (0x0004, 0x32), (0x0007, 1)])
            ];
        }
        return [
            Registers([(0x002E, settings.ResolutionRegister), (0x0130, (byte)exposure), (0x0131, (byte)(exposure >> 8)),
                (0x0132, 0), (0x0010, 0), (0x012E, (byte)((settings.Gain & 15) << 4)),
                (0x012F, (byte)(settings.Gain >> 4)), (0x000E, settings.ExternalLightFilter), (0x0143, 0xC8)]),
            Registers([(0x0011, led12), (0x0012, led34), (0x002D, 0),
                (0x0167, 0), (0x0168, 0x23), (0x0169, 0x44), (0x0004, (byte)(settings.Width == 40 ? 0x2D : 0x32)), (0x0007, 1)])
        ];
    }

    private static byte[] Registers((ushort Address, byte Value)[] registers)
    {
        if (registers.Length > 9) throw new ArgumentException("Too many IR registers.");
        var data = new byte[3 + 3 * registers.Length];
        data[0] = 0x23; data[1] = 4; data[2] = (byte)registers.Length;
        for (var i = 0; i < registers.Length; i++)
        {
            // The wire order is page then register, e.g. 0x0130 -> 01 30.
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(3 + i * 3), registers[i].Address);
            data[5 + i * 3] = registers[i].Value;
        }
        return McuConfiguration(data);
    }

    public static byte Crc8(ReadOnlySpan<byte> bytes)
    {
        byte crc = 0;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++) crc = (byte)((crc & 0x80) != 0 ? (crc << 1) ^ 0x07 : crc << 1);
        }
        return crc;
    }

    private static byte[] NewPacket(byte id)
    {
        var p = new byte[49]; p[0] = id;
        new byte[] { 0, 1, 0x40, 0x40, 0, 1, 0x40, 0x40 }.CopyTo(p, 2);
        return p;
    }

    public static byte[] RumbleOnly(bool active)
    {
        var p = NewPacket(0x10);
        if (active)
        {
            // Gentle 160Hz/320Hz pulse on both sides for physical controller identification
            new byte[] { 0x80, 0x78, 0x60, 0x58, 0x80, 0x78, 0x60, 0x58 }.CopyTo(p, 2);
        }
        return p;
    }
}
