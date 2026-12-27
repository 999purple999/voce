# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

param(
    [Parameter(Mandatory = $true)]
    [string]$SourceComDir,
    [string]$TargetDir = "C:\Program Files\VOCE Studio\Camera-1.3.1",
    [string]$BusDir = "C:\ProgramData\VOCE Studio\Bus"
)

# Script di aggiornamento amministratore verificato per Voce.VirtualCamera.Source (RC6).
# Controlla deps.json, architettura PE x64, CLSID esistente, backup+rollback, exit code di icacls e regsvr32.
$ErrorActionPreference = "Stop"

$clsid = "{a7e3c9b2-4f18-4d7a-9c21-5e8b3d0f1a62}"
$regPath = "Registry::HKEY_CLASSES_ROOT\CLSID\$clsid\InProcServer32"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw "Questo script richiede privilegi amministrativi (UAC). Avvialo con Start-Process -Verb RunAs."
}

function Test-PeX64([string]$Path) {
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        $br = New-Object System.IO.BinaryReader($fs)
        $mz = $br.ReadUInt16()
        if ($mz -ne 0x5A4D) { return $false }
        $fs.Seek(0x3C, [System.IO.SeekOrigin]::Begin) | Out-Null
        $peOff = $br.ReadInt32()
        $fs.Seek($peOff, [System.IO.SeekOrigin]::Begin) | Out-Null
        $pe = $br.ReadUInt32()
        if ($pe -ne 0x00004550) { return $false }
        $machine = $br.ReadUInt16()
        return ($machine -eq 0x8664)
    } finally {
        $fs.Dispose()
    }
}

$depsPath = Join-Path $SourceComDir "Voce.VirtualCamera.Source.deps.json"
if (-not (Test-Path $depsPath)) {
    throw "deps.json sorgente mancante: $depsPath"
}

$requiredFiles = @(
    "Voce.VirtualCamera.Source.comhost.dll",
    "Voce.VirtualCamera.Source.dll",
    "Voce.VirtualCamera.dll",
    "Voce.VirtualCamera.Source.deps.json",
    "Voce.VirtualCamera.Source.runtimeconfig.json"
)

# Controlla dipendenze aggiuntive da deps.json (es. DirectNCore.dll, WinRT.Runtime.dll, Microsoft.Windows.SDK.NET.dll)
$deps = Get-Content $depsPath -Raw | ConvertFrom-Json
foreach ($targetProp in $deps.targets.PSObject.Properties) {
    foreach ($libProp in $targetProp.Value.PSObject.Properties) {
        if ($libProp.Value.runtime) {
            foreach ($rtProp in $libProp.Value.runtime.PSObject.Properties) {
                $leaf = Split-Path $rtProp.Name -Leaf
                if ($requiredFiles -notcontains $leaf) {
                    $requiredFiles += $leaf
                }
            }
        }
    }
}

Write-Host "Verifica file sorgenti in $SourceComDir..."
$sourceHashes = @{}
foreach ($f in $requiredFiles) {
    $src = Join-Path $SourceComDir $f
    if (-not (Test-Path $src)) {
        # Accetta dipendenza gia presente nella cartella target se assente nella sorgente publish
        $existing = Join-Path $TargetDir $f
        if (Test-Path $existing) {
            Write-Host "  [RIUSO TARGET] $f"
            continue
        }
        throw "Dipendenza obbligatoria mancante: $src"
    }
    if ($f.EndsWith(".dll", [System.StringComparison]::OrdinalIgnoreCase)) {
        $isManaged = ($f -in @("Voce.VirtualCamera.Source.dll","Voce.VirtualCamera.dll","DirectNCore.dll","WinRT.Runtime.dll","Microsoft.Windows.SDK.NET.dll"))
        if (-not $isManaged -and -not (Test-PeX64 $src)) {
            throw "Libreria nativa non x64: $src"
        }
    }
    $sourceHashes[$f] = (Get-FileHash $src -Algorithm SHA256).Hash
    Write-Host "  [OK] $f SHA256=$($sourceHashes[$f])"
}

# Verifica che la registrazione CLSID attuale non appartenga ad un'altra app
$prevComhost = $null
if (Test-Path $regPath) {
    $prevComhost = (Get-ItemProperty $regPath).'(default)'
    if ($prevComhost -and ($prevComhost -notmatch 'Voce\.VirtualCamera\.Source\.comhost\.dll$')) {
        throw "CLSID $clsid registrato da un'altra applicazione: $prevComhost. Operazione annullata."
    }
}

# Arresta temporaneamente FrameServer solo se attivo (per evitare file bloccati)
$fsSvc = Get-Service FrameServer -ErrorAction SilentlyContinue
if ($fsSvc -and $fsSvc.Status -eq 'Running') {
    Write-Host "Arresto temporaneo servizio FrameServer..."
    Stop-Service FrameServer -Force -ErrorAction Stop
    Start-Sleep -Milliseconds 500
}

# Backup precedente prima della copia
$backupDir = $null
if (Test-Path $TargetDir) {
    $backupDir = Join-Path (Split-Path $TargetDir -Parent) ("Camera-backup-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
    Copy-Item (Join-Path $TargetDir "*") $backupDir -Recurse -Force
    Write-Host "Backup precedente salvato in: $backupDir"
}

try {
    if (-not (Test-Path $TargetDir)) {
        New-Item -ItemType Directory -Path $TargetDir -Force | Out-Null
    }
    foreach ($f in $sourceHashes.Keys) {
        $src = Join-Path $SourceComDir $f
        $dst = Join-Path $TargetDir $f
        Copy-Item $src $dst -Force
    }

    # ACL minime sulla cartella COM (solo lettura/esecuzione per LOCAL SERVICE)
    & icacls $TargetDir /grant "NT AUTHORITY\LOCAL SERVICE:(OI)(CI)(RX)" /T /Q
    if ($LASTEXITCODE -ne 0) {
        throw "icacls fallito su $TargetDir (exit=$LASTEXITCODE)"
    }

    # Cartella bus cross-session (Modify per LOCAL SERVICE e utente corrente)
    if (-not (Test-Path $BusDir)) {
        New-Item -ItemType Directory -Path $BusDir -Force | Out-Null
    }
    $userIdentity = "$env:USERDOMAIN\$env:USERNAME"
    & icacls $BusDir /grant "NT AUTHORITY\LOCAL SERVICE:(OI)(CI)(M)" /grant "${userIdentity}:(OI)(CI)(M)" /T /Q
    if ($LASTEXITCODE -ne 0) {
        throw "icacls fallito su $BusDir (exit=$LASTEXITCODE)"
    }

    # Registrazione COM con controllo esplicito ExitCode
    $comhost = Join-Path $TargetDir "Voce.VirtualCamera.Source.comhost.dll"
    $regProc = Start-Process -FilePath "$env:SystemRoot\System32\regsvr32.exe" -ArgumentList @('/s', "`"$comhost`"") -Wait -PassThru
    if ($regProc.ExitCode -ne 0) {
        throw "regsvr32 fallito per $comhost (exit=$($regProc.ExitCode))"
    }

    # Verifica post-installazione
    $regAfter = (Get-ItemProperty $regPath).'(default)'
    if ($regAfter -ne $comhost) {
        throw "Verifica registro fallita: atteso '$comhost', trovato '$regAfter'"
    }
    foreach ($f in $sourceHashes.Keys) {
        $dstHash = (Get-FileHash (Join-Path $TargetDir $f) -Algorithm SHA256).Hash
        if ($dstHash -ne $sourceHashes[$f]) {
            throw "Mismatch SHA-256 dopo copia per $f"
        }
    }

    Write-Host "Aggiornamento COM RC6 completato e verificato: $comhost"
    Write-Host "Bus cross-session pronto: $BusDir"
}
catch {
    Write-Error "ERRORE durante aggiornamento COM: $($_.Exception.Message)"
    if ($backupDir -and (Test-Path $backupDir)) {
        Write-Host "Esecuzione rollback da $backupDir..."
        Copy-Item (Join-Path $backupDir "*") $TargetDir -Recurse -Force
        if ($prevComhost -and (Test-Path $prevComhost)) {
            $rb = Start-Process -FilePath "$env:SystemRoot\System32\regsvr32.exe" -ArgumentList @('/s', "`"$prevComhost`"") -Wait -PassThru
            Write-Host "Rollback regsvr32 exit=$($rb.ExitCode)"
        }
    }
    throw
}
