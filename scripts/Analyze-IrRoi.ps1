param(
    [Parameter(Mandatory=$true)][string]$RecordingPath,
    [string]$StartLabel = 'car-pull-cycles-start',
    [int]$X = 10, [int]$Y = 6, [int]$RoiWidth = 2, [int]$RoiHeight = 2,
    [double]$ReleasedLevel = 3.9291044776119404,
    [double]$ActiveLevel = 20.2734375,
    [string]$TracePath
)
$ErrorActionPreference = 'Stop'
if ([double]::IsNaN($ReleasedLevel) -or [double]::IsInfinity($ReleasedLevel) -or
    [double]::IsNaN($ActiveLevel) -or [double]::IsInfinity($ActiveLevel) -or
    $ReleasedLevel -lt 0 -or $ActiveLevel -gt 255 -or $ActiveLevel-$ReleasedLevel -lt 8) {
    throw 'Require finite, separated grayscale references in 0–255.'
}
$record = [IO.Path]::GetFullPath($RecordingPath)
$actions = @(Import-Csv -LiteralPath (Join-Path $record 'actions.csv'))
$tag = $actions | Where-Object label -eq $StartLabel | Select-Object -First 1
if (-not $tag) { throw "Action label not found: $StartLabel" }
$start = [long]$tag.time_us
$stopTag = $actions | Where-Object { $_.label -eq 'capture-stop' -and [long]$_.time_us -gt $start } | Select-Object -First 1
$end = if ($stopTag) { [long]$stopTag.time_us } else { [long]::MaxValue }
$frames = @(Import-Csv -LiteralPath (Join-Path $record 'frames.csv') | Where-Object {
    $_.file -and [long]$_.first_fragment_us -ge $start -and [long]$_.completed_us -le $end
})
if ($frames.Count -lt 8) { throw 'Fewer than 8 complete frames.' }
$width = [int]$frames[0].width; $height = [int]$frames[0].height
if ($width -ne 40 -or $height -ne 30) { throw 'This candidate is calibrated for 40×30 only.' }
if ($X -lt 0 -or $Y -lt 0 -or $RoiWidth -lt 1 -or $RoiHeight -lt 1 -or
    $RoiWidth -gt $width -or $RoiHeight -gt $height -or $X -gt $width-$RoiWidth -or $Y -gt $height-$RoiHeight) { throw 'ROI is outside the image.' }
$trace = [Collections.Generic.List[object]]::new()
$transitions = [Collections.Generic.List[object]]::new()
$state = -1; $candidate = -1; $pending = 0; $pressed = 0; $released = 0; $ambiguous = 0
$lastComplete = 0L; $maxGapMs = 0.0; $lateFrames = 0
foreach ($frame in $frames) {
    if ([int]$frame.width -ne $width -or [int]$frame.height -ne $height) { throw 'IR resolution changed.' }
    $imagePath = [IO.Path]::GetFullPath((Join-Path $record $frame.file))
    if (-not $imagePath.StartsWith($record+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Frame path escapes recording.' }
    $bytes = [IO.File]::ReadAllBytes($imagePath)
    $offset = 0; $lf = 0
    while ($lf -lt 3 -and $offset -lt $bytes.Length) { if ($bytes[$offset] -eq 10) { $lf++ }; $offset++ }
    if ($bytes.Length-$offset -ne $width*$height) { throw 'Invalid project PGM.' }
    $sum = 0.0
    for ($row=$Y; $row -lt $Y+$RoiHeight; $row++) {
        for ($col=$X; $col -lt $X+$RoiWidth; $col++) { $sum += $bytes[$offset+$row*$width+$col] }
    }
    $level = $sum/($RoiWidth*$RoiHeight)
    $normalized = [math]::Min(1.0,[math]::Max(0.0,($level-$ReleasedLevel)/($ActiveLevel-$ReleasedLevel)))
    $classification = if ($normalized -ge 0.75) { 1 } elseif ($normalized -le 0.25) { 0 } else { -1 }
    $complete = [long]$frame.completed_us
    $gapMs = if ($lastComplete -gt 0) { ($complete-$lastComplete)/1000.0 } else { 0.0 }
    $maxGapMs = [math]::Max($maxGapMs,$gapMs)
    $ageMs = ($complete-[long]$frame.first_fragment_us)/1000.0
    if ($ageMs -gt 150) { $lateFrames++ }
    if ($gapMs -gt 500) { $candidate=-1; $pending=0 }
    if ($classification -lt 0) { $ambiguous++; $candidate=-1; $pending=0 }
    else {
        if ($classification -eq $candidate) { $pending++ } else { $candidate=$classification; $pending=1 }
        if ($pending -ge 2 -and $state -ne $candidate) {
            if ($candidate -eq 1) { $pressed++ } elseif ($state -eq 1) { $released++ }
            $state=$candidate
            $transitions.Add([pscustomobject]@{Seconds=($complete-$start)/1000000.0;State=$state;Level=$level})
        }
    }
    $trace.Add([pscustomobject]@{CompletedUs=$complete;Seconds=($complete-$start)/1000000.0;
        GrayLevel=$level;Normalized=$normalized;Classification=$classification;ConfirmedState=$state;
        AssemblyAgeMs=$ageMs;FrameGapMs=$gapMs})
    $lastComplete=$complete
}
if ($TracePath) { $trace | Export-Csv -LiteralPath ([IO.Path]::GetFullPath($TracePath)) -NoTypeInformation -Encoding UTF8 }
[pscustomobject]@{RecordingPath=$record;StartLabel=$StartLabel;Frames=$frames.Count;
    ReleasedLevel=$ReleasedLevel;ActiveLevel=$ActiveLevel;Roi=@($X,$Y,$RoiWidth,$RoiHeight);
    PressTransitions=$pressed;ReleaseTransitions=$released;FinalState=$state;AmbiguousFrames=$ambiguous;
    MaxCompleteFrameGapMs=$maxGapMs;FramesOlderThan150msAtCompletion=$lateFrames;
    Transitions=@($transitions.ToArray());
    Note='Offline candidate only. Counts bridge missing-frame intervals; this does not establish live control latency, wheel-angle independence or safe game output.'} | ConvertTo-Json -Depth 5
