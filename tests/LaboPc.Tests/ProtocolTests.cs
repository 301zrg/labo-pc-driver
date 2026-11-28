using System.Buffers.Binary;
using System.Text;
using LaboPc.JoyCon;
using Xunit;

namespace LaboPc.Tests;

public sealed class ProtocolTests
{
    public static byte[] Fragment(byte number, byte fill = 0)
    {
        var packet = new byte[368]; packet[0] = 0x31; packet[49] = 3; packet[52] = number;
        packet.AsSpan(59, 300).Fill(fill); return packet;
    }

    [Fact]
    public void ReportsDecodePackedSticksSignedImuAndBattery()
    {
        var packet = new byte[49]; packet[0] = 0x30; packet[2] = 0x90;
        packet[3] = 0x12; packet[4] = 0x34; packet[5] = 0x56;
        packet[9] = 0xBC; packet[10] = 0x3A; packet[11] = 0x12;
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(13), -1234);
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(47), -32768);
        var report = Assert.IsType<InputReport>(ReportDecoder.Decode(packet, JoyConSide.Right));
        Assert.Equal(0xABC, report.StickX); Assert.Equal(0x123, report.StickY);
        Assert.Equal(0x563412u, report.Buttons); Assert.Equal(4, report.BatteryLevel); Assert.True(report.Charging);
        Assert.Equal(-1234, report.Imu[0].Ax); Assert.Equal(-32768, report.Imu[2].Gz);
        Assert.Null(ReportDecoder.Decode(packet.AsSpan(0, 48), JoyConSide.Right));
        packet[0] = 0x3F; Assert.Null(ReportDecoder.Decode(packet, JoyConSide.Right));
    }

    [Fact]
    public void SpiCalibrationChoosesUserMagicAndAppliesPhysicalUnits()
    {
        var factory = CalibrationBytes(); var user = new byte[26];
        user[0] = 0xB2; user[1] = 0xA1; factory.CopyTo(user, 2);
        BinaryPrimitives.WriteInt16LittleEndian(user.AsSpan(14), 100);
        var calibration = ImuCalibration.FromSpi(factory, user);
        Assert.Equal("user", calibration.Source);
        var sample = calibration.Apply(new(4096, 0, 0, 100, 0, 0));
        Assert.Equal(1f, sample.AccelerationG.X); Assert.Equal(0f, sample.GyroDps.X);
        user[0] = 0; Assert.Equal("factory", ImuCalibration.FromSpi(factory, user).Source);
        Assert.Equal("default-unverified", ImuCalibration.FromSpi(new byte[24], []).Source);
    }

    internal static byte[] CalibrationBytes()
    {
        var data = new byte[24];
        for (var i = 0; i < 3; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(6 + i * 2), 16384);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(18 + i * 2), 13371);
        }
        return data;
    }

    [Fact]
    public void IrCommandsUseKnownCrcAndReferenceWireAddresses()
    {
        Assert.Equal(0xF4, JoyConCommands.Crc8(Encoding.ASCII.GetBytes("123456789")));
        var ack = JoyConCommands.IrAck(7);
        Assert.Equal(0x11, ack[0]); Assert.Equal(3, ack[10]); Assert.Equal(7, ack[14]); Assert.Equal(0xFF, ack[48]);
        var resend = JoyConCommands.IrAck(3, true);
        Assert.Equal(1, resend[12]); Assert.Equal(3, resend[13]); Assert.Equal(0, resend[14]);
        var registers = JoyConCommands.IrRegisters(new());
        // First resolution register and next exposure register: page, register, value.
        Assert.Equal(new byte[] { 0x23, 4, 9, 0, 0x2E, 0x69, 1, 0x30, 0x30, 1, 0x31, 0x0C }, registers[0][11..23]);
        var mode = JoyConCommands.IrMode(new(), 5, 18);
        Assert.Equal(new byte[] { 0x23, 1, 7, 3, 0, 5, 0, 18 }, mode[11..19]);
    }

    [Fact]
    public void CompleteFrameCopiesPixelsAndPreservesFirstFragmentTime()
    {
        var assembler = new IrAssembler(new());
        IrFrame? frame = null;
        for (byte i = 0; i < 4; i++) frame = assembler.Accept(Fragment(i, (byte)(10 + i)), 1_000_000 + i * 10_000).Frame;
        Assert.NotNull(frame); Assert.Equal(1200, frame.Pixels.Length);
        Assert.Equal(1_000_000, frame.FirstFragmentUs); Assert.Equal(1_030_000, frame.CompletedUs);
        Assert.Equal((byte)10, frame.Pixels[0]); Assert.Equal((byte)13, frame.Pixels[^1]);
        assembler.Accept(Fragment(0, 99), 1_040_000);
        Assert.Equal((byte)10, frame.Pixels[0]);
    }

    [Fact]
    public void MissingAndOutOfOrderFragmentsCannotPublishMixedFrames()
    {
        var assembler = new IrAssembler(new());
        Assert.Null(assembler.Accept(Fragment(0, 1), 1_000_000).Frame);
        Assert.Null(assembler.Accept(Fragment(2, 1), 1_020_000).Frame);
        Assert.Null(assembler.Accept(Fragment(3, 1), 1_030_000).Frame);
        Assert.Equal(1, assembler.DroppedFrames);
        assembler.Accept(Fragment(0, 2), 1_040_000);
        assembler.Accept(Fragment(1, 2), 1_050_000);
        assembler.Accept(Fragment(1, 9), 1_055_000);
        assembler.Accept(Fragment(2, 2), 1_060_000);
        var frame = assembler.Accept(Fragment(3, 2), 1_070_000).Frame;
        Assert.NotNull(frame); Assert.All(frame.Pixels, value => Assert.Equal((byte)2, value));
        Assert.Equal(1, assembler.DuplicateFragments);
    }

    [Fact]
    public void IrEmptyReportsRequestExpectedFragmentAndTimeoutDiscardsFrame()
    {
        var assembler = new IrAssembler(new());
        assembler.Accept(Fragment(0), 1);
        var empty = new byte[50]; empty[0] = 0x31;
        Assert.Equal((byte)1, assembler.Accept(empty, 2).ResendFragment);
        empty[49] = 0xFF; Assert.Equal((byte)0, assembler.Accept(empty, 3).AckFragment);
        Assert.Null(assembler.Accept(Fragment(1), 10_000_002).Frame); Assert.Equal(1, assembler.DroppedFrames);
        Assert.Null(assembler.Accept(Fragment(0)[..358], 10_000_003).Frame);
        Assert.Equal(1, assembler.MalformedReports);
    }

    [Theory]
    [InlineData(40, 30, 4)]
    [InlineData(80, 60, 16)]
    [InlineData(160, 120, 64)]
    [InlineData(320, 240, 256)]
    public void AllSupportedResolutionsAssembleWithoutFragmentCountOverflow(int width, int height, int count)
    {
        var settings = new IrSettings(width, height); var assembler = new IrAssembler(settings);
        Assert.Equal(count, settings.FragmentCount); IrFrame? frame = null;
        for (var i = 0; i < count; i++) frame = assembler.Accept(Fragment((byte)i, (byte)i), 1 + i * 15000).Frame;
        Assert.NotNull(frame); Assert.Equal(width * height, frame.Pixels.Length);
        Assert.Equal((byte)(count - 1), JoyConCommands.IrMode(settings, 5, 18)[14]);
    }
}
