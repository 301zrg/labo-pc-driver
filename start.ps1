. (Join-Path $PSScriptRoot 'scripts\Use-ProjectSdk.ps1')
Push-Location $projectRoot
try {
    & $dotnetPath run --project 'src\LaboPc.Desktop\LaboPc.Desktop.csproj' -c Release
} finally { Pop-Location }
