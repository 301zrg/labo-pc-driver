$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts\Use-ProjectSdk.ps1')
$hostPath = Join-Path $projectRoot 'src\LaboPc.OutputHost\bin\Release\net10.0\LaboPc.OutputHost.dll'
if (-not (Test-Path -LiteralPath $hostPath)) { throw 'Run build.ps1 before verifying output.' }
$results = Join-Path $projectRoot 'artifacts\test-results'
[IO.Directory]::CreateDirectory($results) | Out-Null
$stdout = Join-Path $results 'output-smoke.stdout.txt'
$stderr = Join-Path $results 'output-smoke.stderr.txt'
$pipeName = 'LaboPc.Smoke.' + [Guid]::NewGuid().ToString('N')
$hostArguments = @('"' + $hostPath + '"', '--pipe', $pipeName, '--duration', '8', '--trace')
$process = Start-Process -FilePath $dotnetPath -ArgumentList $hostArguments -WindowStyle Hidden -WorkingDirectory $projectRoot -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
$null = $process.Handle
$pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [IO.Pipes.PipeDirection]::Out)
$writer = $null
try {
    $pipe.Connect(5000)
    $writer = [IO.StreamWriter]::new($pipe, [Text.UTF8Encoding]::new($false))
    $writer.AutoFlush = $true
    $sessionId = [Guid]::NewGuid().ToString()
    for ($sequence = 1; $sequence -le 35; $sequence++) {
        $nowUs = [long]([Diagnostics.Stopwatch]::GetTimestamp() * 1000000.0 / [Diagnostics.Stopwatch]::Frequency)
        $snapshot = @{
            SessionId=$sessionId; Sequence=$sequence; SentUs=$nowUs; Armed=($sequence -gt 10)
            Steering=0; Throttle=0; Brake=0
            SteeringSourceUs=$nowUs; ThrottleSourceUs=$nowUs; BrakeSourceUs=$nowUs
            HeldButtons=0; Events=@()
        }
        if ($sequence -gt 20) { $snapshot.Throttle=0.65; $snapshot.HeldButtons=1 }
        $writer.WriteLine(($snapshot | ConvertTo-Json -Depth 5 -Compress))
        Start-Sleep -Milliseconds 30
    }
    # Keep the pipe connected but stop sending; watchdog must still expire.
    Start-Sleep -Milliseconds 400
} finally {
    if ($null -ne $writer) { $writer.Dispose() } else { $pipe.Dispose() }
}
if (-not $process.WaitForExit(10000)) { throw 'OutputHost did not stop after its diagnostic duration.' }
if ($process.ExitCode -ne 0) { throw "OutputHost failed; inspect $stderr" }
$log = [IO.File]::ReadAllText($stdout)
if (-not $log.Contains('"Throttle":0.65') -or -not $log.Contains('"Buttons":1') -or
    -not $log.Contains('fault: expired source or heartbeat')) { throw "Output smoke failed; inspect $stdout" }
$lines = $log -split "[\r\n]+" | Where-Object { $_.StartsWith('{') }
$last = $lines[-1] | ConvertFrom-Json
if ($last.Throttle -ne 0 -or $last.Brake -ne 0 -or $last.Buttons -ne 0) { throw 'Output watchdog did not release controls.' }
Write-Host "Output pipe/watchdog smoke passed. Logs: $results"
