using System.Buffers.Binary;
using LaboPc.Core;

namespace LaboPc.JoyCon;

/// <summary>
/// Single 16-byte cluster entry produced by the Joy-Con MCU in Clustering mode (0x06).
/// AverageIntensityRaw is Q8.8 fixed-point (raw / 256.0 gives 0..255 brightness);
/// CentroidX and CentroidY are Q10.6 fixed-point (raw / 64.0 gives subpixel 320x240 coordinates).
/// </summary>
public readonly record struct IrClusterItem(
    ushort AverageIntensityRaw,
    double AverageIntensity,
    ushort PixelCount,
    double CentroidX,
    double CentroidY,
    ushort BoundLeft,
    ushort BoundRight,
    ushort BoundTop,
    ushort BoundBottom)
{
    public IrBlob ToIrBlob(int id, int width = 320, int height = 240)
    {
        var peak = (byte)Math.Clamp((int)Math.Round(AverageIntensity), 1, 255);
        var clipped = BoundLeft == 0 || BoundTop == 0 || BoundRight >= width - 1 || BoundBottom >= height - 1;
        return new(id, CentroidX, CentroidY, PixelCount, peak,
            BoundLeft, BoundTop, BoundRight, BoundBottom, clipped);
    }
}

public sealed record IrClusterFrame(
    long Sequence,
    long ReceivedUs,
    byte PacketCounter,
    byte HeaderMode,
    byte AvgFrameIntensity,
    ushort WhitePixels,
    ushort AmbientNoisePixels,
    ushort ObjectCountHeader,
    IrClusterItem[] Clusters);

public readonly record struct IrClusterReceiveResult(
    IrClusterFrame? Frame,
    byte? AckFragment);

/// <summary>
/// Parses single-packet 320x240 on-chip MCU Clustering reports (mcu_ir_mode = 0x06, report 0x31).
/// </summary>
public sealed class IrClusterAssembler
{
    public const int MaxClustersPerPacket = 16;
    public const int ClusterStructOffset = 61;
    public const int ClusterStructSize = 16;

    private readonly IrSettings settings;
    private long sequence;
    private long lastAckSentUs;
    private byte lastPacketCounter;

    public long MalformedReports { get; private set; }
    public long EmptyReports { get; private set; }

    public IrClusterAssembler(IrSettings settings)
    {
        settings.Validate();
        this.settings = settings;
    }

    public IrClusterReceiveResult Accept(ReadOnlySpan<byte> data, long receivedUs)
    {
        if (data.Length < 50 || data[0] != 0x31) return new(null, null);

        if (data[49] == 0xFF || data[49] == 0x00)
        {
            EmptyReports++;
            var retryGapUs = Math.Max(20_000, settings.MinPollIntervalUs);
            if (lastAckSentUs == 0 || receivedUs - lastAckSentUs >= retryGapUs)
            {
                lastAckSentUs = receivedUs;
                return new(null, lastPacketCounter);
            }
            return new(null, null);
        }

        if (data[49] != 0x03) return new(null, null);
        if (data.Length < ClusterStructOffset + ClusterStructSize)
        {
            MalformedReports++;
            return new(null, null);
        }

        var packetCounter = data[52];
        lastPacketCounter = packetCounter;

        var headerMode = data[51];
        var avgIntensity = data[53];
        var whitePixels = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(55, 2));
        var ambientNoise = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(57, 2));
        var objCount = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(59, 2));

        var items = new List<IrClusterItem>(MaxClustersPerPacket);
        var maxSlots = Math.Min(MaxClustersPerPacket, (data.Length - ClusterStructOffset) / ClusterStructSize);
        var declaredSlots = objCount is > 0 and <= MaxClustersPerPacket ? (int)objCount : maxSlots;
        var slotsToRead = Math.Min(maxSlots, declaredSlots);

        for (var i = 0; i < slotsToRead; i++)
        {
            var slice = data.Slice(ClusterStructOffset + i * ClusterStructSize, ClusterStructSize);
            var intensityRaw = BinaryPrimitives.ReadUInt16LittleEndian(slice[..2]);
            var pixels = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(2, 2));
            var cxRaw = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(4, 2));
            var cyRaw = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(6, 2));
            var xStart = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(8, 2));
            var xEnd = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(10, 2));
            var yStart = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(12, 2));
            var yEnd = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(14, 2));

            if (pixels == 0 && intensityRaw == 0) continue;
            var intensity = intensityRaw / 256.0;
            var cx = cxRaw / 64.0;
            var cy = cyRaw / 64.0;
            if (cx is < 0 or > 320.5 || cy is < 0 or > 240.5) continue;
            if (intensity + 0.5 < settings.MinClusterIntensity || pixels < settings.MinClusterPixels) continue;

            items.Add(new(intensityRaw, Math.Round(intensity, 2), pixels, cx, cy, xStart, xEnd, yStart, yEnd));
        }

        byte? ack = null;
        if (settings.MinPollIntervalUs <= 0 || lastAckSentUs == 0 || receivedUs - lastAckSentUs >= settings.MinPollIntervalUs)
        {
            lastAckSentUs = receivedUs;
            ack = packetCounter;
        }

        var frame = new IrClusterFrame(
            ++sequence,
            receivedUs,
            packetCounter,
            headerMode,
            avgIntensity,
            whitePixels,
            ambientNoise,
            objCount,
            items.ToArray());

        return new(frame, ack);
    }

    public static IrFrame RenderPreviewFrame(IrClusterFrame clusterFrame, int previewWidth = 160, int previewHeight = 120)
    {
        var pixels = new byte[previewWidth * previewHeight];
        var sx = previewWidth / 320.0;
        var sy = previewHeight / 240.0;
        foreach (var c in clusterFrame.Clusters)
        {
            var val = (byte)Math.Clamp((int)Math.Round(c.AverageIntensity * 1.4), 70, 255);
            var minX = Math.Clamp((int)Math.Floor(c.BoundLeft * sx), 0, previewWidth - 1);
            var maxX = Math.Clamp((int)Math.Ceiling(c.BoundRight * sx), 0, previewWidth - 1);
            var minY = Math.Clamp((int)Math.Floor(c.BoundTop * sy), 0, previewHeight - 1);
            var maxY = Math.Clamp((int)Math.Ceiling(c.BoundBottom * sy), 0, previewHeight - 1);
            var cx = c.CentroidX * sx;
            var cy = c.CentroidY * sy;
            var rx = Math.Max(0.9, 0.5 * (maxX - minX + 1));
            var ry = Math.Max(0.9, 0.5 * (maxY - minY + 1));
            for (var y = minY; y <= maxY; y++)
            for (var x = minX; x <= maxX; x++)
            {
                var nx = (x - cx) / rx;
                var ny = (y - cy) / ry;
                if (nx * nx + ny * ny <= 1.25)
                {
                    var idx = y * previewWidth + x;
                    if (val > pixels[idx]) pixels[idx] = val;
                }
            }
            var px = Math.Clamp((int)Math.Round(cx), 0, previewWidth - 1);
            var py = Math.Clamp((int)Math.Round(cy), 0, previewHeight - 1);
            pixels[py * previewWidth + px] = 255;
        }
        return new(clusterFrame.Sequence, clusterFrame.ReceivedUs, clusterFrame.ReceivedUs, previewWidth, previewHeight, pixels);
    }
}
