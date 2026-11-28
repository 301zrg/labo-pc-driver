param(
    [Parameter(Mandatory=$true)][string]$RecordingPath,
    [Parameter(Mandatory=$true)][string]$ReferenceLabel,
    [Parameter(Mandatory=$true)][string]$ActionLabel,
    [string]$OutputPath,
    [double]$HoldSeconds = 10
)
$ErrorActionPreference = 'Stop'
if ($HoldSeconds -lt 1 -or $HoldSeconds -gt 30) { throw 'HoldSeconds must be 1–30.' }
$record = [IO.Path]::GetFullPath($RecordingPath)
$actions = @(Import-Csv -LiteralPath (Join-Path $record 'actions.csv'))
$frames = @(Import-Csv -LiteralPath (Join-Path $record 'frames.csv'))
$motion = @(Import-Csv -LiteralPath (Join-Path $record 'imu.csv') |
    Where-Object { $_.sample_index -eq '2' -and $_.calibration -eq 'factory' })

function Measure-Hold([string]$label) {
    $index = -1
    for ($i = 0; $i -lt $actions.Count; $i++) {
        if ($actions[$i].label -eq $label) { $index = $i; break }
    }
    if ($index -lt 0) { throw "Action label not found: $label" }
    $start = [long]$actions[$index].time_us + 500000
    $end = [long]$actions[$index].time_us + [long]($HoldSeconds * 1000000)
    if ($index + 1 -lt $actions.Count) { $end = [math]::Min($end, [long]$actions[$index+1].time_us) }
    $selected = @($frames | Where-Object {
        $_.file -and [long]$_.first_fragment_us -ge $start -and [long]$_.completed_us -le $end
    })
    if ($selected.Count -lt 8) { throw "Fewer than 8 complete hold frames: $label" }
    $width = [int]$selected[0].width; $height = [int]$selected[0].height
    $size = $width * $height
    $mean = New-Object double[] $size
    $square = New-Object double[] $size
    foreach ($frame in $selected) {
        if ([int]$frame.width -ne $width -or [int]$frame.height -ne $height) { throw 'IR resolution changed within a hold.' }
        $imagePath = [IO.Path]::GetFullPath((Join-Path $record $frame.file))
        if (-not $imagePath.StartsWith($record + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Frame path escapes its recording.' }
        $bytes = [IO.File]::ReadAllBytes($imagePath)
        $offset = 0; $lineFeeds = 0
        while ($lineFeeds -lt 3 -and $offset -lt $bytes.Length) {
            if ($bytes[$offset] -eq 10) { $lineFeeds++ }; $offset++
        }
        if ($bytes.Length - $offset -ne $size) { throw 'Invalid project PGM.' }
        for ($i = 0; $i -lt $size; $i++) {
            $value = [double]$bytes[$offset+$i]
            $mean[$i] += $value; $square[$i] += $value * $value
        }
    }
    for ($i = 0; $i -lt $size; $i++) {
        $mean[$i] /= $selected.Count
        $square[$i] = [math]::Max(0.0, $square[$i]/$selected.Count - $mean[$i]*$mean[$i])
    }
    $imu = @($motion | Where-Object { [long]$_.received_us -ge $start -and [long]$_.received_us -le $end })
    if ($imu.Count -lt 20) { throw 'Insufficient calibrated IMU samples for pose comparison.' }
    $gravity = foreach ($column in @('ax_g','ay_g','az_g')) {
        ($imu | ForEach-Object { [double]$_.$column } | Measure-Object -Average).Average
    }
    [pscustomobject]@{Label=$label; Frames=$selected.Count; Width=$width; Height=$height;
        Mean=$mean; Variance=$square; Gravity=$gravity;
        AssemblyP95Ms=(@($selected | ForEach-Object { [double]$_.assembly_ms } | Sort-Object))[ [int][math]::Floor(($selected.Count-1)*0.95) ]}
}

$a = Measure-Hold $ReferenceLabel; $b = Measure-Hold $ActionLabel
if ($a.Width -ne $b.Width -or $a.Height -ne $b.Height) { throw 'Compared holds have different IR dimensions.' }
$changed = 0; $absolute = 0.0; $sumSquare = 0.0; $top = @()
for ($i=0; $i -lt $a.Mean.Length; $i++) {
    $delta = [math]::Abs($a.Mean[$i]-$b.Mean[$i])
    $uncertainty = [math]::Sqrt($a.Variance[$i]/$a.Frames + $b.Variance[$i]/$b.Frames)
    if ($delta -gt [math]::Max(8.0, 3*$uncertainty)) {
        $changed++
        $top += [pscustomobject]@{X=$i%$a.Width;Y=[int][math]::Floor($i/$a.Width);Delta=$delta}
    }
    $absolute += $delta; $sumSquare += $delta*$delta
}
$dot = 0.0; $lengthA = 0.0; $lengthB = 0.0
for ($i=0; $i -lt 3; $i++) {
    $dot += $a.Gravity[$i]*$b.Gravity[$i]
    $lengthA += $a.Gravity[$i]*$a.Gravity[$i]; $lengthB += $b.Gravity[$i]*$b.Gravity[$i]
}
if ($lengthA -le 0 -or $lengthB -le 0) { throw 'Invalid gravity references.' }
$poseDifference = [math]::Acos([math]::Min(1.0,[math]::Max(-1.0,$dot/[math]::Sqrt($lengthA*$lengthB))))*180/[math]::PI
$result = [pscustomobject]@{
    ReferenceLabel=$ReferenceLabel; ActionLabel=$ActionLabel; Width=$a.Width; Height=$a.Height;
    ReferenceFrames=$a.Frames; ActionFrames=$b.Frames;
    MeanAbsolutePixelDifference=$absolute/$a.Mean.Length;
    RootMeanSquarePixelDifference=[math]::Sqrt($sumSquare/$a.Mean.Length);
    ChangedPixels=$changed; TotalPixels=$a.Mean.Length;
    MeanGravityDifferenceDegrees=$poseDifference;
    ReferenceAssemblyP95Ms=$a.AssemblyP95Ms; ActionAssemblyP95Ms=$b.AssemblyP95Ms;
    LargestChangedPixels=@($top | Sort-Object Delta -Descending | Select-Object -First 24);
    Note='Diagnostic image difference; mechanism decoding and wheel-angle independence still require validation.'
}
$json = $result | ConvertTo-Json -Depth 5
if ($OutputPath) { [IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath),$json,[Text.UTF8Encoding]::new($false)) }
$json
