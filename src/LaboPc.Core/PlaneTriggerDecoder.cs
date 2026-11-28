namespace LaboPc.Core;

public sealed record PlaneTriggerState(
    long SourceUs,
    bool ReferenceLocked,
    bool TriggerActive,
    bool TriggerPulse,
    double DisplacementPx,
    double TriggerArea,
    int ClusterCount)
{
    public static PlaneTriggerState Empty(long sourceUs = 0) =>
        new(sourceUs, false, false, false, 0, 0, 0);
}

/// <summary>
/// Decodes the Labo Toy-Con 03 Plane front index-finger trigger ("射击键") from low-rate
/// 320x240 MCU hardware clusters (mcu_ir_mode = 0x06) inside the Plane joystick shaft.
/// Self-calibrates resting relative offset from the central T-reference so both key insertion
/// faces and aged cardboard offsets work automatically.
/// </summary>
public sealed class PlaneTriggerDecoder
{
    private const long HoldBridgeUs = 750_000;
    private const int ConfirmFrames = 2;

    private bool baselineReady;
    private bool calibratePending;
    private bool restHasTrigger;
    private double restDx;
    private double restDy;
    private double restArea;
    private double candDx;
    private double candDy;
    private double candArea;
    private int warmupWithTrigger;
    private int warmupWithoutTrigger;
    private bool triggerActive;
    private bool triggerArmed = true;
    private int pressConfirmCount;
    private int missingTriggerFrames;
    private int staticUnexpectedTriggerFrames;
    private long lastLockedUs;

    public PlaneTriggerState Current { get; private set; } = PlaneTriggerState.Empty();

    public void CalibrateRest() => calibratePending = true;

    public void Reset()
    {
        baselineReady = false;
        calibratePending = false;
        restHasTrigger = false;
        restDx = restDy = restArea = 0;
        candDx = candDy = candArea = 0;
        warmupWithTrigger = warmupWithoutTrigger = 0;
        triggerActive = false;
        triggerArmed = true;
        pressConfirmCount = 0;
        missingTriggerFrames = 0;
        staticUnexpectedTriggerFrames = 0;
        lastLockedUs = 0;
        Current = PlaneTriggerState.Empty();
    }

    public PlaneTriggerState CheckFresh(long nowUs)
    {
        if (lastLockedUs > 0 && (nowUs < lastLockedUs || nowUs - lastLockedUs > HoldBridgeUs))
        {
            triggerActive = false;
            triggerArmed = true;
            pressConfirmCount = 0;
            Current = PlaneTriggerState.Empty(lastLockedUs);
        }
        return Current;
    }

    public PlaneTriggerState UpdateFromClusters(
        IReadOnlyList<IrBlob> clusterBlobs,
        long sourceUs,
        bool isMovingFast = false)
    {
        ArgumentNullException.ThrowIfNull(clusterBlobs);
        if (sourceUs <= 0) throw new ArgumentOutOfRangeException(nameof(sourceUs));

        // 1. Identify the central Plane T-marker inside the joystick shaft (Nintendo mRecognizeRadius = 80..88 px around (160, 120)).
        var refCandidates = clusterBlobs
            .Where(b => !b.Clipped
                && b.Area is >= 18 and <= 1500
                && b.Peak >= 72
                && (b.X - 160.0) * (b.X - 160.0) + (b.Y - 120.0) * (b.Y - 120.0) <= 88.0 * 88.0)
            .OrderByDescending(b => b.Area * Math.Max(1, (int)b.Peak))
            .Take(2)
            .ToArray();

        if (refCandidates.Length == 0)
        {
            var canBridge = lastLockedUs > 0 && sourceUs >= lastLockedUs && sourceUs - lastLockedUs <= HoldBridgeUs;
            if (!canBridge)
            {
                triggerActive = false;
                triggerArmed = true;
                pressConfirmCount = 0;
            }
            return Current = Current with
            {
                SourceUs = canBridge ? Current.SourceUs : sourceUs,
                ReferenceLocked = canBridge,
                TriggerActive = canBridge && triggerActive,
                TriggerPulse = false,
                ClusterCount = clusterBlobs.Count
            };
        }

        double refWeight = 0, refSumX = 0, refSumY = 0;
        foreach (var r in refCandidates)
        {
            var w = Math.Max(1.0, r.Area);
            refWeight += w;
            refSumX += r.X * w;
            refSumY += r.Y * w;
        }
        var refX = refSumX / refWeight;
        var refY = refSumY / refWeight;
        lastLockedUs = sourceUs;

        // 2. Find movable Trigger Lever cluster in top band (Y <= 98, normal face) or bottom band (Y >= 142, 180° face).
        var refIds = refCandidates.Select(r => r.Id).ToHashSet();
        var trigParts = clusterBlobs
            .Where(b => !refIds.Contains(b.Id)
                && b.Area is >= 12 and <= 1200
                && !(b.Clipped && b.Area > 900)
                && b.Peak >= 70
                && (b.Right - b.Left + 1) >= 5
                && (b.Y <= 98.0 || b.Y >= 142.0)
                && Math.Abs(b.Y - refY) >= 28.0
                && (b.X - refX) * (b.X - refX) + (b.Y - refY) * (b.Y - refY) >= 32.0 * 32.0)
            .OrderByDescending(b => b.Area * Math.Max(1, (int)b.Peak))
            .ToArray();

        var hasTrig = trigParts.Length > 0;
        double trigX = 0, trigY = 0, trigArea = 0;
        byte trigPeak = 0;
        if (hasTrig)
        {
            var lead = trigParts[0];
            double wSum = lead.Area;
            trigX = lead.X * lead.Area;
            trigY = lead.Y * lead.Area;
            trigArea = lead.Area;
            trigPeak = lead.Peak;
            for (var i = 1; i < trigParts.Length; i++)
            {
                var p = trigParts[i];
                if ((p.X - lead.X) * (p.X - lead.X) + (p.Y - lead.Y) * (p.Y - lead.Y) > 22.0 * 22.0) continue;
                wSum += p.Area;
                trigX += p.X * p.Area;
                trigY += p.Y * p.Area;
                trigArea += p.Area;
                if (p.Peak > trigPeak) trigPeak = p.Peak;
            }
            trigX /= wSum;
            trigY /= wSum;
        }

        var dx = hasTrig ? trigX - refX : 0.0;
        var dy = hasTrig ? trigY - refY : 0.0;

        if (calibratePending && !isMovingFast)
        {
            baselineReady = false;
            warmupWithTrigger = warmupWithoutTrigger = 0;
            triggerActive = false;
            triggerArmed = true;
            pressConfirmCount = 0;
            calibratePending = false;
        }

        if (!baselineReady)
        {
            if (isMovingFast)
            {
                warmupWithTrigger = warmupWithoutTrigger = 0;
            }
            else if (hasTrig)
            {
                warmupWithoutTrigger = 0;
                if (warmupWithTrigger == 0 || Math.Sqrt((dx - candDx) * (dx - candDx) + (dy - candDy) * (dy - candDy)) > 5.0)
                {
                    candDx = dx;
                    candDy = dy;
                    candArea = trigArea;
                    warmupWithTrigger = 1;
                }
                else
                {
                    candDx = 0.5 * (candDx + dx);
                    candDy = 0.5 * (candDy + dy);
                    candArea = 0.5 * (candArea + trigArea);
                    if (++warmupWithTrigger >= 3)
                    {
                        restHasTrigger = true;
                        restDx = candDx;
                        restDy = candDy;
                        restArea = candArea;
                        baselineReady = true;
                    }
                }
            }
            else if (++warmupWithoutTrigger >= 4)
            {
                restHasTrigger = false;
                restDx = restDy = restArea = 0;
                baselineReady = true;
            }

            return Current = new(sourceUs, true, false, false, 0, trigArea, clusterBlobs.Count);
        }

        double disp = 0;
        bool pulledNow;
        bool releasedNow;

        if (restHasTrigger)
        {
            if (hasTrig)
            {
                missingTriggerFrames = 0;
                disp = Math.Sqrt((dx - restDx) * (dx - restDx) + (dy - restDy) * (dy - restDy));
                var areaRatio = restArea > 1.0 ? trigArea / restArea : 1.0;
                var areaChanged = Math.Abs(trigArea - restArea) >= 36.0 && (areaRatio <= 0.50 || areaRatio >= 1.65);

                pulledNow = disp >= 6.0 || areaChanged;
                releasedNow = disp <= 3.2 && areaRatio is >= 0.68 and <= 1.42;

                if (!triggerActive && !isMovingFast && disp <= 2.2 && areaRatio is >= 0.78 and <= 1.25)
                {
                    restDx = 0.90 * restDx + 0.10 * dx;
                    restDy = 0.90 * restDy + 0.10 * dy;
                    restArea = 0.90 * restArea + 0.10 * trigArea;
                }
            }
            else
            {
                missingTriggerFrames++;
                disp = 20.0;
                if (missingTriggerFrames > 40 && !isMovingFast)
                {
                    // Sticker stayed permanently gone for ~1.8s -> re-anchor as hidden-at-rest so it never latches
                    restHasTrigger = false;
                    pulledNow = false;
                    releasedNow = true;
                }
                else
                {
                    pulledNow = !isMovingFast;
                    releasedNow = false;
                }
            }
        }
        else
        {
            if (hasTrig && trigArea >= 20.0 && trigPeak >= 78)
            {
                disp = Math.Abs(dy);
                staticUnexpectedTriggerFrames = !isMovingFast ? staticUnexpectedTriggerFrames + 1 : 0;
                if (staticUnexpectedTriggerFrames > 35)
                {
                    restHasTrigger = true;
                    restDx = dx;
                    restDy = dy;
                    restArea = trigArea;
                    staticUnexpectedTriggerFrames = 0;
                    pulledNow = false;
                    releasedNow = true;
                }
                else
                {
                    pulledNow = true;
                    releasedNow = false;
                }
            }
            else
            {
                staticUnexpectedTriggerFrames = 0;
                pulledNow = false;
                releasedNow = true;
            }
        }

        var pulse = false;
        if (!triggerActive && pulledNow && !isMovingFast)
        {
            if (++pressConfirmCount >= ConfirmFrames)
            {
                triggerActive = true;
                pressConfirmCount = 0;
                if (triggerArmed)
                {
                    pulse = true;
                    triggerArmed = false;
                }
            }
        }
        else if (releasedNow)
        {
            triggerActive = false;
            triggerArmed = true;
            pressConfirmCount = 0;
        }
        else if (!triggerActive)
        {
            pressConfirmCount = 0;
        }

        return Current = new(sourceUs, true, triggerActive, pulse, disp, trigArea, clusterBlobs.Count);
    }
}
