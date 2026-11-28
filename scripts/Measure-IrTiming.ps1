param(
    [Parameter(Mandatory=$true)][string]$RecordingPath,
    [double]$ExpiryMs = 150,
    [string]$OutputPath
)
$ErrorActionPreference = 'Stop'
if ([double]::IsNaN($ExpiryMs) -or [double]::IsInfinity($ExpiryMs) -or $ExpiryMs -lt 10 -or $ExpiryMs -gt 5000) { throw 'ExpiryMs must be finite and 10–5000.' }
$record = [IO.Path]::GetFullPath($RecordingPath)
$manifest = Get-Content -LiteralPath (Join-Path $record 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $manifest.complete) { throw 'Finish capture before measuring timing.' }
$frames = @(Import-Csv -LiteralPath (Join-Path $record 'frames.csv'))
if ($frames.Count -lt 2) { throw 'Require at least two complete IR frames.' }
$ages = [Collections.Generic.List[double]]::new()
$intervals = [Collections.Generic.List[double]]::new()
$expiredUs = 0.0; $spanUs = 0.0; $late = 0
$expiryUs = $ExpiryMs * 1000.0
for ($i=0; $i -lt $frames.Count; $i++) {
    $first=[long]$frames[$i].first_fragment_us; $complete=[long]$frames[$i].completed_us
    if ($first -le 0 -or $complete -lt $first) { throw 'Invalid frame timestamps.' }
    $ageUs=$complete-$first
    $ages.Add($ageUs/1000.0)
    if ($ageUs -gt $expiryUs) { $late++ }
    if ($i+1 -lt $frames.Count) {
        $next=[long]$frames[$i+1].completed_us
        $interval=$next-$complete
        if ($interval -le 0) { throw 'Frame completion timestamps do not advance.' }
        $intervals.Add($interval/1000.0)
        $freshUs=[math]::Max(0.0,[math]::Min([double]$interval,$first+$expiryUs-$complete))
        $expiredUs+=$interval-$freshUs; $spanUs+=$interval
    }
}
$ages.Sort(); $intervals.Sort()
function Quantile($values,[double]$p) { $values[[int][math]::Floor(($values.Count-1)*$p)] }
$result=[pscustomobject]@{
    RecordingPath=$record;Complete=$manifest.complete;Frames=$frames.Count;
    DroppedFrames=$manifest.droppedIrFrames;DuplicateFragments=$manifest.duplicateIrFragments;
    ObservedCompleteFrameSpanSeconds=$spanUs/1000000.0;
    ApproximateFramesPerSecond=$frames.Count/($spanUs/1000000.0);
    AssemblyP95Ms=Quantile $ages 0.95;AssemblyP99Ms=Quantile $ages 0.99;
    CompleteIntervalP95Ms=Quantile $intervals 0.95;CompleteIntervalP99Ms=Quantile $intervals 0.99;
    MaxCompleteIntervalMs=$intervals[$intervals.Count-1];
    ExpiryMs=$ExpiryMs;FramesExpiredAtCompletion=$late;
    PercentTimeExpiredBetweenCompleteFrames=100.0*$expiredUs/$spanUs;
    Note='Age uses first fragment host reception, not sensor exposure. This is a diagnostic comparison, not an output-policy change or a driving-readiness result.'
}
$json=$result|ConvertTo-Json -Depth 3
if ($OutputPath) { [IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath),$json,[Text.UTF8Encoding]::new($false)) }
$json
