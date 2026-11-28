param(
    [Parameter(Mandatory=$true)][string]$RecordingPath,
    [Parameter(Mandatory=$true)][string]$ActionLabel,
    [string]$ReferenceLabel,
    [double]$HoldSeconds=10,
    [string]$OutputPath
)
$ErrorActionPreference='Stop'
if ([double]::IsNaN($HoldSeconds) -or [double]::IsInfinity($HoldSeconds) -or $HoldSeconds -lt 1 -or $HoldSeconds -gt 30) { throw 'HoldSeconds must be finite and 1–30.' }
$record=[IO.Path]::GetFullPath($RecordingPath)
$actions=@(Import-Csv -LiteralPath (Join-Path $record 'actions.csv'))
$motion=@(Import-Csv -LiteralPath (Join-Path $record 'imu.csv') | Where-Object { $_.sample_index -eq '2' -and $_.calibration -eq 'factory' })
function Measure-Pose([string]$label) {
    $index=-1
    for($i=0;$i -lt $actions.Count;$i++){if($actions[$i].label -eq $label){$index=$i;break}}
    if($index -lt 0){throw "Action label not found: $label"}
    $start=[long]$actions[$index].time_us+500000
    $end=[long]$actions[$index].time_us+[long]($HoldSeconds*1000000)
    if($index+1 -lt $actions.Count){$end=[math]::Min($end,[long]$actions[$index+1].time_us)}
    $selected=@($motion|Where-Object{[long]$_.received_us -ge $start -and [long]$_.received_us -le $end})
    if($selected.Count -lt 20){throw "Fewer than 20 calibrated packet samples: $label"}
    $gravity=@(foreach($column in @('ax_g','ay_g','az_g')){($selected|ForEach-Object{[double]$_.$column}|Measure-Object -Average).Average})
    $gyro=@(foreach($column in @('gx_dps','gy_dps','gz_dps')){($selected|ForEach-Object{[double]$_.$column}|Measure-Object -Average).Average})
    $maxDeviation=0.0;$maxGyro=0.0;$maxGap=0.0;$duplicates=0;$lastUs=0L;$lastTimer=-1
    foreach($sample in $selected){
        $dx=[double]$sample.ax_g-$gravity[0];$dy=[double]$sample.ay_g-$gravity[1];$dz=[double]$sample.az_g-$gravity[2]
        $maxDeviation=[math]::Max($maxDeviation,[math]::Sqrt($dx*$dx+$dy*$dy+$dz*$dz))
        $gx=[double]$sample.gx_dps;$gy=[double]$sample.gy_dps;$gz=[double]$sample.gz_dps
        $maxGyro=[math]::Max($maxGyro,[math]::Sqrt($gx*$gx+$gy*$gy+$gz*$gz))
        $us=[long]$sample.received_us;$timer=[int]$sample.device_timer
        if($lastUs -gt 0){if($us -le $lastUs){throw 'IMU host timestamp does not advance.'};$maxGap=[math]::Max($maxGap,($us-$lastUs)/1000.0)}
        if($timer -eq $lastTimer){$duplicates++};$lastUs=$us;$lastTimer=$timer
    }
    $norm=[math]::Sqrt($gravity[0]*$gravity[0]+$gravity[1]*$gravity[1]+$gravity[2]*$gravity[2])
    $span=([long]$selected[-1].received_us-[long]$selected[0].received_us)/1000000.0
    [pscustomobject]@{Label=$label;Samples=$selected.Count;SpanSeconds=$span;MeanGravity=$gravity;MeanGravityNorm=$norm;
        MeanGyroDps=$gyro;MaxGravityDeviationG=$maxDeviation;MaxGyroDps=$maxGyro;MaxHostGapMs=$maxGap;RepeatedDeviceTimers=$duplicates;
        StationaryReferenceCandidate=($span -ge 0.5 -and $norm -ge 0.8 -and $norm -le 1.2 -and $maxDeviation -le 0.025 -and $maxGyro -le 8 -and $maxGap -le 150 -and $duplicates -eq 0)}
}
$pose=Measure-Pose $ActionLabel
$reference=$null;$difference=$null
if($ReferenceLabel){
    $reference=Measure-Pose $ReferenceLabel
    $dot=0.0
    for($i=0;$i -lt 3;$i++){$dot+=$pose.MeanGravity[$i]*$reference.MeanGravity[$i]}
    $difference=[math]::Acos([math]::Min(1.0,[math]::Max(-1.0,$dot/($pose.MeanGravityNorm*$reference.MeanGravityNorm))))*180.0/[math]::PI
}
$result=[pscustomobject]@{Pose=$pose;Reference=$reference;GravityDifferenceDegrees=$difference;
    Note='Stationary calibrated pose comparison; it does not prove the mechanical action or simultaneous-axis independence.'}
$json=$result|ConvertTo-Json -Depth 5
if($OutputPath){[IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath),$json,[Text.UTF8Encoding]::new($false))}
$json
