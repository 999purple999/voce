# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

param(
    [string]$PublishDir = "C:\Users\franc\Documents\github\voce\windows\Voce.Desktop\bin\Release\net10.0-windows10.0.26100.0\win-x64\publish",
    [string]$OutMsix = "C:\Users\franc\Documents\github\voce\windows\dist\Voce.Desktop.msix"
)

$ErrorActionPreference = "Stop"
$makeAppx = "C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\makeappx.exe"
$manifest = "C:\Users\franc\Documents\github\voce\windows\Voce.Desktop\AppxManifest.xml"

$stage = Join-Path $env:TEMP "voce_msix_stage"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $stage "Assets") | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path $OutMsix -Parent) | Out-Null

Copy-Item "$PublishDir\*" $stage -Recurse -Force
Copy-Item $manifest (Join-Path $stage "AppxManifest.xml") -Force

# Assicura la presenza di oapv.dll, opus.dll e le 8 LUT 65^3 nel pacchetto
Copy-Item "C:\Users\franc\Documents\github\voce\windows\native\x64\oapv.dll" $stage -Force
Copy-Item "C:\Users\franc\Documents\github\voce\windows\native\x64\opus.dll" $stage -Force

# Genera loghi pixel rosso 8-bit (#12080A fondo + #FF363C rosso attivo + #FFF0D1 avorio)
Add-Type -AssemblyName System.Drawing
function Write-VocePixelIcon([string]$path, [int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::FromArgb(255, 0x12, 0x08, 0x0A))
    $red = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 0xFF, 0x36, 0x3C))
    $ivory = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 0xFF, 0xF0, 0xD1))
    $u = [Math]::Max(2, [int]($size / 16))
    # Capsula microfono pixel + 3 barre
    $g.FillRectangle($ivory, 2*$u, 3*$u, 5*$u, 7*$u)
    $g.FillRectangle($red, 3*$u, 4*$u, 3*$u, 5*$u)
    $g.FillRectangle($ivory, 3*$u, 11*$u, 3*$u, 2*$u)
    $g.FillRectangle($red, 9*$u, 8*$u, 1*$u, 5*$u)
    $g.FillRectangle($red, 11*$u, 6*$u, 1*$u, 7*$u)
    $g.FillRectangle($red, 13*$u, 4*$u, 1*$u, 9*$u)
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $red.Dispose(); $ivory.Dispose(); $g.Dispose(); $bmp.Dispose()
}
Write-VocePixelIcon (Join-Path $stage "Assets\StoreLogo.png") 50
Write-VocePixelIcon (Join-Path $stage "Assets\Square44x44Logo.png") 44
Write-VocePixelIcon (Join-Path $stage "Assets\Square150x150Logo.png") 150

if (Test-Path $OutMsix) { Remove-Item $OutMsix -Force }
& $makeAppx pack /d $stage /p $OutMsix /o
if ($LASTEXITCODE -ne 0) { throw "makeappx fallito ($LASTEXITCODE)" }

Write-Host "MSIX creato: $OutMsix"
