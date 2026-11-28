using System.Buffers.Binary;
using System.Numerics;

namespace LaboPc.JoyCon;

public enum JoyConSide { Left = 1, Right = 2 }
public sealed record RawReport(long ReceivedUs, bool Output, byte[] Data);
public readonly record struct RawImuSample(short Ax, short Ay, short Az, short Gx, short Gy, short Gz);
public sealed record InputReport(byte Id, byte Timer, byte BatteryLevel, bool Charging, uint Buttons,
    ushort StickX, ushort StickY, RawImuSample[] Imu);
public readonly record struct CalibratedImu(Vector3 AccelerationG, Vector3 GyroDps);
public sealed record DeviceIdentity(JoyConSide Side, string Firmware, string Mac);

public static class ReportDecoder
{
    public static InputReport? Decode(ReadOnlySpan<byte> data, JoyConSide side)
    {
        if (data.Length < 13 || data[0] is not (0x21 or 0x30 or 0x31)) return null;
        var offset = side == JoyConSide.Left ? 6 : 9;
        var x = (ushort)(data[offset] | ((data[offset + 1] & 15) << 8));
        var y = (ushort)((data[offset + 1] >> 4) | (data[offset + 2] << 4));
        var samples = Array.Empty<RawImuSample>();
        if (data[0] is 0x30 or 0x31)
        {
            if (data.Length < 49) return null; // Never read truncated IMU reports.
            samples = new RawImuSample[3];
            for (var i = 0; i < 3; i++)
            {
                var s = data.Slice(13 + i * 12, 12);
                samples[i] = new(BinaryPrimitives.ReadInt16LittleEndian(s),
                    BinaryPrimitives.ReadInt16LittleEndian(s[2..]), BinaryPrimitives.ReadInt16LittleEndian(s[4..]),
                    BinaryPrimitives.ReadInt16LittleEndian(s[6..]), BinaryPrimitives.ReadInt16LittleEndian(s[8..]),
                    BinaryPrimitives.ReadInt16LittleEndian(s[10..]));
            }
        }
        return new(data[0], data[1], (byte)((data[2] >> 5) & 7), (data[2] & 0x10) != 0,
            (uint)(data[3] | data[4] << 8 | data[5] << 16), x, y, samples);
    }

    public static DeviceIdentity ParseIdentity(ReadOnlySpan<byte> data)
    {
        if (data.Length < 27 || data[0] != 0x21 || data[14] != 0x02 || (data[13] & 0x80) == 0)
            throw new InvalidDataException("Invalid device identity reply.");
        if (data[17] is not (1 or 2)) throw new NotSupportedException("Only original Joy-Con L/R are supported.");
        return new((JoyConSide)data[17], $"{data[15]}.{data[16]}", Convert.ToHexString(data.Slice(19, 6)));
    }
}
