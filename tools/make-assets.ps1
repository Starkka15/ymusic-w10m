<#
  Draws the app's tile and splash images into src\YMusic.W10M\Assets: a play mark on the accent
  disc, on the app's dark background. Original artwork, not YMusic's logo.
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assets = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\YMusic.W10M\Assets'
New-Item $assets -ItemType Directory -Force | Out-Null

function New-Mark([string]$name, [int]$width, [int]$height, [double]$scale) {
    $bitmap = New-Object System.Drawing.Bitmap $width, $height
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::FromArgb(255, 0x16, 0x16, 0x1C))
    $d = [Math]::Min($width, $height) * $scale
    $x = ($width - $d) / 2; $y = ($height - $d) / 2
    $accent = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xFF, 0x4E, 0x6B))
    $g.FillEllipse($accent, [single]$x, [single]$y, [single]$d, [single]$d)
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $cx = $width / 2; $cy = $height / 2; $r = $d * 0.24
    $points = @(
        (New-Object System.Drawing.PointF ([single]($cx - $r * 0.75)), ([single]($cy - $r))),
        (New-Object System.Drawing.PointF ([single]($cx - $r * 0.75)), ([single]($cy + $r))),
        (New-Object System.Drawing.PointF ([single]($cx + $r * 1.05)), ([single]$cy))
    )
    $g.FillPolygon($white, [System.Drawing.PointF[]]$points)
    $g.Dispose()
    $bitmap.Save((Join-Path $assets $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}

New-Mark 'StoreLogo.png' 50 50 0.8
New-Mark 'Square44x44Logo.png' 44 44 0.8
New-Mark 'Square150x150Logo.png' 150 150 0.6
New-Mark 'Wide310x150Logo.png' 310 150 0.6
New-Mark 'SplashScreen.png' 620 300 0.5
Write-Host "Assets written to $assets"
