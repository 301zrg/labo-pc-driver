param(
    [Parameter(Mandatory=$true)][string]$RecordingPath,
    [int]$Scale = 10,
    [string]$OutputPath
)
$ErrorActionPreference = 'Stop'
if ($Scale -lt 1 -or $Scale -gt 20) { throw 'Scale must be 1-20.' }
Add-Type -AssemblyName System.Drawing
$record = [IO.Path]::GetFullPath($RecordingPath)
$manifest = [IO.File]::ReadAllText((Join-Path $record 'manifest.json')) | ConvertFrom-Json
$width = [int]$manifest.ir.Width; $height = [int]$manifest.ir.Height
$pgmPath = (Get-ChildItem -LiteralPath (Join-Path $record 'ir') -Filter '*.pgm' | Sort-Object Name | Select-Object -Last 1).FullName
if (-not $pgmPath) { throw 'Recording has no complete IR frames.' }
$pgm = [IO.File]::ReadAllBytes($pgmPath)
$offset = 0; $lineFeeds = 0
while ($lineFeeds -lt 3 -and $offset -lt $pgm.Length) {
    if ($pgm[$offset] -eq 10) { $lineFeeds++ }; $offset++
}
if ($pgm.Length - $offset -ne $width * $height) { throw 'Invalid project PGM image.' }
$bitmap = [Drawing.Bitmap]::new($width, $height)
$preview = [Drawing.Bitmap]::new($width*$Scale, $height*$Scale)
$graphics = [Drawing.Graphics]::FromImage($preview)
try {
    for ($row=0; $row -lt $height; $row++) {
        for ($col=0; $col -lt $width; $col++) {
            $v=$pgm[$offset+$row*$width+$col]
            $bitmap.SetPixel($col,$row,[Drawing.Color]::FromArgb($v,$v,$v))
        }
    }
    $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::Half
    $graphics.DrawImage($bitmap,0,0,$width*$Scale,$height*$Scale)
    if (-not $OutputPath) { $OutputPath=Join-Path $record 'ir-preview.png' }
    $preview.Save([IO.Path]::GetFullPath($OutputPath),[Drawing.Imaging.ImageFormat]::Png)
} finally { $graphics.Dispose(); $preview.Dispose(); $bitmap.Dispose() }
Write-Host $OutputPath
