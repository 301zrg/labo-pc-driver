namespace LaboPc.Core;

public readonly record struct IrPoint(double X, double Y);
public sealed record IrBlob(int Id, double X, double Y, int Area, byte Peak,
    int Left, int Top, int Right, int Bottom, bool Clipped);
public sealed record IrRelativeMarker(int BlobId, double U, double V);
public sealed record IrReference(int[] BlobIds, IrPoint[] Corners, double Error, double? RunnerUpMargin);
public sealed record IrGeometryResult(string Status, IReadOnlyList<IrBlob> Blobs,
    IrReference? Reference, IReadOnlyList<IrRelativeMarker> RelativeMarkers);

/// <summary>Offline car-reference hypothesis, not a Toy-Con classifier or live control source.</summary>
public static class IrMarkerGeometry
{
    public const string Algorithm = "car-reference-geometry-v1";

    public static IrGeometryResult Orient(IrGeometryResult result, double imageRotationDegrees)
    {
        if (!double.IsFinite(imageRotationDegrees)) throw new ArgumentOutOfRangeException(nameof(imageRotationDegrees));
        if (result.Reference is not { } reference) return result;
        var angle = imageRotationDegrees * Math.PI / 180;
        var scores = Enumerable.Range(0, 4).Select(i =>
        {
            var a = reference.Corners[i]; var b = reference.Corners[(i + 1) % 4];
            var dx = b.X - a.X; var dy = b.Y - a.Y;
            return (Index: i, Score: (dx * Math.Cos(angle) + dy * Math.Sin(angle)) / Math.Sqrt(dx * dx + dy * dy));
        }).OrderByDescending(p => p.Score).ToArray();
        // An IMU prior selects the physical edge; disagreement is not a quarter-turn guess.
        if (scores[0].Score < Math.Cos(Math.PI / 6)) return new("OrientationMismatch", result.Blobs, null, []);
        var first = scores[0].Index;
        var oriented = reference with {
            Corners = Enumerable.Range(0, 4).Select(i => reference.Corners[(first + i) % 4]).ToArray(),
            BlobIds = Enumerable.Range(0, 4).Select(i => reference.BlobIds[(first + i) % 4]).ToArray()
        };
        var map = IrProjectiveMap.ToUnitSquare(oriented.Corners);
        if (map is null) return new("DegenerateReference", result.Blobs, null, []);
        var markers = new List<IrRelativeMarker>();
        foreach (var blob in result.Blobs.Where(b => !b.Clipped && !oriented.BlobIds.Contains(b.Id)))
            if (map.Map(new(blob.X, blob.Y)) is IrPoint p) markers.Add(new(blob.Id, p.X, p.Y));
        return new(result.Status, result.Blobs, oriented, markers);
    }

    public static IrGeometryResult Analyze(ReadOnlySpan<byte> pixels, int width, int height, byte threshold = 40) =>
        AnalyzeCore(pixels, width, height, threshold, adaptive: false, minCornerPeak: 0);

    private static IrGeometryResult AnalyzeCore(ReadOnlySpan<byte> pixels, int width, int height, byte threshold,
        bool adaptive, byte minCornerPeak)
    {
        if (width is < 8 or > 320 || height is < 8 or > 240 || pixels.Length != width * height || threshold == 0)
            throw new ArgumentException("Invalid grayscale dimensions or threshold.");
        var blobs = Components(pixels, width, height, threshold);
        if (blobs.Count > 32) return new("TooManyBlobs", blobs, null, []);
        var candidates = new List<IrReference>();
        for (var a = 0; a < blobs.Count; a++)
        for (var b = a + 1; b < blobs.Count; b++)
        for (var c = b + 1; c < blobs.Count; c++)
        for (var d = c + 1; d < blobs.Count; d++)
        {
            var candidate = Fit([blobs[a], blobs[b], blobs[c], blobs[d]], width, height, adaptive, minCornerPeak);
            if (candidate is not null) candidates.Add(candidate);
        }
        candidates.Sort((a, b) => a.Error.CompareTo(b.Error));
        var maxError = adaptive ? 0.78 : 0.65;
        if (candidates.Count == 0 || candidates[0].Error > maxError)
            return new("NoReference", blobs, null, []);
        double? margin = candidates.Count > 1 ? candidates[1].Error - candidates[0].Error : null;
        var minMargin = adaptive ? 0.03 : 0.06;
        if (margin < minMargin) return new("AmbiguousReference", blobs, null, []);
        var reference = candidates[0] with { RunnerUpMargin = margin };
        var transform = IrProjectiveMap.ToUnitSquare(reference.Corners);
        if (transform is null) return new("DegenerateReference", blobs, null, []);
        var markers = new List<IrRelativeMarker>();
        foreach (var blob in blobs.Where(b => !b.Clipped && !reference.BlobIds.Contains(b.Id)))
            if (transform.Map(new(blob.X, blob.Y)) is IrPoint p)
                markers.Add(new(blob.Id, p.X, p.Y));
        return new("ReferenceFound", blobs, reference, markers);
    }

    public static IrGeometryResult AnalyzeAdaptive(ReadOnlySpan<byte> pixels, int width, int height)
    {
        if (width is < 8 or > 320 || height is < 8 or > 240 || pixels.Length != width * height)
            throw new ArgumentException("Invalid grayscale dimensions.");
        var p99 = Percentile99(pixels);
        var minCornerPeak = (byte)Math.Clamp((int)Math.Round(p99 * 0.24), 28, 55);
        // Never descend to <=20 where the 4 central stickers merge and 1-pixel background speckles form fake quads.
        ReadOnlySpan<byte> ladder = [215, 185, 155, 125, 98, 76, 58, 44, 35, 29];
        IrGeometryResult? best = null;
        var bestScore = double.PositiveInfinity;
        IrGeometryResult? fallback = null;
        var upper = Math.Max((int)p99, 46);
        foreach (var thr in ladder)
        {
            if (thr >= upper) continue;
            var result = AnalyzeCore(pixels, width, height, thr, adaptive: true, minCornerPeak);
            fallback ??= result;
            if (result.Reference is not { } reference) continue;
            var avgPeak = 0.0;
            foreach (var id in reference.BlobIds) avgPeak += result.Blobs[id].Peak;
            avgPeak *= 0.25;
            var score = reference.Error - 0.20 * (avgPeak / Math.Max(40.0, (double)p99));
            if (best is null || score < bestScore)
            {
                best = result;
                bestScore = score;
            }
        }
        return best ?? fallback ?? AnalyzeCore(pixels, width, height, 35, adaptive: true, minCornerPeak);
    }

    public static IrGeometryResult AnalyzeClusters(IReadOnlyList<IrBlob> rawBlobs, int width = 320, int height = 240)
    {
        ArgumentNullException.ThrowIfNull(rawBlobs);
        if (width is < 40 or > 320 || height is < 30 or > 240)
            throw new ArgumentException("Invalid sensor dimensions for cluster geometry.");
        var blobs = new List<IrBlob>(rawBlobs.Count);
        for (var i = 0; i < rawBlobs.Count; i++)
            blobs.Add(rawBlobs[i] with { Id = i });
        if (blobs.Count > 32) return new("TooManyBlobs", blobs, null, []);

        var refCandidates = blobs
            .Where(b => !b.Clipped && b.Area is >= 18 and <= 950 && b.Peak >= 75)
            .ToArray();

        var candidates = new List<IrReference>();
        for (var a = 0; a < refCandidates.Length; a++)
        for (var b = a + 1; b < refCandidates.Length; b++)
        for (var c = b + 1; c < refCandidates.Length; c++)
        for (var d = c + 1; d < refCandidates.Length; d++)
        {
            var candidate = FitClusterQuad([refCandidates[a], refCandidates[b], refCandidates[c], refCandidates[d]], width, height);
            if (candidate is not null) candidates.Add(candidate);
        }

        candidates.Sort((a, b) => a.Error.CompareTo(b.Error));
        if (candidates.Count == 0 || candidates[0].Error > 0.78)
            return new("NoReference", blobs, null, []);
        double? margin = candidates.Count > 1 ? candidates[1].Error - candidates[0].Error : null;
        if (margin < 0.03) return new("AmbiguousReference", blobs, null, []);

        var reference = candidates[0] with { RunnerUpMargin = margin };
        var transform = IrProjectiveMap.ToUnitSquare(reference.Corners);
        if (transform is null) return new("DegenerateReference", blobs, null, []);
        var markers = new List<IrRelativeMarker>();
        foreach (var blob in blobs.Where(b => !b.Clipped && !reference.BlobIds.Contains(b.Id)))
            if (transform.Map(new(blob.X, blob.Y)) is IrPoint p)
                markers.Add(new(blob.Id, p.X, p.Y));
        return new("ReferenceFound", blobs, reference, markers);
    }

    private static IrReference? FitClusterQuad(IrBlob[] blobs, int width, int height)
    {
        if (blobs.Any(b => b.Clipped) || blobs.Max(b => b.Area) > 5 * Math.Max(1, blobs.Min(b => b.Area)))
            return null;
        var cx = blobs.Average(b => b.X);
        var cy = blobs.Average(b => b.Y);
        var central = Math.Sqrt(Math.Pow(cx / width - 0.5, 2) + Math.Pow(cy / height - 0.5, 2));
        if (central > 0.28) return null;
        var ordered = blobs.OrderBy(b => Math.Atan2(b.Y - cy, b.X - cx)).ToArray();
        var edges = Enumerable.Range(0, 4).Select(i => new IrPoint(
            ordered[(i + 1) % 4].X - ordered[i].X, ordered[(i + 1) % 4].Y - ordered[i].Y)).ToArray();
        var lengths = edges.Select(p => Math.Sqrt(p.X * p.X + p.Y * p.Y)).ToArray();
        var size = Math.Min(width, height);
        if (lengths.Min() < size * 0.055 || lengths.Max() > size * 0.28 || lengths.Max() > lengths.Min() * 1.80)
            return null;
        var cosine = new double[4];
        for (var i = 0; i < 4; i++)
        {
            var a = edges[i]; var b = edges[(i + 1) % 4];
            if (a.X * b.Y - a.Y * b.X <= 0) return null;
            cosine[i] = Math.Abs((a.X * b.X + a.Y * b.Y) / (lengths[i] * lengths[(i + 1) % 4]));
        }
        if (cosine.Max() > 0.46) return null;
        var error = cosine.Average() + Math.Abs(Math.Log(lengths[0] / lengths[2]))
            + Math.Abs(Math.Log(lengths[1] / lengths[3])) + 0.5 * central
            + 0.05 * Math.Log((double)blobs.Max(b => b.Area) / Math.Max(1, blobs.Min(b => b.Area)));
        var first = Enumerable.Range(0, 4).MinBy(i => ordered[i].X / width + ordered[i].Y / height);
        var corners = Enumerable.Range(0, 4).Select(i => ordered[(first + i) % 4]).ToArray();
        return new(corners.Select(b => b.Id).ToArray(), corners.Select(b => new IrPoint(b.X, b.Y)).ToArray(), error, null);
    }

    public static List<IrBlob> ExtractMaskedComponents(ReadOnlySpan<byte> pixels, int width, int height,
        byte threshold, ReadOnlySpan<(double X, double Y, double Radius)> excludedDisks)
    {
        if (width is < 8 or > 320 || height is < 8 or > 240 || pixels.Length != width * height || threshold == 0)
            throw new ArgumentException("Invalid grayscale dimensions or threshold.");
        var masked = pixels.ToArray();
        foreach (var (cx, cy, radius) in excludedDisks)
        {
            var r2 = radius * radius;
            var rCeil = (int)Math.Ceiling(radius);
            var minY = Math.Max(0, (int)Math.Floor(cy) - rCeil);
            var maxY = Math.Min(height - 1, (int)Math.Ceiling(cy) + rCeil);
            var minX = Math.Max(0, (int)Math.Floor(cx) - rCeil);
            var maxX = Math.Min(width - 1, (int)Math.Ceiling(cx) + rCeil);
            for (var y = minY; y <= maxY; y++)
            for (var x = minX; x <= maxX; x++)
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r2)
                    masked[y * width + x] = 0;
        }
        return Components(masked, width, height, threshold);
    }

    public static byte Percentile99(ReadOnlySpan<byte> pixels)
    {
        Span<int> hist = stackalloc int[256];
        foreach (var b in pixels) hist[b]++;
        var target = Math.Max(1, pixels.Length / 100);
        var count = 0;
        for (var v = 255; v >= 0; v--)
        {
            count += hist[v];
            if (count >= target) return (byte)v;
        }
        return 0;
    }

    private static List<IrBlob> Components(ReadOnlySpan<byte> pixels, int width, int height, byte threshold)
    {
        var seen = new bool[pixels.Length];
        var queue = new int[pixels.Length];
        var blobs = new List<IrBlob>();
        for (var seed = 0; seed < pixels.Length; seed++)
        {
            if (seen[seed] || pixels[seed] < threshold) continue;
            var count = 1; var head = 0; queue[0] = seed; seen[seed] = true;
            double mass = 0, sumX = 0, sumY = 0;
            int left = width, right = 0, top = height, bottom = 0;
            byte peak = 0;
            while (head < count)
            {
                var p = queue[head++]; var x = p % width; var y = p / width;
                var weight = pixels[p] - threshold + 1;
                mass += weight; sumX += x * weight; sumY += y * weight;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y); peak = Math.Max(peak, pixels[p]);
                // Four-connectivity avoids joining diagonal bright tips across a dark gap.
                if (x > 0) Visit(p - 1, pixels, threshold, seen, queue, ref count);
                if (x + 1 < width) Visit(p + 1, pixels, threshold, seen, queue, ref count);
                if (y > 0) Visit(p - width, pixels, threshold, seen, queue, ref count);
                if (y + 1 < height) Visit(p + width, pixels, threshold, seen, queue, ref count);
            }
            blobs.Add(new(blobs.Count, sumX / mass, sumY / mass, count, peak, left, top, right, bottom,
                left == 0 || top == 0 || right == width - 1 || bottom == height - 1));
        }
        return blobs;
    }

    private static void Visit(int p, ReadOnlySpan<byte> pixels, byte threshold, bool[] seen, int[] queue, ref int count)
    {
        if (seen[p] || pixels[p] < threshold) return;
        seen[p] = true; queue[count++] = p;
    }

    private static IrReference? Fit(IrBlob[] blobs, int width, int height, bool adaptive = false, byte minCornerPeak = 0)
    {
        if (adaptive)
        {
            if (blobs.Min(b => b.Peak) < minCornerPeak) return null;
            if (blobs.All(b => b.Area == 1) && blobs.Average(b => (double)b.Peak) < 60) return null;
        }
        var maxAreaRatio = adaptive ? (Math.Min(width, height) <= 45 ? 8 : 5) : 3;
        if (blobs.Any(b => b.Clipped) || blobs.Max(b => b.Area) > maxAreaRatio * blobs.Min(b => b.Area)) return null;
        var cx = blobs.Average(b => b.X); var cy = blobs.Average(b => b.Y);
        var central = Math.Sqrt(Math.Pow(cx / width - 0.5, 2) + Math.Pow(cy / height - 0.5, 2));
        if (central > (adaptive ? 0.25 : 0.22)) return null;
        var ordered = blobs.OrderBy(b => Math.Atan2(b.Y - cy, b.X - cx)).ToArray();
        var edges = Enumerable.Range(0, 4).Select(i => new IrPoint(
            ordered[(i + 1) % 4].X - ordered[i].X, ordered[(i + 1) % 4].Y - ordered[i].Y)).ToArray();
        var lengths = edges.Select(p => Math.Sqrt(p.X * p.X + p.Y * p.Y)).ToArray();
        var size = Math.Min(width, height);
        var minLen = size * (adaptive ? 0.06 : 0.045);
        var maxLen = size * (adaptive ? 0.22 : 0.28);
        var maxRatio = adaptive ? 1.80 : 1.65;
        if (lengths.Min() < minLen || lengths.Max() > maxLen || lengths.Max() > lengths.Min() * maxRatio)
            return null;
        var cosine = new double[4];
        for (var i = 0; i < 4; i++)
        {
            var a = edges[i]; var b = edges[(i + 1) % 4];
            if (a.X * b.Y - a.Y * b.X <= 0) return null;
            cosine[i] = Math.Abs((a.X * b.X + a.Y * b.Y) / (lengths[i] * lengths[(i + 1) % 4]));
        }
        if (cosine.Max() > (adaptive ? 0.46 : 0.40)) return null;
        var error = cosine.Average() + Math.Abs(Math.Log(lengths[0] / lengths[2]))
            + Math.Abs(Math.Log(lengths[1] / lengths[3])) + 0.5 * central
            + 0.05 * Math.Log((double)blobs.Max(b => b.Area) / blobs.Min(b => b.Area));
        // Screen order only. This does not identify physical orientation or the insertion face.
        var first = Enumerable.Range(0, 4).MinBy(i => ordered[i].X / width + ordered[i].Y / height);
        var corners = Enumerable.Range(0, 4).Select(i => ordered[(first + i) % 4]).ToArray();
        return new(corners.Select(b => b.Id).ToArray(), corners.Select(b => new IrPoint(b.X, b.Y)).ToArray(), error, null);
    }
}

/// <summary>Image-to-reference homography; invalid/collinear inputs have no mapping.</summary>
public sealed class IrProjectiveMap
{
    private readonly double[] h;
    private IrProjectiveMap(double[] coefficients) => h = coefficients;
    public static IrProjectiveMap? ToUnitSquare(IReadOnlyList<IrPoint> corners) =>
        Solve(corners, [new(0, 0), new(1, 0), new(1, 1), new(0, 1)]);

    public static IrProjectiveMap? FromUnitSquare(IReadOnlyList<IrPoint> corners) =>
        Solve([new(0, 0), new(1, 0), new(1, 1), new(0, 1)], corners);

    private static IrProjectiveMap? Solve(IReadOnlyList<IrPoint> sources, IReadOnlyList<IrPoint> targets)
    {
        if (sources.Count != 4 || targets.Count != 4
            || sources.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))
            || targets.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) return null;
        var matrix = new double[8, 9];
        for (var i = 0; i < 4; i++)
        {
            var (x, y) = sources[i]; var (u, v) = targets[i]; var row = i * 2;
            matrix[row, 0] = x; matrix[row, 1] = y; matrix[row, 2] = 1;
            matrix[row, 6] = -u * x; matrix[row, 7] = -u * y; matrix[row, 8] = u;
            matrix[row + 1, 3] = x; matrix[row + 1, 4] = y; matrix[row + 1, 5] = 1;
            matrix[row + 1, 6] = -v * x; matrix[row + 1, 7] = -v * y; matrix[row + 1, 8] = v;
        }
        for (var col = 0; col < 8; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < 8; row++)
                if (Math.Abs(matrix[row, col]) > Math.Abs(matrix[pivot, col])) pivot = row;
            if (Math.Abs(matrix[pivot, col]) < 1e-10) return null;
            for (var j = col; j <= 8; j++)
                (matrix[col, j], matrix[pivot, j]) = (matrix[pivot, j], matrix[col, j]);
            var scale = matrix[col, col];
            for (var j = col; j <= 8; j++) matrix[col, j] /= scale;
            for (var row = 0; row < 8; row++)
            {
                if (row == col) continue;
                var factor = matrix[row, col];
                for (var j = col; j <= 8; j++) matrix[row, j] -= factor * matrix[col, j];
            }
        }
        var result = Enumerable.Range(0, 8).Select(i => matrix[i, 8]).ToArray();
        return result.All(double.IsFinite) ? new(result) : null;
    }
    public IrPoint? Map(IrPoint point)
    {
        var denominator = h[6] * point.X + h[7] * point.Y + 1;
        if (!double.IsFinite(denominator) || Math.Abs(denominator) < 1e-8) return null;
        var u = (h[0] * point.X + h[1] * point.Y + h[2]) / denominator;
        var v = (h[3] * point.X + h[4] * point.Y + h[5]) / denominator;
        return double.IsFinite(u) && double.IsFinite(v) ? new(u, v) : null;
    }
}
