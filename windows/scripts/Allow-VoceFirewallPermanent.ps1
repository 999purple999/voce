# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

# Allow-VoceFirewallPermanent.ps1
# Crea le regole permanenti Windows Firewall per VOCE Studio confinate alla sottorete locale (LocalSubnet).
# Copre tutte le build future senza richiedere nuovi prompt firewall quando cambia la cartella di publish.

$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    $argsList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    Start-Process -FilePath "powershell.exe" -ArgumentList $argsList -Verb RunAs -Wait
    exit $LASTEXITCODE
}

$canonicalExe = Join-Path $env:LOCALAPPDATA "VOCE Studio\current\Voce.Desktop.exe"
$permRule = "VOCE-Studio-UDP-Local-In"
$exeRule = "VOCE-Studio-Current-Exe-In"
$ports = @("48720", "48721", "48722")

Remove-NetFirewallRule -DisplayName $permRule -ErrorAction SilentlyContinue
New-NetFirewallRule `
    -DisplayName $permRule `
    -Direction Inbound `
    -Action Allow `
    -Protocol UDP `
    -LocalPort $ports `
    -RemoteAddress LocalSubnet `
    -Profile Any `
    -Enabled True `
    -Description "VOCE Studio: consente UDP DTLS-SRTP (48720), USB discovery (48721) e Hotspot beacon (48722) solo su rete locale per tutte le build." | Out-Null

Remove-NetFirewallRule -DisplayName $exeRule -ErrorAction SilentlyContinue
New-NetFirewallRule `
    -DisplayName $exeRule `
    -Direction Inbound `
    -Action Allow `
    -Protocol UDP `
    -Program $canonicalExe `
    -LocalPort $ports `
    -RemoteAddress LocalSubnet `
    -Profile Any `
    -Enabled True `
    -Description "VOCE Studio: eseguibile canonico corrente in LocalAppData." | Out-Null

Write-Host "Regole firewall permanenti applicate con successo: $permRule, $exeRule"
