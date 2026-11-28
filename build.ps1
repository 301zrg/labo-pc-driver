param([switch]$Test, [switch]$Publish)
. (Join-Path $PSScriptRoot 'scripts\Use-ProjectSdk.ps1')
Push-Location $projectRoot
try {
    & $dotnetPath build 'LaboPc.sln' -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    if ($Test) {
        & $dotnetPath test 'tests\LaboPc.Tests\LaboPc.Tests.csproj' -c Release --no-build --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed.' }
    }
    if ($Publish) {
        foreach ($appName in @('Probe','Desktop','OutputHost')) {
            & $dotnetPath publish "src\LaboPc.$appName\LaboPc.$appName.csproj" -c Release -r win-x64 --self-contained true -o "artifacts\$appName" --nologo
            if ($LASTEXITCODE -ne 0) { throw "Publish failed for $appName." }
            if (Test-Path -LiteralPath (Join-Path $projectRoot 'LICENSE')) {
                Copy-Item -LiteralPath (Join-Path $projectRoot 'LICENSE') -Destination (Join-Path $projectRoot "artifacts\$appName\LICENSE.txt") -Force
            }
            Copy-Item -LiteralPath (Join-Path $projectRoot 'THIRD-PARTY-NOTICES.md') -Destination (Join-Path $projectRoot "artifacts\$appName\LaboPc-ThirdPartyNotices.md") -Force
            $licencesPath = Join-Path $projectRoot "artifacts\$appName\licenses"
            [IO.Directory]::CreateDirectory($licencesPath) | Out-Null
            Copy-Item -LiteralPath (Join-Path $projectRoot 'licenses\HidSharp-LICENSE.txt') -Destination $licencesPath -Force
            Copy-Item -LiteralPath (Join-Path $projectRoot '.tools\dotnet\LICENSE.txt') -Destination (Join-Path $licencesPath 'DotNet-LICENSE.txt') -Force
            Copy-Item -LiteralPath (Join-Path $projectRoot '.tools\dotnet\ThirdPartyNotices.txt') -Destination (Join-Path $licencesPath 'DotNet-ThirdPartyNotices.txt') -Force
        }
    }
} finally { Pop-Location }
