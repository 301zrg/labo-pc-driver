using System.Text;
using LaboPc.JoyCon;

namespace LaboPc.Recording;

public static class RawReplay
{
    public static IEnumerable<RawReport> Read(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "LABORAW1") throw new InvalidDataException("Unsupported recording format.");
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            if (reader.BaseStream.Length - reader.BaseStream.Position < 13) throw new InvalidDataException("Recording ends inside a packet header.");
            var timestamp = reader.ReadInt64();
            var output = reader.ReadBoolean();
            var length = reader.ReadInt32();
            if (timestamp <= 0 || length is < 1 or > 1024 || reader.BaseStream.Length - reader.BaseStream.Position < length)
                throw new InvalidDataException("Truncated or invalid raw packet.");
            yield return new(timestamp, output, reader.ReadBytes(length));
        }
    }

    public static object Summarize(string path, JoyConSide side, IrSettings? settings)
    {
        IrAssembler? assembler = settings is null ? null : new(settings);
        long inputCount = 0, outputCount = 0, imuCount = 0, frameCount = 0, firstUs = 0, lastUs = 0;
        var assemblyTimes = new List<double>();
        foreach (var raw in Read(path))
        {
            if (firstUs == 0) firstUs = raw.ReceivedUs;
            lastUs = Math.Max(lastUs, raw.ReceivedUs);
            if (raw.Output) { outputCount++; continue; }
            inputCount++;
            imuCount += ReportDecoder.Decode(raw.Data, side)?.Imu.Length ?? 0;
            var frame = assembler?.Accept(raw.Data, raw.ReceivedUs).Frame;
            if (frame is null) continue;
            frameCount++; assemblyTimes.Add((frame.CompletedUs - frame.FirstFragmentUs) / 1000.0);
        }
        assemblyTimes.Sort();
        var duration = Math.Max(0, (lastUs - firstUs) / 1_000_000.0);
        return new { inputCount, outputCount, imuCount, frameCount, durationSeconds = duration,
            completeIrFramesPerSecond = duration > 0 ? frameCount / duration : 0,
            assemblyP95Ms = assemblyTimes.Count > 0 ? assemblyTimes[(int)Math.Ceiling(assemblyTimes.Count * 0.95) - 1] : 0,
            assemblyMaxMs = assemblyTimes.Count > 0 ? assemblyTimes[^1] : 0,
            droppedIrFrames = assembler?.DroppedFrames ?? 0, duplicateFragments = assembler?.DuplicateFragments ?? 0 };
    }
}
