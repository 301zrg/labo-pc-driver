using System.Numerics;

namespace LaboPc.Core;

public enum KnobStep { None = 0, CounterClockwise = -1, Clockwise = 1 }

public sealed record CarMechanismConfig(
    double PullHoldThreshold = 0.50,
    double PullReleaseThreshold = 0.20,
    double PaddleHoldThreshold = 0.45,
    double PaddleReleaseThreshold = 0.20,
    bool SwapLeftRightPaddles = false,
    bool LeftKnobSinglePulseFallback = false,
    bool RightKnobSinglePulseFallback = true,
    long HoldBridgeUs = 750_000,
    int ConfirmFrames = 2,
    int KnobConfirmFrames = 3);

public sealed record CarMechanismFrameState(
    long SourceUs,
    bool ReferenceLocked,
    string GeometryStatus,
    double PullPosition,
    bool PullActive,
    bool PullPulse,
    bool SideLeverActive,
    bool SideLeverChanged,
    double LeftPaddleTravel,
    bool LeftPaddleActive,
    bool LeftPaddlePulse,
    int? LeftKnobCode,
    KnobStep LeftKnobStep,
    double RightPaddleTravel,
    bool RightPaddleActive,
    bool RightPaddlePulse,
    int? RightKnobCode,
    KnobStep RightKnobStep,
    byte BackgroundLevel,
    double SideLeverContrast)
{
    public static CarMechanismFrameState Empty(long sourceUs = 0, string status = "WaitingIr") =>
        new(sourceUs, false, status, 0, false, false, false, false, 0, false, false, null, KnobStep.None,
            0, false, false, null, KnobStep.None, 0, 0);
}

/// <summary>
/// Decodes all Labo Toy-Con 03 Car cardboard IR mechanisms (A–F) in IMU-oriented
/// projective unit-square coordinates (u, v), with optical parallax deadzones and
/// wheel-rotation motion gating so turning the steering wheel never triggers false actions.
/// </summary>
public sealed class CarMechanismDecoder
{
    private sealed class PaddleKnobState
    {
        public IrPoint NominalRest { get; }
        public IrPoint RestPosition;
        public IrPoint RestCandidate;
        public int RestWarmupCount;
        public double RestPhaseDegrees;
        public bool RestInitialized;
        public double Travel;
        public bool Active;
        public bool Armed = true;
        public int PaddleConfirmCount;
        public int MissingFrames;
        public int? ConfirmedCode;
        public int? CandidateCode;
        public int CandidateCount;

        public PaddleKnobState(IrPoint defaultRest)
        {
            NominalRest = defaultRest;
            RestPosition = defaultRest;
            RestCandidate = defaultRest;
        }

        public void Reset()
        {
            RestPosition = NominalRest;
            RestCandidate = NominalRest;
            RestWarmupCount = 0;
            RestPhaseDegrees = 0;
            RestInitialized = false;
            Travel = 0;
            Active = false;
            Armed = true;
            PaddleConfirmCount = 0;
            MissingFrames = 0;
            ConfirmedCode = null;
            CandidateCode = null;
            CandidateCount = 0;
        }
    }

    private readonly record struct AffineSquareMap(IrPoint Center, IrPoint EdgeU, IrPoint EdgeV, double Det)
    {
        public static AffineSquareMap? FromCorners(IReadOnlyList<IrPoint> c)
        {
            if (c.Count != 4) return null;
            var center = new IrPoint(0.25 * (c[0].X + c[1].X + c[2].X + c[3].X),
                0.25 * (c[0].Y + c[1].Y + c[2].Y + c[3].Y));
            var eu = new IrPoint(0.5 * ((c[1].X - c[0].X) + (c[2].X - c[3].X)),
                0.5 * ((c[1].Y - c[0].Y) + (c[2].Y - c[3].Y)));
            var ev = new IrPoint(0.5 * ((c[3].X - c[0].X) + (c[2].X - c[1].X)),
                0.5 * ((c[3].Y - c[0].Y) + (c[2].Y - c[1].Y)));
            var det = eu.X * ev.Y - eu.Y * ev.X;
            return Math.Abs(det) < 1e-6 || !double.IsFinite(det) ? null : new(center, eu, ev, det);
        }

        public IrPoint ToUv(IrPoint imagePoint)
        {
            var dx = imagePoint.X - Center.X;
            var dy = imagePoint.Y - Center.Y;
            return new(0.5 + (dx * EdgeV.Y - dy * EdgeV.X) / Det,
                0.5 + (-dx * EdgeU.Y + dy * EdgeU.X) / Det);
        }

        public IrPoint ToImage(double u, double v) =>
            new(Center.X + (u - 0.5) * EdgeU.X + (v - 0.5) * EdgeV.X,
                Center.Y + (u - 0.5) * EdgeU.Y + (v - 0.5) * EdgeV.Y);
    }

    private readonly record struct Marker(double U, double V, double R, double MinR, double MaxR, int Pixels, double Area320, byte Peak);

    private CarMechanismConfig config;
    private double pullRestU = 0.02;
    private double pullPosition;
    private int pullMotionConfirmCount;
    private int pullHoldConfirmCount;
    private int missingPullFrames;
    private bool pullActive;
    private bool pullArmed = true;

    private static readonly IrPoint NominalSideLeverUv = new(2.13, -1.05);

    private double sideLeverRestContrast = 40.0;
    private double sideLeverActiveRest = 40.0;
    private double sideLeverRestPhaseDegrees;
    private double sideLeverWarmupStartPhase;
    private int sideLeverWarmupCount;
    private int sideLeverLowCandidateFrames;
    private bool sideLeverBaselineReady;
    private bool sideLeverActive;
    private int sideLeverTransitionCount;
    private IrPoint sideLeverAnchorUv = NominalSideLeverUv;
    private bool sideLeverAnchorSeeded;
    private readonly List<double> sideLeverWarmupSamples = new(8);

    // Cluster-mode lever A thresholds, as fractions of the expected rest area at the current wheel angle.
    private const double SideLeverOccludeRatio = 0.52;
    private const double SideLeverReleaseRatio = 0.65;
    private const int SideLeverInitialWarmupFrames = 4;
    private const int SideLeverFarAngleWarmupFrames = 3;
    private const int SideLeverBinCount = 24; // 15° wheel-angle bins
    private double sideLeverReleaseRatio = SideLeverReleaseRatio;
    private readonly double[] sideLeverBinRest = new double[SideLeverBinCount];
    private readonly double[] sideLeverBinAnchor = new double[SideLeverBinCount];
    private readonly bool[] sideLeverBinLearned = new bool[SideLeverBinCount];
    private int sideLeverWarmupBin = -1;

    /// <summary>Learned rest area at the current wheel angle (cluster mode) / contrast (grayscale mode) of lever A.</summary>
    public double SideLeverBaseline => sideLeverRestContrast;
    public bool SideLeverBaselineReady => sideLeverBaselineReady;
    /// <summary>Number of 15° wheel-angle bins with a learned lever-A rest area (cluster mode).</summary>
    public int SideLeverLearnedBins => sideLeverBinLearned.Count(b => b);
    /// <summary>Blobs inside lever A's tight zone in the last cluster frame (diagnostics).</summary>
    public int SideLeverZoneBlobCount { get; private set; }

    private static int SideLeverBinIndex(double phaseDegrees)
    {
        var p = phaseDegrees % 360.0;
        if (p < 0) p += 360.0;
        return Math.Min(SideLeverBinCount - 1, (int)(p / (360.0 / SideLeverBinCount)));
    }

    private void SetSideLeverBin(double phaseDegrees, double restArea)
    {
        var bin = SideLeverBinIndex(phaseDegrees);
        sideLeverBinRest[bin] = restArea;
        sideLeverBinAnchor[bin] = restArea;
        sideLeverBinLearned[bin] = true;
        sideLeverRestContrast = restArea;
        sideLeverActiveRest = restArea;
        sideLeverReleaseRatio = SideLeverReleaseRatio;
        sideLeverRestPhaseDegrees = phaseDegrees;
        sideLeverBaselineReady = true;
    }

    private static double ComputeSideLeverReleaseRatio(double nearestDistDegrees)
        => SideLeverReleaseRatio - 0.05 * Math.Clamp((nearestDistDegrees - 15.0) / 90.0, 0.0, 1.0);

    private (double? ExpectedRest, double? ConservativeRest, double NearestDistDegrees) EstimateSideLeverRestProfile(double phaseDegrees)
    {
        if (!sideLeverBaselineReady) return (null, null, 180.0);
        var bin = SideLeverBinIndex(phaseDegrees);
        if (sideLeverBinLearned[bin])
        {
            var r = sideLeverBinRest[bin];
            return (r, r, 0.0);
        }

        int loBin = -1, loSteps = SideLeverBinCount;
        int hiBin = -1, hiSteps = SideLeverBinCount;
        for (var d = 1; d < SideLeverBinCount; d++)
        {
            var lo = (bin - d + SideLeverBinCount) % SideLeverBinCount;
            if (loBin < 0 && sideLeverBinLearned[lo]) { loBin = lo; loSteps = d; }
            var hi = (bin + d) % SideLeverBinCount;
            if (hiBin < 0 && sideLeverBinLearned[hi]) { hiBin = hi; hiSteps = d; }
            if (loBin >= 0 && hiBin >= 0) break;
        }

        if (loBin < 0 && hiBin < 0) return (null, null, 180.0);

        var minSteps = Math.Min(loSteps, hiSteps);
        var nearestDistDeg = minSteps * (360.0 / SideLeverBinCount);
        var nearestVal = loSteps < hiSteps
            ? sideLeverBinRest[loBin]
            : hiSteps < loSteps
                ? sideLeverBinRest[hiBin]
                : 0.5 * (sideLeverBinRest[loBin] + sideLeverBinRest[hiBin]);

        if (loBin >= 0 && hiBin >= 0 && loBin != hiBin && loSteps + hiSteps <= 10)
        {
            var t = (double)loSteps / (loSteps + hiSteps);
            var interp = (1.0 - t) * sideLeverBinRest[loBin] + t * sideLeverBinRest[hiBin];
            var minBracket = Math.Min(sideLeverBinRest[loBin], sideLeverBinRest[hiBin]);
            var conservative = Math.Min(interp, Math.Max(minBracket, interp * 0.85));
            return (interp, conservative, nearestDistDeg);
        }

        var frac = Math.Clamp((nearestDistDeg - 15.0) / 90.0, 0.0, 1.0);
        var atten = 1.0 + (0.70 - 1.0) * frac;
        return (nearestVal, nearestVal * atten, nearestDistDeg);
    }

    /// <summary>Cluster-mode area at/below which lever A counts as pulled down at the current wheel angle.</summary>
    public double SideLeverOccludeThreshold => Math.Max(18.0, sideLeverActiveRest * SideLeverOccludeRatio);
    /// <summary>Cluster-mode area at/above which a pulled lever A releases at the current wheel angle.</summary>
    public double SideLeverReleaseThreshold => Math.Max(25.0, sideLeverActiveRest * sideLeverReleaseRatio);

    // Pinhole optics: camera right (u > 1) sees physical top-left stalk (C + E);
    // camera left (u < 0) sees physical top-right stalk (D + F).
    private readonly PaddleKnobState rightImageStalk = new(new(2.04, 1.96));
    private readonly PaddleKnobState leftImageStalk = new(new(-0.96, 2.16));

    private bool calibrateNeutralPending;
    private long lastLockedUs;
    private double lockedAvgEdge;
    private int lockedWidth;
    private int lockedHeight;
    private bool hasPreviousPhase;
    private double previousPhaseDegrees;

    public CarMechanismFrameState Current { get; private set; } = CarMechanismFrameState.Empty();
    public CarMechanismConfig Config => config;

    public CarMechanismDecoder(CarMechanismConfig? config = null)
    {
        this.config = config ?? new();
    }

    public void UpdateConfig(CarMechanismConfig newConfig) =>
        config = newConfig ?? throw new ArgumentNullException(nameof(newConfig));

    public void CalibrateNeutral() => calibrateNeutralPending = true;

    public void Reset()
    {
        pullRestU = 0.02;
        pullPosition = 0;
        pullMotionConfirmCount = 0;
        pullHoldConfirmCount = 0;
        missingPullFrames = 0;
        pullActive = false;
        pullArmed = true;
        sideLeverRestContrast = 40.0;
        sideLeverActiveRest = 40.0;
        sideLeverReleaseRatio = SideLeverReleaseRatio;
        sideLeverRestPhaseDegrees = 0;
        sideLeverWarmupStartPhase = 0;
        sideLeverWarmupCount = 0;
        sideLeverLowCandidateFrames = 0;
        sideLeverWarmupSamples.Clear();
        sideLeverWarmupBin = -1;
        Array.Clear(sideLeverBinRest);
        Array.Clear(sideLeverBinAnchor);
        Array.Clear(sideLeverBinLearned);
        sideLeverAnchorUv = NominalSideLeverUv;
        sideLeverAnchorSeeded = false;
        sideLeverBaselineReady = false;
        sideLeverActive = false;
        sideLeverTransitionCount = 0;
        rightImageStalk.Reset();
        leftImageStalk.Reset();
        lastLockedUs = 0;
        lockedAvgEdge = 0;
        lockedWidth = 0;
        lockedHeight = 0;
        hasPreviousPhase = false;
        previousPhaseDegrees = 0;
        Current = CarMechanismFrameState.Empty();
    }

    public static bool TryComputeGravityPhaseDegrees(Vector3 gravity, out double phaseDegrees)
    {
        phaseDegrees = 0;
        if (!float.IsFinite(gravity.X) || !float.IsFinite(gravity.Y) || !float.IsFinite(gravity.Z)) return false;
        var magnitude = gravity.Length();
        var projection = Math.Sqrt(gravity.Y * gravity.Y + gravity.Z * gravity.Z);
        if (magnitude is < 0.7f or > 1.3f || projection < 0.35) return false;
        phaseDegrees = Math.Atan2(gravity.Z, gravity.Y) * 180.0 / Math.PI;
        return true;
    }

    public static double ShortestSignedDegrees(double aDegrees, double bDegrees)
    {
        var diff = (aDegrees - bDegrees) % 360.0;
        if (diff > 180.0) diff -= 360.0;
        else if (diff <= -180.0) diff += 360.0;
        return diff;
    }

    public CarMechanismFrameState CheckFresh(long nowUs)
    {
        if (lastLockedUs > 0 && (nowUs < lastLockedUs || nowUs - lastLockedUs > config.HoldBridgeUs))
        {
            ReleaseHeldStates();
            Current = CarMechanismFrameState.Empty(lastLockedUs, "IrExpired");
        }
        return Current;
    }

    public CarMechanismFrameState Update(ReadOnlySpan<byte> pixels, int width, int height,
        double? wheelPhaseDegrees, long sourceUs,
        double wheelAngularSpeedDps = 0, double framePhaseSpanDegrees = 0)
    {
        if (sourceUs <= 0) throw new ArgumentOutOfRangeException(nameof(sourceUs));
        if (wheelPhaseDegrees is not double phase || !double.IsFinite(phase))
        {
            return BridgeOrExpire(sourceUs, "NoImuOrientation");
        }

        var phaseJumpDeg = hasPreviousPhase ? Math.Abs(ShortestSignedDegrees(phase, previousPhaseDegrees)) : 0.0;
        var isRotatingFast = Math.Abs(wheelAngularSpeedDps) > 45.0
            || framePhaseSpanDegrees > 8.0
            || phaseJumpDeg > 10.0;
        var isRotatingModerately = isRotatingFast
            || Math.Abs(wheelAngularSpeedDps) > 20.0
            || framePhaseSpanDegrees > 4.0
            || phaseJumpDeg > 4.0;

        var raw = IrMarkerGeometry.AnalyzeAdaptive(pixels, width, height);
        var oriented = IrMarkerGeometry.Orient(raw, -phase);
        if (oriented.Reference is not { } reference)
        {
            return BridgeOrExpire(sourceUs, oriented.Status);
        }

        if (AffineSquareMap.FromCorners(reference.Corners) is not { } affine)
        {
            return BridgeOrExpire(sourceUs, "DegenerateHomography");
        }

        var avgEdge = AverageEdgeLength(reference.Corners);
        if (lockedAvgEdge > 0 && width == lockedWidth && height == lockedHeight
            && sourceUs >= lastLockedUs && sourceUs - lastLockedUs <= 1_500_000
            && (avgEdge < lockedAvgEdge * 0.68 || avgEdge > lockedAvgEdge * 1.42))
        {
            return BridgeOrExpire(sourceUs, "ReferenceScaleJump");
        }

        lockedAvgEdge = lockedAvgEdge > 0 && width == lockedWidth && height == lockedHeight
            ? 0.85 * lockedAvgEdge + 0.15 * avgEdge
            : avgEdge;
        lockedWidth = width;
        lockedHeight = height;
        lastLockedUs = sourceUs;
        hasPreviousPhase = true;
        previousPhaseDegrees = phase;

        var p99 = IrMarkerGeometry.Percentile99(pixels);
        var bg = SampleDarkBackground(pixels, width, height, affine);
        var cornerRadius = Math.Max(2.2, avgEdge * 0.44);
        Span<(double X, double Y, double Radius)> masks =
        [
            (reference.Corners[0].X, reference.Corners[0].Y, cornerRadius),
            (reference.Corners[1].X, reference.Corners[1].Y, cornerRadius),
            (reference.Corners[2].X, reference.Corners[2].Y, cornerRadius),
            (reference.Corners[3].X, reference.Corners[3].Y, cornerRadius)
        ];

        var lowThreshold = (byte)Math.Clamp(bg + Math.Max(8, (p99 - bg) / 14), 10, 50);
        var peripheralBlobs = IrMarkerGeometry.ExtractMaskedComponents(pixels, width, height, lowThreshold, masks);
        var scale320 = (320.0 * 240.0) / (width * height);
        var markers = new List<Marker>(peripheralBlobs.Count);
        foreach (var b in peripheralBlobs)
        {
            if (b.Clipped) continue;
            var uv = affine.ToUv(new(b.X, b.Y));
            // Exclude residual glare inside the 4-corner reference square.
            if (uv.X is >= -0.45 and <= 1.45 && uv.Y is >= -0.45 and <= 1.45) continue;
            var r = RadiusFromCenter(uv);
            var (minR, maxR) = ComputeRadialBounds(b, affine, r);
            markers.Add(new(uv.X, uv.Y, r, minR, maxR, b.Area, b.Area * scale320, b.Peak));
        }

        // B: Right pull-cord. Real sticker sits at v in [-1.45, -1.15] with >=2 native pixels (rejects 1px speckles).
        var bMarkers = markers.Where(m =>
            m.U is >= -2.35 and <= 0.55
            && m.V is >= -1.82 and <= -0.88
            && m.Peak >= bg + 8
            && m.Pixels >= 2).ToArray();
        Marker? bestB = bMarkers.Length > 0
            ? bMarkers.MaxBy(m => Math.Max(1, m.Peak - bg) * Math.Sqrt(Math.Max(16.0, m.Area320)))
            : null;

        // C/E (camera right, u > 1.3) & D/F (camera left, u < -0.3), excluding the large central column block (u ~ 0.6, v ~ 2.2, area320 > 2000).
        var minStalkPixels = Math.Min(width, height) <= 45 ? 2 : 3;
        var rightZone = markers.Where(m =>
                m.U is >= 1.30 and <= 4.15
                && m.V is >= 1.15 and <= 4.35
                && m.Pixels >= minStalkPixels
                && m.Area320 <= 1800.0
                && m.Peak >= Math.Max(26, bg + 16))
            .OrderByDescending(m => m.Peak * Math.Sqrt(m.Area320)).Take(3).OrderBy(m => m.R).ToArray();

        var leftZone = markers.Where(m =>
                m.U is >= -3.15 and <= -0.30
                && m.V is >= 1.15 and <= 4.35
                && m.Pixels >= minStalkPixels
                && m.Area320 <= 1800.0
                && m.Peak >= Math.Max(26, bg + 16))
            .OrderByDescending(m => m.Peak * Math.Sqrt(m.Area320)).Take(3).OrderBy(m => m.R).ToArray();

        var aMarker = markers
            .Where(m => m.U is >= 1.70 and <= 2.65 && m.V is >= -1.50 and <= -0.65 && m.Area320 >= 80.0 && m.Peak >= bg + 10)
            .OrderByDescending(m => m.Peak)
            .FirstOrDefault();
        var hasAMarker = aMarker.Peak > 0;
        var aContrast = SampleSideLeverContrast(pixels, width, height, affine, masks, markers, bg);

        return DecodeCore(
            sourceUs, phase, isRotatingFast, isRotatingModerately, isSpinningViolently: isRotatingFast,
            bg, p99, bestB, rightZone, leftZone, hasAMarker, aContrast,
            aObservedUv: null, extraPeripheralHealthy: false, isClusterMode: false);
    }

    /// <summary>
    /// Decodes all Labo Car mechanisms (A–F) directly from 320x240 Joy-Con MCU hardware clusters (mcu_ir_mode = 0x06),
    /// bypassing low-resolution grayscale binning and multi-packet assembly lag.
    /// </summary>
    public CarMechanismFrameState UpdateFromClusters(IReadOnlyList<IrBlob> clusterBlobs, int width, int height,
        double? wheelPhaseDegrees, long sourceUs,
        double wheelAngularSpeedDps = 0, double framePhaseSpanDegrees = 0)
    {
        ArgumentNullException.ThrowIfNull(clusterBlobs);
        if (sourceUs <= 0) throw new ArgumentOutOfRangeException(nameof(sourceUs));
        if (wheelPhaseDegrees is not double phase || !double.IsFinite(phase))
            return BridgeOrExpire(sourceUs, "NoImuOrientation");

        var phaseJumpDeg = hasPreviousPhase ? Math.Abs(ShortestSignedDegrees(phase, previousPhaseDegrees)) : 0.0;
        var isRotatingFast = Math.Abs(wheelAngularSpeedDps) > 50.0
            || framePhaseSpanDegrees > 8.0
            || phaseJumpDeg > 10.0;
        var isRotatingModerately = isRotatingFast
            || Math.Abs(wheelAngularSpeedDps) > 20.0
            || framePhaseSpanDegrees > 4.0
            || phaseJumpDeg > 4.0;
        var isSpinningViolently = Math.Abs(wheelAngularSpeedDps) > 260.0
            || framePhaseSpanDegrees > 22.0
            || phaseJumpDeg > 28.0;

        var raw = IrMarkerGeometry.AnalyzeClusters(clusterBlobs, width, height);
        var oriented = IrMarkerGeometry.Orient(raw, -phase);
        if (oriented.Reference is not { } reference)
            return BridgeOrExpire(sourceUs, oriented.Status);

        if (AffineSquareMap.FromCorners(reference.Corners) is not { } affine)
            return BridgeOrExpire(sourceUs, "DegenerateHomography");

        var avgEdge = AverageEdgeLength(reference.Corners);
        if (lockedAvgEdge > 0 && width == lockedWidth && height == lockedHeight
            && sourceUs >= lastLockedUs && sourceUs - lastLockedUs <= 1_500_000
            && (avgEdge < lockedAvgEdge * 0.68 || avgEdge > lockedAvgEdge * 1.42))
        {
            return BridgeOrExpire(sourceUs, "ReferenceScaleJump");
        }

        lockedAvgEdge = lockedAvgEdge > 0 && width == lockedWidth && height == lockedHeight
            ? 0.85 * lockedAvgEdge + 0.15 * avgEdge
            : avgEdge;
        lockedWidth = width;
        lockedHeight = height;
        lastLockedUs = sourceUs;
        hasPreviousPhase = true;
        previousPhaseDegrees = phase;

        var cornerRadiusSq = Math.Pow(Math.Max(4.0, avgEdge * 0.42), 2);
        var scale320 = (320.0 * 240.0) / (width * height);
        var markers = new List<Marker>(oriented.Blobs.Count);
        byte maxPeak = 0;

        foreach (var b in oriented.Blobs)
        {
            if (b.Peak > maxPeak) maxPeak = b.Peak;
            if (b.Clipped || reference.BlobIds.Contains(b.Id)) continue;
            if (b.Area > 1400 || b.Peak < 74) continue;
            var nearCorner = false;
            foreach (var c in reference.Corners)
            {
                if ((b.X - c.X) * (b.X - c.X) + (b.Y - c.Y) * (b.Y - c.Y) <= cornerRadiusSq)
                {
                    nearCorner = true;
                    break;
                }
            }
            if (nearCorner) continue;

            var uv = affine.ToUv(new(b.X, b.Y));
            if (uv.X is >= -0.45 and <= 1.45 && uv.Y is >= -0.45 and <= 1.45) continue;
            var r = RadiusFromCenter(uv);
            var (minR, maxR) = ComputeRadialBounds(b, affine, r);
            markers.Add(new(uv.X, uv.Y, r, minR, maxR, b.Area, b.Area * scale320, b.Peak));
        }

        // Merge fragmented sub-clusters within 0.22 UV units (~5 px in 320x240).
        markers = MergeCloseFragments(markers);

        var bMarkers = markers.Where(m =>
            m.U is >= -2.45 and <= 0.55
            && m.V is >= -1.85 and <= -0.85
            && m.Area320 >= 18.0
            && m.Peak >= 80).ToArray();
        Marker? bestB = bMarkers.Length > 0
            ? bMarkers.MaxBy(m => m.Peak * Math.Sqrt(Math.Max(16.0, m.Area320)))
            : null;

        var rightZone = markers.Where(m =>
                m.U is >= 1.25 and <= 4.20
                && m.V is >= 1.10 and <= 4.40
                && m.Area320 is >= 16.0 and <= 1200.0
                && m.Peak >= 80)
            .OrderByDescending(m => m.Peak * Math.Sqrt(m.Area320)).Take(3).OrderBy(m => m.R).ToArray();

        var leftZone = markers.Where(m =>
                m.U is >= -3.20 and <= -0.25
                && m.V is >= 1.10 and <= 4.40
                && m.Area320 is >= 16.0 and <= 1200.0
                && m.Peak >= 80)
            .OrderByDescending(m => m.Peak * Math.Sqrt(m.Area320)).Take(3).OrderBy(m => m.R).ToArray();

        // Lever A's retroreflector sits on the rear housing plane at (u ≈ 2.13, v ≈ -1.05), staying within ±0.09 UV
        // across all 360° wheel angles and both key faces. Gating tightly around sideLeverAnchorUv excludes adjacent
        // slot/housing reflections (~80 px) so they neither inflate A's rest baseline nor mask lever pull-downs.
        var acceptRadius = sideLeverAnchorSeeded ? 0.28 : 0.36;
        var aZone = markers
            .Where(m => m.U is >= 1.76 and <= 2.50
                && m.V is >= -1.40 and <= -0.70
                && m.Area320 >= 10.0
                && m.Peak >= 74
                && Distance(new(m.U, m.V), sideLeverAnchorUv) <= acceptRadius)
            .ToArray();
        SideLeverZoneBlobCount = aZone.Length;
        Marker? pickedA = null;
        if (aZone.Length == 1)
        {
            pickedA = aZone[0];
        }
        else if (aZone.Length > 1)
        {
            var core = aZone.Where(m => Distance(new(m.U, m.V), sideLeverAnchorUv) <= 0.18).ToArray();
            pickedA = core.Length > 0
                ? core.MaxBy(m => m.Area320)
                : aZone.MinBy(m => Distance(new(m.U, m.V), sideLeverAnchorUv));
        }

        var aArea320 = pickedA?.Area320 ?? 0.0;
        var hasAMarker = aArea320 >= 24.0;
        var aContrast = aArea320;
        IrPoint? aObservedUv = pickedA is { } am ? new IrPoint(am.U, am.V) : null;
        var extraPeripheralHealthy = markers.Any(m =>
            m.Area320 >= 18.0
            && m.R is >= 1.15 and <= 4.35
            && Distance(new(m.U, m.V), sideLeverAnchorUv) > 0.65);

        return DecodeCore(
            sourceUs, phase, isRotatingFast, isRotatingModerately, isSpinningViolently,
            bg: 0, p99: Math.Max(maxPeak, (byte)120),
            bestB, rightZone, leftZone, hasAMarker, aContrast,
            aObservedUv, extraPeripheralHealthy, isClusterMode: true);
    }

    private void UpdateSideLeverAnchorUv(IrPoint? observedUv)
    {
        if (observedUv is not { } uv) return;
        var clampedU = Math.Clamp(uv.X, 1.92, 2.34);
        var clampedV = Math.Clamp(uv.Y, -1.24, -0.86);
        sideLeverAnchorUv = sideLeverAnchorSeeded
            ? new(0.90 * sideLeverAnchorUv.X + 0.10 * clampedU, 0.90 * sideLeverAnchorUv.Y + 0.10 * clampedV)
            : new(clampedU, clampedV);
        sideLeverAnchorSeeded = true;
    }

    private CarMechanismFrameState DecodeCore(
        long sourceUs,
        double phase,
        bool isRotatingFast,
        bool isRotatingModerately,
        bool isSpinningViolently,
        byte bg,
        byte p99,
        Marker? bestB,
        Marker[] rightZone,
        Marker[] leftZone,
        bool hasAMarker,
        double aContrast,
        IrPoint? aObservedUv,
        bool extraPeripheralHealthy,
        bool isClusterMode)
    {
        if (calibrateNeutralPending && !isRotatingModerately)
        {
            if (bestB is { U: >= -0.42 and <= 0.45 } bRest) pullRestU = bRest.U;
            if (IdentifyCenterStalkMarker(rightZone, rightImageStalk.RestPosition) is IrPoint rRest)
            {
                rightImageStalk.RestPosition = rRest;
                rightImageStalk.RestCandidate = rRest;
                rightImageStalk.RestWarmupCount = 2;
                rightImageStalk.RestPhaseDegrees = phase;
                rightImageStalk.RestInitialized = true;
            }
            if (IdentifyCenterStalkMarker(leftZone, leftImageStalk.RestPosition) is IrPoint lRest)
            {
                leftImageStalk.RestPosition = lRest;
                leftImageStalk.RestCandidate = lRest;
                leftImageStalk.RestWarmupCount = 2;
                leftImageStalk.RestPhaseDegrees = phase;
                leftImageStalk.RestInitialized = true;
            }
            if (isClusterMode)
            {
                if (!sideLeverActive && aContrast >= 28.0)
                {
                    if (sideLeverBaselineReady)
                    {
                        var prevExpected = EstimateSideLeverRestProfile(phase).ExpectedRest ?? sideLeverRestContrast;
                        var scale = Math.Clamp(aContrast / Math.Max(1.0, prevExpected), 0.55, 1.85);
                        for (var i = 0; i < SideLeverBinCount; i++)
                        {
                            if (!sideLeverBinLearned[i]) continue;
                            sideLeverBinRest[i] *= scale;
                            sideLeverBinAnchor[i] *= scale;
                        }
                    }
                    sideLeverWarmupSamples.Clear();
                    sideLeverWarmupCount = 0;
                    SetSideLeverBin(phase, aContrast);
                    UpdateSideLeverAnchorUv(aObservedUv);
                    sideLeverTransitionCount = 0;
                }
            }
            else if (aContrast >= 12.0)
            {
                sideLeverRestContrast = aContrast;
                sideLeverRestPhaseDegrees = phase;
                sideLeverBaselineReady = true;
                sideLeverActive = false;
                sideLeverTransitionCount = 0;
            }
            calibrateNeutralPending = false;
        }

        // B: Right pull-cord (analog 0..1 + debounced hold/pulse).
        // Unpulled B shifts between u = +0.22 and u = -0.35 across 360° wheel rotation due to 30° key pitch parallax.
        // Starting analog travel strictly below u = -0.46 eliminates 100% of steering-wheel brake crosstalk.
        var pullPulse = false;
        var confirmNeeded = Math.Max(1, config.ConfirmFrames);
        if (bestB is { } bMarker)
        {
            missingPullFrames = 0;
            var startU = Math.Min(pullRestU - 0.36, -0.46);
            var rawPull = bMarker.U >= startU ? 0.0 : Math.Clamp((startU - bMarker.U) / 1.12, 0.0, 1.0);

            if (pullPosition <= 0.001)
            {
                if (rawPull <= 0.0 || isRotatingFast)
                {
                    pullMotionConfirmCount = 0;
                    pullPosition = 0.0;
                }
                else if (++pullMotionConfirmCount >= confirmNeeded)
                {
                    pullPosition = rawPull;
                }
            }
            else
            {
                if (rawPull <= 0.0)
                {
                    pullPosition = 0.0;
                    pullMotionConfirmCount = 0;
                }
                else
                {
                    pullPosition = Math.Abs(rawPull - pullPosition) > 0.14
                        ? rawPull
                        : 0.65 * rawPull + 0.35 * pullPosition;
                }
            }

            if (!pullActive && pullPosition >= config.PullHoldThreshold && !isRotatingFast)
            {
                if (++pullHoldConfirmCount >= 1)
                {
                    pullActive = true;
                    pullHoldConfirmCount = 0;
                    if (pullArmed) { pullPulse = true; pullArmed = false; }
                }
            }
            else if (pullActive && pullPosition <= config.PullReleaseThreshold)
            {
                pullActive = false;
                pullArmed = true;
                pullHoldConfirmCount = 0;
            }
            else if (!pullActive && pullPosition <= config.PullReleaseThreshold)
            {
                pullArmed = true;
                pullHoldConfirmCount = 0;
            }
        }
        else if (++missingPullFrames >= 3)
        {
            pullPosition = 0.0;
            pullMotionConfirmCount = 0;
            pullHoldConfirmCount = 0;
            pullActive = false;
            pullArmed = true;
        }

        // A: Left side lever (service brake in primary driving layout).
        // In 320x240 MCU Clustering, A sits on the rear housing plane at (u ≈ 2.13, v ≈ -1.05): 2-frame (~50ms) brake
        // activation across all 360° wheel angles and active cornering (up to 260 °/s), plus instant 1-frame (~25ms)
        // release at any wheel angle or speed so the brake can never deadlock.
        // In legacy 40x30 grayscale mode, keep strict <=35° calm gating so 8x8 binned off-axis shading never false-triggers.
        var sideLeverChanged = false;
        var peripheralHealthy = bestB is not null || rightZone.Length > 0 || leftZone.Length > 0;
        if (isClusterMode)
        {
            var clusterPeripheralHealthy = peripheralHealthy || extraPeripheralHealthy;
            var (expectedRest, conservativeRest, nearestDistDeg) = EstimateSideLeverRestProfile(phase);
            if (expectedRest is double shownRest) sideLeverRestContrast = shownRest;
            if (conservativeRest is double actRest)
            {
                sideLeverActiveRest = actRest;
                sideLeverReleaseRatio = ComputeSideLeverReleaseRatio(nearestDistDeg);
            }

            if (sideLeverActive)
            {
                var releaseThreshold = conservativeRest is double cr
                    ? Math.Max(25.0, cr * ComputeSideLeverReleaseRatio(nearestDistDeg))
                    : 28.0;
                if (aContrast >= releaseThreshold)
                {
                    // Instant 1-frame brake release at any wheel angle or speed as soon as A's sticker area returns.
                    sideLeverActive = false;
                    sideLeverChanged = true;
                    sideLeverTransitionCount = 0;
                }
            }

            if (!sideLeverActive && !isRotatingFast && clusterPeripheralHealthy)
            {
                var bin = SideLeverBinIndex(phase);
                if (!sideLeverBaselineReady)
                {
                    // Prefer >= 36 px during initial startup so a pulled-down residual sliver (16..34 px) cannot seed
                    // a bogus baseline; fall back to >= 26 px only if 8 calm frames stay consistently dim.
                    var minSeedArea = sideLeverLowCandidateFrames >= 8 ? 26.0 : 36.0;
                    if (aContrast >= minSeedArea)
                    {
                        if (sideLeverWarmupSamples.Count == 0
                            || Math.Abs(ShortestSignedDegrees(phase, sideLeverWarmupStartPhase)) > 22.0)
                        {
                            sideLeverWarmupSamples.Clear();
                            sideLeverWarmupStartPhase = phase;
                        }

                        sideLeverWarmupSamples.Add(aContrast);
                        sideLeverWarmupCount = sideLeverWarmupSamples.Count;
                        if (sideLeverWarmupSamples.Count >= SideLeverInitialWarmupFrames)
                        {
                            sideLeverWarmupSamples.Sort();
                            var seedRest = sideLeverWarmupSamples[(sideLeverWarmupSamples.Count - 1) / 2];
                            SetSideLeverBin(phase, seedRest);
                            UpdateSideLeverAnchorUv(aObservedUv);
                            sideLeverWarmupSamples.Clear();
                            sideLeverWarmupCount = 0;
                        }
                    }
                    else
                    {
                        if (aContrast >= 26.0) sideLeverLowCandidateFrames++;
                        else sideLeverLowCandidateFrames = 0;
                        sideLeverWarmupSamples.Clear();
                        sideLeverWarmupCount = 0;
                    }
                }
                else if (sideLeverBinLearned[bin])
                {
                    if (aContrast >= Math.Max(28.0, (conservativeRest ?? sideLeverRestContrast) * 0.72))
                    {
                        sideLeverWarmupSamples.Clear();
                        sideLeverWarmupCount = 0;
                        var cur = sideLeverBinRest[bin];
                        var anchor = sideLeverBinAnchor[bin] > 0 ? sideLeverBinAnchor[bin] : cur;
                        if (aContrast > cur * 1.22)
                        {
                            // Hard-cap glare creep relative to the bin's clean anchor so even indefinite glare bursts
                            // can never push the occlusion threshold up into normal UP area.
                            sideLeverBinRest[bin] = Math.Min(
                                anchor * 1.32,
                                0.98 * cur + 0.02 * Math.Min(aContrast, cur * 1.12));
                        }
                        else
                        {
                            var alpha = aContrast < cur ? 0.12 : 0.06;
                            sideLeverBinRest[bin] = (1.0 - alpha) * cur + alpha * aContrast;
                            sideLeverBinAnchor[bin] = 0.96 * anchor + 0.04 * aContrast;
                            UpdateSideLeverAnchorUv(aObservedUv);
                        }
                    }
                }
                else if (nearestDistDeg <= 30.0)
                {
                    if (aContrast >= Math.Max(28.0, (conservativeRest ?? sideLeverRestContrast) * 0.72))
                    {
                        sideLeverWarmupSamples.Clear();
                        sideLeverWarmupCount = 0;
                        var cap = (expectedRest ?? sideLeverRestContrast) * 1.30;
                        SetSideLeverBin(phase, Math.Min(aContrast, cap));
                        UpdateSideLeverAnchorUv(aObservedUv);
                    }
                }
                else
                {
                    if (aContrast >= Math.Max(28.0, (conservativeRest ?? sideLeverRestContrast) * 0.62))
                    {
                        if (sideLeverWarmupSamples.Count == 0 || sideLeverWarmupBin != bin)
                        {
                            sideLeverWarmupSamples.Clear();
                            sideLeverWarmupBin = bin;
                        }

                        sideLeverWarmupSamples.Add(aContrast);
                        sideLeverWarmupCount = sideLeverWarmupSamples.Count;
                        if (sideLeverWarmupSamples.Count >= SideLeverFarAngleWarmupFrames)
                        {
                            sideLeverWarmupSamples.Sort();
                            var med = sideLeverWarmupSamples[(sideLeverWarmupSamples.Count - 1) / 2];
                            var cap = (expectedRest ?? sideLeverRestContrast) * 2.20;
                            SetSideLeverBin(phase, Math.Min(med, cap));
                            UpdateSideLeverAnchorUv(aObservedUv);
                            sideLeverWarmupSamples.Clear();
                            sideLeverWarmupCount = 0;
                        }
                    }
                    else
                    {
                        sideLeverWarmupSamples.Clear();
                        sideLeverWarmupCount = 0;
                    }
                }

                (expectedRest, conservativeRest, nearestDistDeg) = EstimateSideLeverRestProfile(phase);
                if (expectedRest is double updatedRest) sideLeverRestContrast = updatedRest;
                if (conservativeRest is double updatedAct)
                {
                    sideLeverActiveRest = updatedAct;
                    sideLeverReleaseRatio = ComputeSideLeverReleaseRatio(nearestDistDeg);
                }
            }

            if (!sideLeverActive && !sideLeverChanged)
            {
                if (isSpinningViolently || !clusterPeripheralHealthy)
                {
                    sideLeverTransitionCount = 0;
                }
                else if (conservativeRest is double occRest
                    && aContrast <= Math.Max(18.0, occRest * SideLeverOccludeRatio))
                {
                    var activateConfirm = Math.Max(2, confirmNeeded);
                    if (++sideLeverTransitionCount >= activateConfirm)
                    {
                        sideLeverActive = true;
                        sideLeverChanged = true;
                        sideLeverTransitionCount = 0;
                        sideLeverWarmupSamples.Clear();
                        sideLeverWarmupCount = 0;
                    }
                }
                else
                {
                    sideLeverTransitionCount = 0;
                }
            }
        }
        else if (isRotatingModerately)
        {
            sideLeverTransitionCount = 0;
        }
        else if (peripheralHealthy && p99 >= bg + 35)
        {
            if (!sideLeverBaselineReady)
            {
                if (aContrast >= 22.0 && hasAMarker)
                {
                    if (++sideLeverWarmupCount >= 3)
                    {
                        sideLeverRestContrast = aContrast;
                        sideLeverRestPhaseDegrees = phase;
                        sideLeverBaselineReady = true;
                    }
                }
                else
                {
                    sideLeverWarmupCount = 0;
                }
            }
            else if (!sideLeverActive && (hasAMarker || aContrast >= 18.0)
                && Math.Abs(ShortestSignedDegrees(phase, sideLeverRestPhaseDegrees)) <= 35.0)
            {
                sideLeverRestContrast = 0.90 * sideLeverRestContrast + 0.10 * aContrast;
            }

            var withinSideLeverViewCone = sideLeverBaselineReady
                && Math.Abs(ShortestSignedDegrees(phase, sideLeverRestPhaseDegrees)) <= 35.0;

            if (withinSideLeverViewCone)
            {
                var occludedNow = !hasAMarker && aContrast <= Math.Min(9.0, sideLeverRestContrast * 0.28);
                var visibleNow = hasAMarker || aContrast >= Math.Max(12.0, sideLeverRestContrast * 0.36);

                if (!sideLeverActive && occludedNow)
                {
                    if (++sideLeverTransitionCount >= confirmNeeded)
                    {
                        sideLeverActive = true;
                        sideLeverChanged = true;
                        sideLeverTransitionCount = 0;
                    }
                }
                else if (sideLeverActive && visibleNow)
                {
                    if (++sideLeverTransitionCount >= confirmNeeded)
                    {
                        sideLeverActive = false;
                        sideLeverChanged = true;
                        sideLeverTransitionCount = 0;
                    }
                }
                else
                {
                    sideLeverTransitionCount = 0;
                }
            }
            else
            {
                sideLeverTransitionCount = 0;
            }
        }

        // C/D paddles + E/F 4-state Gray-code rotary knobs
        var leftFallback = config.SwapLeftRightPaddles ? config.RightKnobSinglePulseFallback : config.LeftKnobSinglePulseFallback;
        var rightFallback = config.SwapLeftRightPaddles ? config.LeftKnobSinglePulseFallback : config.RightKnobSinglePulseFallback;

        var rightStalkOut = UpdateStalk(rightImageStalk, rightZone, bg, phase, isRotatingFast, isRotatingModerately, leftFallback);
        var leftStalkOut = UpdateStalk(leftImageStalk, leftZone, bg, phase, isRotatingFast, isRotatingModerately, rightFallback);

        var (cOut, dOut) = config.SwapLeftRightPaddles ? (leftStalkOut, rightStalkOut) : (rightStalkOut, leftStalkOut);

        return Current = new(
            sourceUs,
            true,
            isRotatingFast ? "LockedMotionGated" : "Locked",
            pullPosition,
            pullActive,
            pullPulse,
            sideLeverActive,
            sideLeverChanged,
            cOut.Travel,
            cOut.Active,
            cOut.PaddlePulse,
            cOut.KnobCode,
            cOut.KnobStep,
            dOut.Travel,
            dOut.Active,
            dOut.PaddlePulse,
            dOut.KnobCode,
            dOut.KnobStep,
            bg,
            aContrast);
    }

    private (double Travel, bool Active, bool PaddlePulse, int? KnobCode, KnobStep KnobStep) UpdateStalk(
        PaddleKnobState state, Marker[] rawZone, byte bg, double phaseDegrees,
        bool isRotatingFast, bool isRotatingModerately, bool singlePulseFallback)
    {
        if (isRotatingFast)
        {
            state.PaddleConfirmCount = 0;
            state.CandidateCount = 0;
            if (state.RestInitialized && Math.Abs(ShortestSignedDegrees(phaseDegrees, state.RestPhaseDegrees)) > 16.0)
            {
                state.RestInitialized = false;
                state.RestWarmupCount = 0;
                state.ConfirmedCode = null;
                state.CandidateCode = null;
            }
            return (state.Travel, state.Active, false, state.ConfirmedCode, KnobStep.None);
        }

        // If RestPosition is already anchored, reject stray peripheral noise far from the stalk cluster.
        var zone = state.RestInitialized
            ? rawZone.Where(m => Distance(new(m.U, m.V), state.RestPosition) <= 1.25).ToArray()
            : rawZone;

        var anchor = state.RestInitialized ? state.RestPosition : state.NominalRest;
        var nominalR1 = Math.Sqrt((anchor.X - 0.5) * (anchor.X - 0.5) + (anchor.Y - 0.5) * (anchor.Y - 0.5));
        IrPoint? s1 = null;
        byte s1Peak = 0;
        int s1Pixels = 0;
        int? rawCode = null;

        if (zone.Length == 3)
        {
            s1 = new(zone[1].U, zone[1].V);
            s1Peak = zone[1].Peak;
            s1Pixels = zone[1].Pixels;
            rawCode = 1; // 111
        }
        else if (zone.Length == 2)
        {
            var envMin = Math.Min(zone[0].MinR, zone[1].MinR);
            var envMax = Math.Max(zone[0].MaxR, zone[1].MaxR);
            var rMid = 0.5 * (zone[0].R + zone[1].R);
            if (envMax - envMin > 1.38)
            {
                // Two adjacent slots merged into one larger cluster while the 3rd slot stayed separate -> 111
                var heavier = zone[0].Area320 >= zone[1].Area320 ? zone[0] : zone[1];
                s1 = new(heavier.U, heavier.V);
                s1Peak = Math.Max(zone[0].Peak, zone[1].Peak);
                s1Pixels = zone[0].Pixels + zone[1].Pixels;
                rawCode = 1;
            }
            else if (rMid >= nominalR1 - 0.02)
            {
                s1 = new(zone[0].U, zone[0].V);
                s1Peak = zone[0].Peak;
                s1Pixels = zone[0].Pixels;
                rawCode = 0; // 011 (center + outer)
            }
            else
            {
                s1 = new(zone[1].U, zone[1].V);
                s1Peak = zone[1].Peak;
                s1Pixels = zone[1].Pixels;
                rawCode = 2; // 110 (inner + center)
            }
        }
        else if (zone.Length == 1)
        {
            s1 = new(zone[0].U, zone[0].V);
            s1Peak = zone[0].Peak;
            s1Pixels = zone[0].Pixels;
            var radialSpan = zone[0].MaxR - zone[0].MinR;
            var midR = 0.5 * (zone[0].MinR + zone[0].MaxR);
            if (radialSpan >= 1.32)
                rawCode = 1; // 111 merged into 1 elongated radial cluster
            else if (radialSpan >= 0.72)
                rawCode = midR >= nominalR1 ? 0 : 2; // 011 or 110 merged into 1 radial cluster
            else
                rawCode = 3; // 010 (center only)
        }

        // Illumination dropout (zone.Length == 0) is NEVER a paddle pull!
        // After >4 missed frames, re-anchor RestPosition when the stalk next appears instead of firing a stale jump.
        if (s1 is not { } center)
        {
            state.MissingFrames++;
            if (state.MissingFrames > 4)
            {
                state.RestInitialized = false;
                state.RestWarmupCount = 0;
                state.ConfirmedCode = null;
                state.CandidateCode = null;
                state.CandidateCount = 0;
            }
            state.PaddleConfirmCount = 0;
            state.Travel = 0.0;
            state.Active = false;
            state.Armed = true;
            return (0.0, false, false, state.ConfirmedCode, KnobStep.None);
        }

        state.MissingFrames = 0;

        // Re-anchor stalk resting position and knob visibility baseline if wheel angle changed substantially.
        if (state.RestInitialized && !state.Active
            && Math.Abs(ShortestSignedDegrees(phaseDegrees, state.RestPhaseDegrees)) > 16.0)
        {
            state.RestInitialized = false;
            state.RestWarmupCount = 0;
            state.ConfirmedCode = null;
            state.CandidateCode = null;
            state.CandidateCount = 0;
        }

        if (!state.RestInitialized)
        {
            if (state.RestWarmupCount == 0 || Distance(center, state.RestCandidate) > 0.22)
            {
                state.RestCandidate = center;
                state.RestWarmupCount = 1;
                state.RestPhaseDegrees = phaseDegrees;
            }
            else
            {
                state.RestCandidate = new(0.5 * (state.RestCandidate.X + center.X), 0.5 * (state.RestCandidate.Y + center.Y));
                state.RestWarmupCount++;
                state.RestPhaseDegrees = phaseDegrees;
                if (state.RestWarmupCount >= 2)
                {
                    state.RestPosition = state.RestCandidate;
                    state.RestInitialized = true;
                }
            }
            state.Travel = 0.0;
            state.PaddleConfirmCount = 0;
        }

        var dist = state.RestInitialized ? Distance(center, state.RestPosition) : 0.0;
        var tangentialDist = 0.0;
        if (state.RestInitialized)
        {
            var rx = state.NominalRest.X - 0.5;
            var ry = state.NominalRest.Y - 0.5;
            var rLen = Math.Sqrt(rx * rx + ry * ry);
            if (rLen > 1e-4)
            {
                // Area-weighted centroid across the stalk cluster: radial knob changes (s0/s1/s2) have zero
                // tangential component, so merged or unmerged knob transitions never false-trigger paddles.
                double wSum = 0, wU = 0, wV = 0;
                foreach (var m in zone)
                {
                    var w = Math.Max(1.0, m.Area320);
                    wSum += w; wU += m.U * w; wV += m.V * w;
                }
                var trackPt = wSum > 0 ? new IrPoint(wU / wSum, wV / wSum) : center;
                tangentialDist = Math.Abs((trackPt.X - state.RestPosition.X) * (-ry / rLen)
                    + (trackPt.Y - state.RestPosition.Y) * (rx / rLen));
            }
        }
        if (state.RestInitialized && tangentialDist <= 0.12 && dist <= 0.25 && !isRotatingModerately)
        {
            state.RestPosition = new(0.85 * state.RestPosition.X + 0.15 * center.X,
                0.85 * state.RestPosition.Y + 0.15 * center.Y);
            state.RestPhaseDegrees = phaseDegrees;
        }

        var travel = state.RestInitialized && s1Pixels >= 2 && s1Peak >= Math.Max(28, bg + 18) && dist <= 1.25
            ? Math.Clamp((tangentialDist - 0.16) / 0.34, 0.0, 1.0)
            : 0.0;
        state.Travel = travel;

        var paddlePulse = false;
        var confirmNeeded = Math.Max(1, config.ConfirmFrames);
        if (!state.Active && travel >= config.PaddleHoldThreshold && !isRotatingModerately)
        {
            if (++state.PaddleConfirmCount >= confirmNeeded)
            {
                state.Active = true;
                state.PaddleConfirmCount = 0;
                if (state.Armed) { paddlePulse = true; state.Armed = false; }
            }
        }
        else if (travel <= config.PaddleReleaseThreshold)
        {
            state.Active = false;
            state.Armed = true;
            state.PaddleConfirmCount = 0;
        }
        else if (!state.Active)
        {
            state.PaddleConfirmCount = 0;
        }

        // Freeze knob transitions while paddle is pulled or wheel is moving, and require strong stalk markers.
        var knobStep = KnobStep.None;
        var knobMarkersStrong = zone.All(m => m.Peak >= bg + 16);
        if (state.RestInitialized && !isRotatingModerately && travel <= 0.18 && knobMarkersStrong && rawCode is int observed)
        {
            if (state.CandidateCode == observed) state.CandidateCount++;
            else { state.CandidateCode = observed; state.CandidateCount = 1; }

            var knobConfirm = Math.Max(2, config.KnobConfirmFrames);
            if (state.CandidateCount >= knobConfirm)
            {
                if (state.ConfirmedCode is not int previous)
                {
                    state.ConfirmedCode = observed;
                }
                else if (observed != previous)
                {
                    var diff = (observed - previous + 4) & 3;
                    if (singlePulseFallback)
                    {
                        state.ConfirmedCode = observed;
                        knobStep = KnobStep.Clockwise;
                    }
                    else if (diff == 1)
                    {
                        state.ConfirmedCode = observed;
                        knobStep = KnobStep.Clockwise;
                    }
                    else if (diff == 3)
                    {
                        state.ConfirmedCode = observed;
                        knobStep = KnobStep.CounterClockwise;
                    }
                }
            }
        }
        else if (isRotatingModerately)
        {
            state.CandidateCount = 0;
        }

        return (state.Travel, state.Active, paddlePulse, state.ConfirmedCode, knobStep);
    }

    private static double RadiusFromCenter(IrPoint uv) =>
        Math.Sqrt((uv.X - 0.5) * (uv.X - 0.5) + (uv.Y - 0.5) * (uv.Y - 0.5));

    private static (double MinR, double MaxR) ComputeRadialBounds(IrBlob b, AffineSquareMap affine, double centerR)
    {
        var minR = centerR;
        var maxR = centerR;
        ReadOnlySpan<(double X, double Y)> corners =
        [
            (b.Left, b.Top), (b.Right, b.Top), (b.Right, b.Bottom), (b.Left, b.Bottom)
        ];
        foreach (var (x, y) in corners)
        {
            var r = RadiusFromCenter(affine.ToUv(new(x, y)));
            if (r < minR) minR = r;
            if (r > maxR) maxR = r;
        }
        return (minR, maxR);
    }

    private static List<Marker> MergeCloseFragments(List<Marker> input)
    {
        if (input.Count <= 1) return input;
        var used = new bool[input.Count];
        var merged = new List<Marker>(input.Count);
        for (var i = 0; i < input.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var cur = input[i];
            for (var j = i + 1; j < input.Count; j++)
            {
                if (used[j]) continue;
                var other = input[j];
                var du = cur.U - other.U;
                var dv = cur.V - other.V;
                if (du * du + dv * dv > 0.22 * 0.22) continue;
                used[j] = true;
                var totalPx = cur.Pixels + other.Pixels;
                var totalA320 = cur.Area320 + other.Area320;
                var u = (cur.U * cur.Area320 + other.U * other.Area320) / Math.Max(1.0, totalA320);
                var v = (cur.V * cur.Area320 + other.V * other.Area320) / Math.Max(1.0, totalA320);
                var r = RadiusFromCenter(new(u, v));
                cur = new(u, v, r, Math.Min(cur.MinR, other.MinR), Math.Max(cur.MaxR, other.MaxR),
                    totalPx, totalA320, Math.Max(cur.Peak, other.Peak));
            }
            merged.Add(cur);
        }
        return merged;
    }

    private static double Distance(IrPoint a, IrPoint b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static IrPoint? IdentifyCenterStalkMarker(Marker[] zone, IrPoint currentRest)
    {
        if (zone.Length == 0) return null;
        if (zone.Length == 3) return new(zone[1].U, zone[1].V);
        if (zone.Length == 1) return new(zone[0].U, zone[0].V);
        var d0 = (zone[0].U - currentRest.X) * (zone[0].U - currentRest.X) + (zone[0].V - currentRest.Y) * (zone[0].V - currentRest.Y);
        var d1 = (zone[1].U - currentRest.X) * (zone[1].U - currentRest.X) + (zone[1].V - currentRest.Y) * (zone[1].V - currentRest.Y);
        var pick = d0 <= d1 ? zone[0] : zone[1];
        return new(pick.U, pick.V);
    }

    private static byte SampleDarkBackground(ReadOnlySpan<byte> pixels, int width, int height, AffineSquareMap affine)
    {
        ReadOnlySpan<(double U, double V)> probes = [(-1.6, 0.3), (2.5, 0.3), (0.5, -2.0), (0.5, 2.9), (-0.7, -0.4)];
        Span<byte> samples = stackalloc byte[probes.Length];
        var count = 0;
        foreach (var (u, v) in probes)
        {
            var pt = affine.ToImage(u, v);
            var x = (int)Math.Round(pt.X);
            var y = (int)Math.Round(pt.Y);
            if (x >= 0 && x < width && y >= 0 && y < height)
                samples[count++] = pixels[y * width + x];
        }
        if (count == 0) return 5;
        samples[..count].Sort();
        return samples[count / 2];
    }

    private static double SampleSideLeverContrast(ReadOnlySpan<byte> pixels, int width, int height,
        AffineSquareMap affine, ReadOnlySpan<(double X, double Y, double Radius)> masks,
        List<Marker> markers, byte bg)
    {
        byte peak = 0;
        foreach (var m in markers)
            if (m.U is >= 1.65 and <= 2.65 && m.V is >= -1.55 and <= -0.55)
                peak = Math.Max(peak, m.Peak);

        ReadOnlySpan<double> us = [1.90, 2.02, 2.13, 2.24, 2.35];
        ReadOnlySpan<double> vs = [-1.22, -1.11, -1.02, -0.92];
        foreach (var u in us)
        foreach (var v in vs)
        {
            var pt = affine.ToImage(u, v);
            var x = (int)Math.Round(pt.X);
            var y = (int)Math.Round(pt.Y);
            if (x < 0 || x >= width || y < 0 || y >= height) continue;
            var excluded = false;
            foreach (var (cx, cy, r) in masks)
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r) { excluded = true; break; }
            if (!excluded) peak = Math.Max(peak, pixels[y * width + x]);
        }

        return Math.Max(0, peak - bg);
    }

    private static double AverageEdgeLength(IReadOnlyList<IrPoint> corners)
    {
        var sum = 0.0;
        for (var i = 0; i < 4; i++)
        {
            var a = corners[i]; var b = corners[(i + 1) % 4];
            sum += Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        }
        return sum / 4.0;
    }

    private CarMechanismFrameState BridgeOrExpire(long sourceUs, string status)
    {
        var canBridge = lastLockedUs > 0 && sourceUs >= lastLockedUs && sourceUs - lastLockedUs <= config.HoldBridgeUs;
        if (!canBridge) ReleaseHeldStates();
        return Current = Current with
        {
            ReferenceLocked = canBridge,
            GeometryStatus = canBridge ? $"Bridged:{status}" : status,
            PullPosition = canBridge ? pullPosition : 0,
            PullActive = canBridge && pullActive,
            PullPulse = false,
            SideLeverActive = canBridge && sideLeverActive,
            SideLeverChanged = false,
            LeftPaddlePulse = false,
            LeftKnobStep = KnobStep.None,
            RightPaddlePulse = false,
            RightKnobStep = KnobStep.None
        };
    }

    private void ReleaseHeldStates()
    {
        pullPosition = 0;
        pullMotionConfirmCount = 0;
        pullHoldConfirmCount = 0;
        missingPullFrames = 0;
        pullActive = false;
        pullArmed = true;
        // Never reset sideLeverActive here: A is a bistable mechanical toggle (PulseOnBothEdges);
        // resetting sideLeverActive on a brief IR expiry desynchronizes lever state and fires phantom parking-brake pulses on re-lock!
        sideLeverTransitionCount = 0;
        rightImageStalk.Travel = 0; rightImageStalk.Active = false; rightImageStalk.Armed = true; rightImageStalk.PaddleConfirmCount = 0;
        leftImageStalk.Travel = 0; leftImageStalk.Active = false; leftImageStalk.Armed = true; leftImageStalk.PaddleConfirmCount = 0;
    }
}
