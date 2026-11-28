using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LaboPc.Core;

namespace LaboPc.Recording;

public sealed record IrRange(int Count, double Minimum, double Median, double Maximum);
public sealed record IrGeometryHold(string Label, int Frames, int References, int PullCandidates,
    int FreshAtCompletion, IrRange? U, IrRange? V, string? Preview);
public sealed record IrGeometrySummary(string Algorithm, string RecordingPath, byte Threshold,
    int Frames, int References, int PullCandidates, int FreshAtCompletion,
    Dictionary<string, int> StatusCounts, IrRange AssemblyMs, IrRange? CompleteFrameGapMs,
    IReadOnlyList<IrGeometryHold> Holds, Dictionary<string, string> InputHashes,
    string FrameBytesSha256, JsonElement Manifest, string Note);

/// <summary>Reads completed project PGM frames only. Never opens HID or sends output.</summary>
public static class IrGeometryReplay
{
    private sealed record ActionLabel(long Us, string Text);
    private sealed class Hold(ActionLabel label, long endUs)
    {
        public ActionLabel Label { get; } = label;
        public long EndUs { get; } = endUs;
        public int Frames, References, Fresh;
        public List<double> U { get; } = [];
        public List<double> V { get; } = [];
        public string? Preview;
    }
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static IrGeometrySummary Analyze(string recordingPath, string outputDirectory, byte threshold = 40, bool alignImu = false)
    {
        if (threshold == 0) throw new ArgumentOutOfRangeException(nameof(threshold));
        var root = Path.GetFullPath(recordingPath);
        var output = Path.GetFullPath(outputDirectory);
        if (output.Equals(root, StringComparison.OrdinalIgnoreCase)
            || output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Analysis output must be outside the recording directory.");
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Use a new or empty analysis directory to preserve previous results.");
        var actions = ReadActions(Path.Combine(root, "actions.csv"));
        var holds = actions.Select((a, i) => new Hold(a,
            Math.Min(a.Us + 20_000_000, i + 1 < actions.Count ? actions[i + 1].Us : long.MaxValue))).ToArray();
        using var manifestDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")));
        var manifest = manifestDocument.RootElement.Clone();
        if (alignImu && (manifest.GetProperty("role").GetString() != "wheel"
            || manifest.GetProperty("identity").GetProperty("Side").GetInt32() != 2))
            throw new InvalidDataException("IMU orientation is an original-slot right Joy-Con car hypothesis only.");
        var alignment = alignImu ? IrImuAlignment.Read(Path.Combine(root, "imu.csv")) : null;
        var hashes = new Dictionary<string, string>();
        foreach (var file in new[] { "frames.csv", "actions.csv", "manifest.json" }.Concat(alignImu ? ["imu.csv"] : Array.Empty<string>()))
            hashes[file] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, file))));
        hashes["analysisAssembly"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(IrGeometryReplay).Assembly.Location)));
        hashes["geometryAssembly"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(IrMarkerGeometry).Assembly.Location)));
        var lines = File.ReadLines(Path.Combine(root, "frames.csv"));
        if (lines.FirstOrDefault() != "sequence,first_fragment_us,completed_us,assembly_ms,width,height,file")
            throw new InvalidDataException("Unexpected project frame CSV header.");
        Directory.CreateDirectory(output);
        using var trace = new StreamWriter(Path.Combine(output, "geometry.csv"), false, new UTF8Encoding(false));
        trace.WriteLine("sequence,first_fragment_us,completed_us,assembly_ms,gap_ms,fresh_at_completion,status,blobs,reference_error,runner_up_margin,pull_u,pull_v,hold_label,imu_rotation_degrees,imu_travel_degrees,imu_status");
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var ages = new List<double>(); var gaps = new List<double>();
        var statuses = new Dictionary<string, int>();
        int references = 0, candidates = 0, freshCount = 0;
        long lastComplete = 0, lastFirst = 0, lastSequence = 0;
        (int Width, int Height)? size = null;
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split(',');
            if (fields.Length != 7) throw new InvalidDataException("Invalid project frame CSV row.");
            var sequence = long.Parse(fields[0], Invariant);
            var first = long.Parse(fields[1], Invariant); var complete = long.Parse(fields[2], Invariant);
            if (first <= 0 || complete < first || first <= lastFirst || complete <= lastComplete || sequence <= lastSequence)
                throw new InvalidDataException("Frame timestamps/sequence must increase and completion must follow its source.");
            var width = int.Parse(fields[4], Invariant); var height = int.Parse(fields[5], Invariant);
            if (size is not null && size != (width, height)) throw new InvalidDataException("IR resolution changed within recording.");
            size = (width, height);
            var framePath = Path.GetFullPath(Path.Combine(root, fields[6]));
            if (!framePath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Frame path escapes recording directory.");
            var bytes = File.ReadAllBytes(framePath); digest.AppendData(bytes);
            var pixels = ReadProjectPgm(bytes, width, height);
            var result = IrMarkerGeometry.Analyze(pixels, width, height, threshold);
            var pose = alignment?.ForFrame(first, complete);
            if (pose is not null)
                result = pose.Valid ? IrMarkerGeometry.Orient(result, pose.ImageRotationDegrees!.Value)
                    : new(pose.Reason, result.Blobs, null, []);
            var age = (complete - first) / 1000.0;
            var gap = lastComplete > 0 ? (complete - lastComplete) / 1000.0 : (double?)null;
            var fresh = age <= 150;
            ages.Add(age); if (gap.HasValue) gaps.Add(gap.Value);
            statuses[result.Status] = statuses.GetValueOrDefault(result.Status) + 1;
            if (result.Reference is not null) references++;
            if (fresh) freshCount++;
            // Fixed hypothesis in reference coordinates; not a learned or accepted button decoder.
            var possiblePull = result.RelativeMarkers.Where(p => p.U is > -2 and < 1.25 && p.V is > -2.5 and < -0.25).ToArray();
            var pull = possiblePull.Length == 1 ? possiblePull[0] : null;
            if (pull is not null) candidates++;
            var hold = holds.FirstOrDefault(h => first >= h.Label.Us + 500_000 && complete <= h.EndUs);
            if (hold is not null)
            {
                hold.Frames++; if (result.Reference is not null) hold.References++; if (fresh) hold.Fresh++;
                if (pull is not null) { hold.U.Add(pull.U); hold.V.Add(pull.V); }
                if (hold.Preview is null && result.Reference is not null)
                {
                    hold.Preview = $"hold-{Array.IndexOf(holds, hold):D3}-frame-{sequence:D8}.svg";
                    SavePreview(Path.Combine(output, hold.Preview), pixels, width, height, result);
                }
            }
            trace.WriteLine(string.Join(",", new[] { sequence.ToString(Invariant), first.ToString(Invariant),
                complete.ToString(Invariant), Number(age), Number(gap), fresh.ToString(), result.Status,
                result.Blobs.Count.ToString(Invariant), Number(result.Reference?.Error), Number(result.Reference?.RunnerUpMargin),
                Number(pull?.U), Number(pull?.V), Csv(hold?.Label.Text ?? ""), Number(pose?.ImageRotationDegrees),
                Number(pose?.AngularTravelDegrees), pose?.Reason ?? "Disabled" }));
            lastComplete = complete; lastFirst = first; lastSequence = sequence;
        }
        if (ages.Count == 0) throw new InvalidDataException("No complete frames in recording.");
        var summary = new IrGeometrySummary(alignImu ? "car-reference-imu-v2" : IrMarkerGeometry.Algorithm, root, threshold, ages.Count,
            references, candidates, freshCount, statuses, Range(ages)!, Range(gaps),
            holds.Where(h => h.Frames > 0).Select(h => new IrGeometryHold(h.Label.Text, h.Frames, h.References,
                h.U.Count, h.Fresh, Range(h.U), Range(h.V), h.Preview)).ToArray(), hashes,
            Convert.ToHexString(digest.GetHashAndReset()), manifest,
            "Offline geometry only; every frame is diagnostic, including fresh frames. " +
            (alignImu ? "Original-slot car hypothesis: image rotation = negative fused gravity/gyro X phase. Stable initial interval, no recovery after a fault, preceding endpoint poses within 30ms, at most 10 degrees of motion per assembled frame and 30 degrees edge disagreement. Physical insertion face is not identified. "
                : "Screen-ordered corners do not identify insertion face or maintain physical axes through 90-degree rotation. ") +
            "Holds use label+0.5s to min(label+20s,next label), with the entire frame inside. Prompts are not physical ground truth. No button events, gap interpolation or game output.");
        File.WriteAllText(Path.Combine(output, "summary.json"), JsonSerializer.Serialize(summary,
            new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        var html = new StringBuilder("<!doctype html><meta charset=\"utf-8\"><title>IR geometry diagnosis</title><style>body{font:16px sans-serif;max-width:1000px;margin:24px auto}img{width:640px;max-width:100%;background:#000}pre{white-space:pre-wrap}</style><h1>IR geometry diagnosis</h1><p>Offline only. Brightness ×3 for display; detection uses original bytes. Cyan = reference; yellow = other blobs. IDs are per-frame.</p>");
        html.Append("<pre>").Append(System.Net.WebUtility.HtmlEncode(summary.Note)).Append("</pre>");
        foreach (var hold in summary.Holds)
        {
            html.Append("<h2>").Append(System.Net.WebUtility.HtmlEncode(hold.Label)).Append("</h2><pre>")
                .Append(System.Net.WebUtility.HtmlEncode(JsonSerializer.Serialize(hold))).Append("</pre>");
            if (hold.Preview is not null) html.Append("<img src=\"").Append(hold.Preview).Append("\" alt=\"reference and marker overlay\">");
        }
        File.WriteAllText(Path.Combine(output, "index.html"), html.ToString(), new UTF8Encoding(false));
        return summary;
    }

    public static byte[] ReadProjectPgm(byte[] bytes, int width, int height)
    {
        if (width is < 8 or > 320 || height is < 8 or > 240) throw new InvalidDataException("Invalid IR dimensions.");
        var header = Encoding.ASCII.GetBytes($"P5\n{width} {height}\n255\n");
        if (bytes.Length != header.Length + width * height || !bytes.AsSpan(0, header.Length).SequenceEqual(header))
            throw new InvalidDataException("Expected an intact project P5/255 PGM with matching dimensions.");
        return bytes[header.Length..];
    }
    private static List<ActionLabel> ReadActions(string path)
    {
        var result = new List<ActionLabel>();
        var lines = File.ReadAllLines(path);
        if (lines.FirstOrDefault() != "time_us,label") throw new InvalidDataException("Invalid action CSV header.");
        foreach (var line in lines.Skip(1))
        {
            var comma = line.IndexOf(',');
            if (comma < 1 || !long.TryParse(line[..comma], NumberStyles.None, Invariant, out var time)
                || time <= 0 || result.Count > 0 && time < result[^1].Us)
                throw new InvalidDataException("Invalid/out-of-order action timestamp.");
            var label = line[(comma + 1)..];
            if (label.Length < 2 || label[0] != '"' || label[^1] != '"') throw new InvalidDataException("Invalid quoted action.");
            result.Add(new(time, label[1..^1].Replace("\"\"", "\"")));
        }
        return result;
    }
    private static IrRange? Range(List<double> values)
    {
        if (values.Count == 0) return null;
        var ordered = values.Order().ToArray(); var middle = ordered.Length / 2;
        var median = ordered.Length % 2 == 1 ? ordered[middle] : (ordered[middle - 1] + ordered[middle]) / 2;
        return new(ordered.Length, ordered[0], median, ordered[^1]);
    }
    private static string Number(double? value) => value?.ToString("R", Invariant) ?? "";
    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    private static void SavePreview(string path, byte[] pixels, int width, int height, IrGeometryResult result)
    {
        var svg = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {width} {height}\"><rect width=\"100%\" height=\"100%\" fill=\"black\"/>");
        for (var i = 0; i < pixels.Length; i++)
        {
            var value = Math.Min(255, pixels[i] * 3);
            if (value == 0) continue;
            svg.Append(FormattableString.Invariant($"<rect x=\"{i % width}\" y=\"{i / width}\" width=\"1\" height=\"1\" fill=\"rgb({value},{value},{value})\"/>"));
        }
        foreach (var blob in result.Blobs)
        {
            var color = result.Reference?.BlobIds.Contains(blob.Id) == true ? "cyan" : "yellow";
            svg.Append(FormattableString.Invariant($"<rect x=\"{blob.Left - 0.2}\" y=\"{blob.Top - 0.2}\" width=\"{blob.Right - blob.Left + 1.4}\" height=\"{blob.Bottom - blob.Top + 1.4}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"0.15\"/><text x=\"{blob.Left}\" y=\"{blob.Top - 0.5}\" fill=\"{color}\" font-size=\"1.6\">{blob.Id}</text>"));
        }
        svg.Append("</svg>"); File.WriteAllText(path, svg.ToString(), new UTF8Encoding(false));
    }
}
