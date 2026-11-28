param([string]$OutputRoot='artifacts/test-results')
$ErrorActionPreference='Stop'
$fixture=Join-Path ([IO.Path]::GetFullPath($OutputRoot)) ('imu-actions-fixture-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture)|Out-Null
$encoding=[Text.UTF8Encoding]::new($false)
$culture=[Globalization.CultureInfo]::InvariantCulture
$actions=[Collections.Generic.List[string]]::new()
$motion=[Collections.Generic.List[string]]::new()
$actions.Add('time_us,label')
$motion.Add('received_us,device_timer,sample_index,ax_g,ay_g,az_g,gx_dps,gy_dps,gz_dps,calibration')
$cases=@(
    @{Label='released';Angle=0.0;Noise=0.0;Gap=$false;Frozen=$false},
    @{Label='small-return';Angle=0.36;Noise=0.0;Gap=$false;Frozen=$false},
    @{Label='moving-hold';Angle=48.0;Noise=0.05;Gap=$false;Frozen=$false},
    @{Label='host-gap';Angle=0.0;Noise=0.0;Gap=$true;Frozen=$false},
    @{Label='frozen-timer';Angle=0.0;Noise=0.0;Gap=$false;Frozen=$true}
)
for($c=0;$c -lt $cases.Count;$c++){
    $case=$cases[$c]
    $start=1000000L+$c*20000000L
    $actions.Add(('{0},{1}' -f $start,$case.Label))
    $angle=$case.Angle*[math]::PI/180.0
    for($i=0;$i -lt 30;$i++){
        $time=$start+1000000L+$i*100000L
        if($case.Gap -and $i -ge 15){$time+=200000L}
        $timer=if($case.Frozen){20}else{($i*20)%256}
        $sign=if($i%2 -eq 0){1.0}else{-1.0}
        $x=($case.Noise*$sign).ToString('R',$culture)
        $y=[math]::Cos($angle).ToString('R',$culture)
        $z=[math]::Sin($angle).ToString('R',$culture)
        $motion.Add(('{0},{1},2,{2},{3},{4},2.5,-0.3,3.8,factory' -f $time,$timer,$x,$y,$z))
        # Earlier sub-samples and uncalibrated rows must not enter the pose average.
        $motion.Add(('{0},{1},0,9,9,9,0,0,0,factory' -f $time,$timer))
        $motion.Add(('{0},{1},2,9,9,9,0,0,0,missing' -f $time,$timer))
    }
}
[IO.File]::WriteAllLines((Join-Path $fixture 'actions.csv'),$actions,$encoding)
[IO.File]::WriteAllLines((Join-Path $fixture 'imu.csv'),$motion,$encoding)
$measure=Join-Path $PSScriptRoot 'Measure-ImuActions.ps1'
$reference=(& $measure -RecordingPath $fixture -ActionLabel released)|ConvertFrom-Json
$return=(& $measure -RecordingPath $fixture -ActionLabel small-return -ReferenceLabel released)|ConvertFrom-Json
$moving=(& $measure -RecordingPath $fixture -ActionLabel moving-hold)|ConvertFrom-Json
$gap=(& $measure -RecordingPath $fixture -ActionLabel host-gap)|ConvertFrom-Json
$frozen=(& $measure -RecordingPath $fixture -ActionLabel frozen-timer)|ConvertFrom-Json
if(-not $reference.Pose.StationaryReferenceCandidate -or $reference.Pose.Samples -ne 30){throw 'Stable calibrated last-sample reference or row filtering is incorrect.'}
if([math]::Abs($return.GravityDifferenceDegrees-0.36) -gt 0.000001 -or -not $return.Pose.StationaryReferenceCandidate){throw 'Sub-degree return comparison is incorrect.'}
if($moving.Pose.StationaryReferenceCandidate -or [math]::Abs($moving.Pose.MaxGravityDeviationG-0.05) -gt 0.000001){throw 'Moving hold was accepted as stationary.'}
if($gap.Pose.StationaryReferenceCandidate -or $gap.Pose.MaxHostGapMs -ne 300){throw 'Stale host interval was accepted as stationary.'}
if($frozen.Pose.StationaryReferenceCandidate -or $frozen.Pose.RepeatedDeviceTimers -ne 29){throw 'Frozen device timer was accepted as fresh observations.'}
[pscustomobject]@{Passed=5;ReturnAngleDegrees=$return.GravityDifferenceDegrees;MovingHoldRejected=$true;StaleGapRejected=$true;FrozenTimerRejected=$true;FixturePath=$fixture}|ConvertTo-Json
