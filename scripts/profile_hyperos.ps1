# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

param(
    [int]$DurationSec = 10,
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $repoRoot "artifacts\perf\hyperos"
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$adb = (Get-Command adb -ErrorAction SilentlyContinue).Source
if (-not $adb) { $adb = "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe" }

Write-Host "=== Profiling HyperOS 4 (Perfetto v54.0) ==="
Write-Host "Acquisizione telemetria batteria e termica (pre)..."
& $adb shell "dumpsys battery" | Out-File -FilePath (Join-Path $OutDir "battery_pre.txt") -Encoding utf8
& $adb shell "dumpsys thermalservice" | Out-File -FilePath (Join-Path $OutDir "thermal_pre.txt") -Encoding utf8

Write-Host "Avvio traccia Perfetto ($DurationSec s)..."
$traceRemote = "/data/misc/perfetto-traces/voce_trace.perfetto-trace"
$cfg = @"
buffers: { size_kb: 16384 fill_policy: RING_BUFFER }
data_sources: {
  config {
    name: "linux.ftrace"
    ftrace_config {
      ftrace_events: "sched/sched_switch"
      ftrace_events: "sched/sched_wakeup"
      ftrace_events: "power/cpu_frequency"
    }
  }
}
duration_ms: $($DurationSec * 1000)
"@
$cfgPath = Join-Path $OutDir "perfetto_cfg.pbtxt"
Set-Content -Path $cfgPath -Value $cfg -Encoding ascii
Get-Content $cfgPath -Raw | & $adb shell "perfetto --txt -c - -o $traceRemote"
$traceLocal = Join-Path $OutDir "voce_trace.perfetto-trace"
& $adb pull $traceRemote $traceLocal

& $adb shell "dumpsys battery" | Out-File -FilePath (Join-Path $OutDir "battery_post.txt") -Encoding utf8
& $adb shell "dumpsys thermalservice" | Out-File -FilePath (Join-Path $OutDir "thermal_post.txt") -Encoding utf8
Write-Host "Completato. File salvati in $OutDir"
