param(
    [Parameter(Mandatory=$true)][string]$RecordingPath,
    [Parameter(Mandatory=$true)][string]$ActionLabel,
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [double]$HoldSeconds = 10,
    [int]$Scale = 8
)
$ErrorActionPreference = 'Stop'
if ($Scale -lt 1 -or $Scale -gt 20) { throw 'Scale must be 1–20.' }
$previewDestination = [IO.Path]::GetFullPath($OutputPath)
# Reuse exactly the labelled complete-frame selection used by the comparison.
. (Join-Path $PSScriptRoot 'Compare-IrActions.ps1') -RecordingPath $RecordingPath -ReferenceLabel $ActionLabel -ActionLabel $ActionLabel -HoldSeconds $HoldSeconds | Out-Null
$hold = $a
Add-Type -AssemblyName System.Drawing
$bitmap = [Drawing.Bitmap]::new($hold.Width,$hold.Height)
$preview = [Drawing.Bitmap]::new($hold.Width*$Scale,$hold.Height*$Scale)
$graphics = [Drawing.Graphics]::FromImage($preview)
try {
    for ($row=0; $row -lt $hold.Height; $row++) {
        for ($col=0; $col -lt $hold.Width; $col++) {
            $v=[int][math]::Round($hold.Mean[$row*$hold.Width+$col])
            $bitmap.SetPixel($col,$row,[Drawing.Color]::FromArgb($v,$v,$v))
        }
    }
    $graphics.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $graphics.PixelOffsetMode=[Drawing.Drawing2D.PixelOffsetMode]::Half
    $graphics.DrawImage($bitmap,0,0,$preview.Width,$preview.Height)
    $preview.Save($previewDestination,[Drawing.Imaging.ImageFormat]::Png)
} finally { $graphics.Dispose(); $preview.Dispose(); $bitmap.Dispose() }
[pscustomobject]@{ActionLabel=$ActionLabel;Frames=$hold.Frames;Width=$hold.Width;Height=$hold.Height;OutputPath=$previewDestination} | ConvertTo-Json
