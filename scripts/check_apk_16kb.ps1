# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

param(
    [string]$ApkPath = "",
    [string]$AndroidRoot = ""
)

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ApkPath)) {
    $ApkPath = Join-Path $repoRoot "android\app\build\outputs\apk\debug\app-debug.apk"
}
if ([string]::IsNullOrWhiteSpace($AndroidRoot)) {
    $AndroidRoot = Join-Path $repoRoot "android"
}

$ErrorActionPreference = "Stop"

Write-Host "=== 1. Verifica assenza sorgenti Java / C / C++ applicativi (Postilla 8.01) ==="
$forbidden = Get-ChildItem -Path $AndroidRoot -Recurse -Include *.java,*.c,*.cpp,*.cc,*.cxx,*.h,*.hpp -File |
    Where-Object { $_.FullName -notmatch '\\build\\' }
if ($forbidden.Count -gt 0) {
    Write-Host "FALLITO: trovati file vietati:" -ForegroundColor Red
    $forbidden | Select-Object -ExpandProperty FullName
    exit 1
} else {
    Write-Host "SUPERATO: 0 file .java/.c/.cpp/.h applicativi in $AndroidRoot" -ForegroundColor Green
}

Write-Host "=== 2. Audit allineamento ELF 16 KB (arm64-v8a) nell'APK ==="
if (-not (Test-Path $ApkPath)) {
    Write-Host "APK non trovato: $ApkPath" -ForegroundColor Red
    exit 1
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($ApkPath)
$soEntries = $zip.Entries | Where-Object { $_.FullName -like "lib/arm64-v8a/*.so" } | Sort-Object FullName
$allOk = $true
$count = 0
foreach ($e in $soEntries) {
    $count++
    $s = $e.Open()
    $ms = New-Object System.IO.MemoryStream
    $s.CopyTo($ms)
    $s.Dispose()
    $b = $ms.ToArray()
    $ms.Dispose()
    $phoff = [BitConverter]::ToUInt64($b, 32)
    $phentsize = [BitConverter]::ToUInt16($b, 54)
    $phnum = [BitConverter]::ToUInt16($b, 56)
    $minAlign = [UInt64]::MaxValue
    for ($i = 0; $i -lt $phnum; $i++) {
        $off = [int]($phoff + $i * $phentsize)
        $pType = [BitConverter]::ToUInt32($b, $off)
        if ($pType -eq 1) { # PT_LOAD
            $pAlign = [BitConverter]::ToUInt64($b, $off + 48)
            if ($pAlign -lt $minAlign) { $minAlign = $pAlign }
        }
    }
    $ok = ($minAlign -ge 16384)
    if (-not $ok) { $allOk = $false }
    $tag = if ($ok) { "OK" } else { "FAIL" }
    Write-Host ("  [{0}] {1} ({2:N2} MB) -> min PT_LOAD p_align = {3}" -f $tag, $e.FullName, ($e.Length / 1MB), $minAlign)
}
$zip.Dispose()

Write-Host "Totale librerie arm64-v8a controllate: $count"
if (-not $allOk) {
    Write-Host "ATTENZIONE: almeno una libreria .so non Ã¨ allineata a 16 KB!" -ForegroundColor Yellow
    exit 2
}
Write-Host "SUPERATO: tutte le librerie arm64-v8a hanno p_align >= 16384." -ForegroundColor Green

