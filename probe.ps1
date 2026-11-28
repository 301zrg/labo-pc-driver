param([Parameter(ValueFromRemainingArguments=$true)][string[]]$ProbeArguments)
. (Join-Path $PSScriptRoot 'scripts\Use-ProjectSdk.ps1')
Push-Location $projectRoot
try {
    & $dotnetPath run --project 'src\LaboPc.Probe\LaboPc.Probe.csproj' -c Release -- @ProbeArguments
} finally { Pop-Location }
