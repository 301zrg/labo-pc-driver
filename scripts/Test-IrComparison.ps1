param([string]$OutputRoot = 'artifacts/test-results')
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($OutputRoot)
$fixture = Join-Path $root ('ir-comparison-fixture-' + [guid]::NewGuid().ToString('N'))
$ir = Join-Path $fixture 'ir'
[IO.Directory]::CreateDirectory($ir) | Out-Null
$encoding = [Text.UTF8Encoding]::new($false)
$culture = [Globalization.CultureInfo]::InvariantCulture
$actions = [Collections.Generic.List[string]]::new()
$frames = [Collections.Generic.List[string]]::new()
$motion = [Collections.Generic.List[string]]::new()
$actions.Add('time_us,label')
$frames.Add('sequence,first_fragment_us,completed_us,assembly_ms,width,height,file')
$motion.Add('received_us,sample_index,calibration,ax_g,ay_g,az_g')
$cases = @(
    @{Label='reference';Start=1000000L;Angle=0.0;Pixel=64},
    @{Label='small-tilt';Start=20000000L;Angle=0.8;Pixel=96},
    @{Label='right-angle';Start=40000000L;Angle=90.0;Pixel=64}
)
$sequence = 0
foreach ($case in $cases) {
    $actions.Add(('{0},{1}' -f $case.Start,$case.Label))
    $radians = $case.Angle * [math]::PI / 180.0
    $y = [math]::Cos($radians).ToString('R',$culture)
    $z = [math]::Sin($radians).ToString('R',$culture)
    for ($i=0; $i -lt 30; $i++) {
        $time = $case.Start + 1000000 + $i * 100000
        $motion.Add(('{0},2,factory,0,{1},{2}' -f $time,$y,$z))
    }
    for ($i=0; $i -lt 12; $i++) {
        $sequence++
        $first = $case.Start + 1000000 + $i * 200000
        $complete = $first + 60000
        $file = ('ir/{0:D8}.pgm' -f $sequence)
        $header = [Text.Encoding]::ASCII.GetBytes("P5`n40 30`n255`n")
        $bytes = New-Object byte[] ($header.Length + 1200)
        $header.CopyTo($bytes,0)
        for ($pixel=0; $pixel -lt 1200; $pixel++) {
            $bytes[$header.Length+$pixel] = [byte]($case.Pixel + ($i % 2))
        }
        [IO.File]::WriteAllBytes((Join-Path $fixture $file),$bytes)
        $frames.Add(('{0},{1},{2},60,40,30,{3}' -f $sequence,$first,$complete,$file))
    }
}
[IO.File]::WriteAllLines((Join-Path $fixture 'actions.csv'),$actions,$encoding)
[IO.File]::WriteAllLines((Join-Path $fixture 'frames.csv'),$frames,$encoding)
[IO.File]::WriteAllLines((Join-Path $fixture 'imu.csv'),$motion,$encoding)
$comparison = Join-Path $PSScriptRoot 'Compare-IrActions.ps1'
$small = (& $comparison -RecordingPath $fixture -ReferenceLabel reference -ActionLabel small-tilt) | ConvertFrom-Json
$large = (& $comparison -RecordingPath $fixture -ReferenceLabel reference -ActionLabel right-angle) | ConvertFrom-Json
$same = (& $comparison -RecordingPath $fixture -ReferenceLabel reference -ActionLabel reference) | ConvertFrom-Json
if ([math]::Abs($small.MeanGravityDifferenceDegrees - 0.8) -gt 0.000001) { throw 'Small-angle pose comparison is incorrect.' }
if ([math]::Abs($large.MeanGravityDifferenceDegrees - 90.0) -gt 0.000001) { throw 'Right-angle pose comparison is incorrect.' }
if ($small.ChangedPixels -ne 1200 -or [math]::Abs($small.MeanAbsolutePixelDifference - 32.0) -gt 0.000001) { throw 'Known image change is incorrect.' }
if ($same.ChangedPixels -ne 0 -or $same.RootMeanSquarePixelDifference -ne 0 -or $same.MeanGravityDifferenceDegrees -ne 0) { throw 'Self-comparison is incorrect.' }
[pscustomobject]@{Passed=4;SmallAngleDegrees=$small.MeanGravityDifferenceDegrees;RightAngleDegrees=$large.MeanGravityDifferenceDegrees;KnownPixelDifference=$small.MeanAbsolutePixelDifference;FixturePath=$fixture} | ConvertTo-Json
