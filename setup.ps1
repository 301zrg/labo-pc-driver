$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$toolsRoot = Join-Path $projectRoot '.tools'
$dotnetPath = Join-Path $toolsRoot 'dotnet\dotnet.exe'
$expectedVersion = '10.0.401'
$expectedHash = '24b670ad3d923bfcf47df6c3b034152398b42f6dbc388e10d783aee1cfb5e5817d399fc0ae2a12cfa822a55e61d34830ccb15c50ef6efee437ab874bb7c79430'
$downloadUrl = 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.401/dotnet-sdk-10.0.401-win-x64.zip'
if (Test-Path -LiteralPath $dotnetPath) {
    $sdkVersion = & $dotnetPath --version
    if ($sdkVersion.Trim() -eq $expectedVersion) { Write-Host "Project SDK ready: $expectedVersion"; exit 0 }
    throw 'Unexpected project SDK version. Inspect .tools/dotnet before replacing it.'
}
[IO.Directory]::CreateDirectory($toolsRoot) | Out-Null
$archivePath = Join-Path $toolsRoot 'dotnet-sdk.zip'
$verified = (Test-Path -LiteralPath $archivePath) -and
    ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA512).Hash -eq $expectedHash)
if (-not $verified) {
    for ($attempt = 0; $attempt -lt 8; $attempt++) {
        & curl.exe -fsSL -C - --retry 2 --retry-delay 2 --connect-timeout 20 --max-time 1800 $downloadUrl -o $archivePath
        if ($LASTEXITCODE -eq 0) { break }
        Write-Host 'Download interrupted; resuming.'
    }
    if (-not (Test-Path -LiteralPath $archivePath) -or
        (Get-FileHash -LiteralPath $archivePath -Algorithm SHA512).Hash -ne $expectedHash) {
        throw 'SDK SHA512 verification failed. Rerun to resume an incomplete download.'
    }
}
Expand-Archive -LiteralPath $archivePath -DestinationPath (Join-Path $toolsRoot 'dotnet') -Force
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
. (Join-Path $projectRoot 'scripts\Use-ProjectSdk.ps1')
& $dotnetPath --version
if ($LASTEXITCODE -ne 0) { throw 'Project SDK failed to start.' }
