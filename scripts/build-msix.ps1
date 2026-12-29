# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

param(
    [string]$PublishDir = "",
    [string]$OutMsix = "",
    [string]$MakeAppx = "",
    [string]$Manifest = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    $PublishDir = Join-Path $repoRoot "windows\bin\voce-publish"
}
if ([string]::IsNullOrWhiteSpace($OutMsix)) {
    $OutMsix = Join-Path $repoRoot "windows\dist\Voce.Desktop.msix"
}
if ([string]::IsNullOrWhiteSpace($Manifest)) {
    $Manifest = Join-Path $repoRoot "windows\Voce.Desktop\AppxManifest.xml"
}

if (-not (Test-Path -LiteralPath $PublishDir)) {
    throw "Directory di publish non trovata: $PublishDir. Esegui prima 'just build-windows' oppure passa -PublishDir."
}
$PublishDir = (Resolve-Path -LiteralPath $PublishDir).Path
if (-not (Test-Path -LiteralPath $Manifest)) {
    throw "Manifest MSIX non trovato: $Manifest"
}

function Find-MakeAppx {
    param([string]$Explicit)
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        if (-not (Test-Path -LiteralPath $Explicit)) { throw "makeappx.exe non trovato: $Explicit" }
        return (Resolve-Path -LiteralPath $Explicit).Path
    }
    if (-not [string]::IsNullOrWhiteSpace($env:VOCE_MAKEAPPX) -and (Test-Path -LiteralPath $env:VOCE_MAKEAPPX)) {
        return $env:VOCE_MAKEAPPX
    }
    $cmd = Get-Command makeappx.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $sdkRoots = @()
    if ($env:WindowsSdkDir) { $sdkRoots += (Join-Path $env:WindowsSdkDir "bin") }
    if (${env:ProgramFiles(x86)}) { $sdkRoots += (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin") }
    if ($env:ProgramFiles) { $sdkRoots += (Join-Path $env:ProgramFiles "Windows Kits\10\bin") }
    foreach ($root in ($sdkRoots | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -Unique)) {
        $found = Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName "x64\makeappx.exe" } |
            Where-Object { Test-Path -LiteralPath $_ } |
            Select-Object -First 1
        if ($found) { return $found }
    }
    throw "makeappx.exe non trovato. Installa Windows SDK 10.0.26100 o passa -MakeAppx / imposta VOCE_MAKEAPPX."
}

$makeAppxPath = Find-MakeAppx -Explicit $MakeAppx

# Coerenza versione: AssemblyVersion/FileVersion del Desktop e Identity Version del manifest MSIX.
$desktopProj = Join-Path $repoRoot "windows\Voce.Desktop\Voce.Desktop.csproj"
[xml]$projXml = Get-Content -LiteralPath $desktopProj -Raw
$assemblyVersion = [string]$projXml.Project.PropertyGroup.AssemblyVersion
[xml]$manifestXml = Get-Content -LiteralPath $Manifest -Raw
$manifestNs = New-Object System.Xml.XmlNamespaceManager($manifestXml.NameTable)
$manifestNs.AddNamespace("m", "http://schemas.microsoft.com/appx/manifest/foundation/windows10")
$manifestVersion = $manifestXml.SelectSingleNode("/m:Package/m:Identity/@Version", $manifestNs).Value
if ($assemblyVersion -and ($assemblyVersion -ne $manifestVersion)) {
    throw "Versione MSIX non allineata: AppxManifest.xml=$manifestVersion, Voce.Desktop AssemblyVersion=$assemblyVersion."
}

$requiredFiles = @(
    "Voce.Desktop.exe",
    "Voce.Desktop.dll",
    "Voce.VirtualCamera.Source.comhost.dll",
    "Voce.VirtualCamera.Source.dll",
    "Voce.VirtualCamera.Source.deps.json",
    "Voce.VirtualCamera.Source.runtimeconfig.json",
    "opus.dll",
    "oapv.dll"
)
foreach ($file in $requiredFiles) {
    $path = Join-Path $PublishDir $file
    if (-not (Test-Path -LiteralPath $path)) {
        throw "File richiesto mancante nel publish: $path. Esegui 'just build-windows' o verifica Voce.Desktop.csproj/COM host."
    }
}
$lutDir = Join-Path $PublishDir "Assets\Luts"
$luts = @(Get-ChildItem -LiteralPath $lutDir -Filter "*.cube" -File -ErrorAction SilentlyContinue)
if ($luts.Count -ne 8 -or -not (Test-Path -LiteralPath (Join-Path $lutDir "catalog.json"))) {
    throw "LUT non complete in ${lutDir}: attesi 8 .cube + catalog.json (trovati $($luts.Count) .cube)."
}

$stage = Join-Path $env:TEMP ("voce_msix_stage_" + [Guid]::NewGuid().ToString("N"))
try {
    New-Item -ItemType Directory -Force -Path $stage | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $stage "Assets") | Out-Null
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutMsix) | Out-Null

    Copy-Item -Path (Join-Path $PublishDir "*") -Destination $stage -Recurse -Force
    Copy-Item -LiteralPath $Manifest -Destination (Join-Path $stage "AppxManifest.xml") -Force

    # Genera loghi pixel rosso 8-bit (#100A0D fondo + #FF414D rosso attivo + #FFF1D6 avorio)
    Add-Type -AssemblyName System.Drawing
    function Write-VocePixelIcon([string]$path, [int]$size) {
        $bmp = New-Object System.Drawing.Bitmap($size, $size)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::FromArgb(255, 0x10, 0x0A, 0x0D))
        $red = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 0xFF, 0x41, 0x4D))
        $ivory = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 0xFF, 0xF1, 0xD6))
        $u = [Math]::Max(2, [int]($size / 16))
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

    if (Test-Path -LiteralPath $OutMsix) { Remove-Item -LiteralPath $OutMsix -Force }
    & $makeAppxPath pack /d $stage /p $OutMsix /o
    if ($LASTEXITCODE -ne 0) { throw "makeappx fallito ($LASTEXITCODE)" }
    $hash = (Get-FileHash -LiteralPath $OutMsix -Algorithm SHA256).Hash
    Write-Host "MSIX creato: $OutMsix (Version=$manifestVersion, SHA256=$hash)"
}
finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
}
