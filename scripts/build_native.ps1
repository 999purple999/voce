# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [ValidateSet("x64")]
    [string]$Architecture = "x64",
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $repoRoot "artifacts\native\win-$Architecture\$Configuration"
}
$OutDir = $OutDir.TrimEnd('\', '/')
$opusSrc = Join-Path $repoRoot "third_party\opus"
$oapvSrc = Join-Path $repoRoot "third_party\openapv"

if (-not (Test-Path -LiteralPath (Join-Path $opusSrc "CMakeLists.txt")) -or
    -not (Test-Path -LiteralPath (Join-Path $oapvSrc "CMakeLists.txt"))) {
    throw "Submoduli mancanti: esegui 'git submodule update --init --recursive'."
}

function Get-SourceCommit([string]$path) {
    $result = & git -C $path rev-parse HEAD 2>$null
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($result)) { throw "Commit git non rilevabile per $path" }
    return $result.Trim()
}
function Get-SourceVersion([string]$path) {
    $result = & git -C $path describe --tags --always 2>$null
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($result)) { return "unknown" }
    return $result.Trim()
}
function Get-Sha256([string]$path) {
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Assert-PeX64([string]$path) {
    $fs = [System.IO.File]::OpenRead($path)
    try {
        $br = New-Object System.IO.BinaryReader($fs)
        if ($br.ReadUInt16() -ne 0x5A4D) { throw "File non PE: $path" }
        $fs.Seek(0x3C, [System.IO.SeekOrigin]::Begin) | Out-Null
        $peOff = $br.ReadInt32()
        $fs.Seek($peOff, [System.IO.SeekOrigin]::Begin) | Out-Null
        if ($br.ReadUInt32() -ne 0x00004550) { throw "Header PE non valido: $path" }
        $machine = $br.ReadUInt16()
        if ($machine -ne 0x8664) { throw "PE non x64 (machine=0x$($machine.ToString('X4'))): $path" }
    }
    finally { $fs.Dispose() }
}

$opusCommit = Get-SourceCommit $opusSrc
$oapvCommit = Get-SourceCommit $oapvSrc
$opusVersion = Get-SourceVersion $opusSrc
$oapvVersion = Get-SourceVersion $oapvSrc
$infoPath = Join-Path $OutDir "build-info.json"
$expected = @("opus.dll", "oapv.dll", "oapv_app_dec.exe")
if (Test-Path -LiteralPath $infoPath) {
    try {
        $existing = Get-Content -LiteralPath $infoPath -Raw | ConvertFrom-Json
        $allPresent = $true
        foreach ($name in $expected) {
            $p = Join-Path $OutDir $name
            if (-not (Test-Path -LiteralPath $p)) { $allPresent = $false; break }
        }
        if ($allPresent -and $existing.configuration -eq $Configuration -and $existing.architecture -eq $Architecture -and
            $existing.opusCommit -eq $opusCommit -and $existing.openapvCommit -eq $oapvCommit) {
            $ok = $true
            foreach ($name in $expected) {
                $p = Join-Path $OutDir $name
                $entry = $existing.files.$name
                if (-not $entry -or (Get-Sha256 $p) -ne $entry.sha256) { $ok = $false; break }
            }
            if ($ok) {
                Write-Host "Native output già aggiornato: $OutDir (opus=$opusVersion $opusCommit, oapv=$oapvVersion $oapvCommit)"
                exit 0
            }
        }
    }
    catch { }
}

$cmake = (Get-Command cmake.exe -ErrorAction SilentlyContinue).Source
$ninja = (Get-Command ninja.exe -ErrorAction SilentlyContinue).Source
if (-not $cmake -or -not $ninja) {
    throw "cmake.exe e ninja.exe sono richiesti nel PATH per build-native."
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = ""
if (Test-Path -LiteralPath $vswhere) {
    $vsPath = (& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null | Select-Object -First 1)
}
$vcvars = if ($vsPath) { Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat" } else { "" }
if (-not $vcvars -or -not (Test-Path -LiteralPath $vcvars)) {
    throw "Visual Studio C++ Build Tools x64 non trovati (serve il workload Desktop development with C++)."
}
$vsVersion = if ($vsPath) { (& $vswhere -latest -products * -property catalog_productDisplayVersion 2>$null | Select-Object -First 1) } else { "unknown" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$buildRoot = Join-Path $OutDir "build"
if (Test-Path -LiteralPath $buildRoot) { Remove-Item -LiteralPath $buildRoot -Recurse -Force }
$opusBuild = Join-Path $buildRoot "opus"
$oapvBuild = Join-Path $buildRoot "openapv"

$opusOptions = @(
    "-G", "Ninja",
    "-DCMAKE_BUILD_TYPE=$Configuration",
    "-DBUILD_SHARED_LIBS=ON",
    "-DOPUS_BUILD_SHARED_LIBRARY=ON",
    "-DOPUS_BUILD_PROGRAMS=OFF",
    "-DOPUS_BUILD_TESTING=OFF",
    "-DOPUS_FIXED_POINT=OFF",
    "-DOPUS_CUSTOM_MODES=OFF",
    "-DOPUS_ENABLE_FLOAT_API=ON"
)
$oapvOptions = @(
    "-G", "Ninja",
    "-DCMAKE_BUILD_TYPE=$Configuration",
    "-DOAPV_BUILD_SHARED_LIB=ON",
    "-DOAPV_BUILD_APPS=ON",
    "-DENABLE_TESTS=OFF"
)

$bat = Join-Path $env:TEMP ("voce-native-" + [Guid]::NewGuid().ToString("N") + ".bat")
$log = Join-Path $env:TEMP ("voce-native-" + [Guid]::NewGuid().ToString("N") + ".log")
try {
    $lines = @(
        "@echo off",
        "call `"$vcvars`" >nul",
        "if errorlevel 1 exit /b 1",
        "`"$cmake`" -S `"$opusSrc`" -B `"$opusBuild`" $($opusOptions -join ' ') || exit /b 1",
        "`"$cmake`" --build `"$opusBuild`" --config $Configuration || exit /b 1",
        "`"$cmake`" -S `"$oapvSrc`" -B `"$oapvBuild`" $($oapvOptions -join ' ') || exit /b 1",
        "`"$cmake`" --build `"$oapvBuild`" --config $Configuration || exit /b 1"
    )
    Set-Content -LiteralPath $bat -Value ($lines -join "`r`n") -Encoding ASCII
    & cmd.exe /c "`"$bat`" > `"$log`" 2>&1"
    if ($LASTEXITCODE -ne 0) {
        Write-Host "--- Ultime righe log build native ---"
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 40 | ForEach-Object { Write-Host $_ } }
        throw "Compilazione nativa fallita (exit=$LASTEXITCODE). Log: $log"
    }
}
finally {
    if (Test-Path -LiteralPath $bat) { Remove-Item -LiteralPath $bat -Force -ErrorAction SilentlyContinue }
}

$copies = @{
    "opus.dll" = Join-Path $opusBuild "opus.dll"
    "oapv.dll" = Join-Path $oapvBuild "lib\oapv.dll"
    "oapv_app_dec.exe" = Join-Path $oapvBuild "bin\oapv_app_dec.exe"
}
foreach ($name in $copies.Keys) {
    if (-not (Test-Path -LiteralPath $copies[$name])) { throw "Output nativo mancante: $($copies[$name])" }
    Copy-Item -LiteralPath $copies[$name] -Destination (Join-Path $OutDir $name) -Force
    Assert-PeX64 (Join-Path $OutDir $name)
}
# oapv_app_enc.exe resta nel build tree ma non è consumato da runtime/test: non viene pubblicato.

$fileInfo = [ordered]@{}
foreach ($name in $expected) {
    $p = Join-Path $OutDir $name
    $fileInfo[$name] = [ordered]@{ bytes = (Get-Item -LiteralPath $p).Length; sha256 = (Get-Sha256 $p) }
}
$info = [ordered]@{
    schema = 1
    configuration = $Configuration
    architecture = $Architecture
    generatedAtUtc = (Get-Date).ToUniversalTime().ToString("o")
    cmake = (& $cmake --version | Select-Object -First 1)
    generator = "Ninja"
    compilerToolchain = "MSVC from Visual Studio $vsVersion ($vsPath)"
    opusCommit = $opusCommit
    opusVersion = $opusVersion
    opusOptions = $opusOptions
    openapvCommit = $oapvCommit
    openapvVersion = $oapvVersion
    openapvOptions = $oapvOptions
    files = $fileInfo
    notes = "oapv_app_enc.exe is built in the ignored build tree but not distributed; no consumer exists in runtime or tests."
}
$info | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $infoPath -Encoding UTF8
if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force -ErrorAction SilentlyContinue }
Write-Host "Native build completata: $OutDir"
Write-Host "  opus=$opusVersion ($opusCommit) oapv=$oapvVersion ($oapvCommit)"
