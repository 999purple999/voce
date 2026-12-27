# Verifica e registro prove — Voce

> Stati ammessi (Postilla 8): **`superato`**, **`fallito`**, **`bloccato`**, **`da verificare`**.
> Nessun IP, porta o seriale ADB, segreto, password o audio personale è salvato in questo file.

## 1. Ambiente e hardware verificati

Data verifica: **2026-12-26**.

### Telefono Android reale (`adb shell getprop` una proprietà per volta)

| Proprietà | Valore atteso | Valore misurato | Esito |
|---|---|---|---|
| `ro.product.model` | `25102PCBEG` | `25102PCBEG` | `superato` |
| `ro.soc.model` | `SM8850` | `SM8850` (Hexagon HTP V81, `libSnpeHtpV81Skel.so`, `libcdsprpc.so`) | `superato` |
| `ro.build.version.release` | `17` | `17` | `superato` |
| `ro.build.version.sdk` | `37` | `37` | `superato` |
| `ro.mi.os.version.name` | `OS4.0` | `OS4.0` | `superato` |
| `ro.mi.os.version.incremental` | `OS4.0.3.0.XPMEUXM` | `OS4.0.3.0.XPMEUXM` | `superato` |
| Perfetto | disponibile | `/system/bin/perfetto` (`Perfetto v54.0`) | `superato` |
| Page size kernel | info | `4096` byte (APK comunque verificato per pagine **16 KB**) | `superato` |

### PC Windows reale

| Componente | Valore misurato |
|---|---|
| OS | Windows `10.0.26300` (build 26H2) |
| GPU | `NVIDIA GeForce RTX 5080 Laptop GPU` (nessun presupposto di NVDEC APV; decode OpenAPV CPU worker → D3D11 FP16) |
| Adattatore Wi-Fi | `Intel(R) Wi-Fi 7 BE200 320MHz` (`802.11n/a/ac/ax/be`) |
| `IsBandSupported` (probe read-only WinRT) | `SixGigahertz = False`, `FiveGigahertz = True`, `TwoPointFourGigahertz = True` |
| `NetworkOperatorTetheringManager` | Supporta `StartTetheringAsync(NetworkOperatorTetheringSessionAccessPointConfiguration)` e `TetheringWiFiAuthenticationKind` (`Wpa2`, `Wpa3TransitionMode`, `Wpa3`) |
| Driver audio virtuale | `VB-Audio Virtual Cable` (`CABLE Input` render, `CABLE Output` capture) |
| OBS Studio | Installato (`C:\Program Files\obs-studio\bin\64bit\obs64.exe`) |
| .NET SDK | `10.0.401` (LTS) + `Microsoft.WindowsDesktop.App 10.0.14` |
| Windows Kits / MSIX | `10.0.26100.0` (`makeappx.exe`, `signtool.exe`) |
| JDK / Android SDK / Gradle | OpenJDK `21.0.12.1`, `platforms/android-37.0`, `build-tools/36.0.0`, Gradle `9.9.0` |
| Python | `3.12.10` (`torch`, `numpy`, `scipy`, `soundfile`, `flatbuffers`, `ai-edge-litert==2.5.0`) |

## 2. Versioni fissate

- **Android (`voce/android/`)**: Gradle `9.9.0`, AGP `9.5.3` (Kotlin `2.2.10` integrato), Compose Compiler `2.2.10`, `minSdk = 37`, `compileSdk = 37`, `targetSdk = 37`, Compose BOM `2026.06.01`, LiteRT `2.5.0`, `litert-npu-runtime-qualcomm:2.5.0`, `qnn-runtime:2.53.0`, BouncyCastle `1.87`, CameraX `1.6.0`, ZXing `3.6.0`. **Zero codice applicativo Java/C/C++.**
- **Windows (`voce/windows/Voce.sln`)**: `.NET 10.0` LTS (`net10.0-windows10.0.26100.0`), `NAudio 3.4.0`, `BouncyCastle.Cryptography 2.7.0`, `QRCoder 1.10.0`, `xUnit 2.9.3`, `Microsoft.NET.Test.Sdk 18.13.0`.

## 3. Tabella stato fasi e prove (Base Audio + Estensione A/V)

| ID | Prova / Requisito | Comando / Configurazione | Risultato misurato | Stato |
|---|---|---|---|---|
| F1-ENV | Verifica `getprop`, SDK, WinRT, fonti (`docs/fonti.md`), protocollo (`docs/protocollo.md`) | `adb shell getprop ...` + `python scripts/gen_vectors.py` | Vedi Sezione 1 e `docs/fonti.md` | `superato` |
| F1-16KB-APK | Audit `check_apk_16kb.ps1` su `app-debug.apk` | `powershell -File scripts/check_apk_16kb.ps1` | `0` file Java/C/C++ applicativi; tutte le `20` librerie ARM64 ELF64 `.so` hanno `PT_LOAD p_align = 16384` (+ `8` `*Skel.so` DSP ELF32 FastRPC) | `superato` |
| F2-VBCABLE | Tono PC → `CABLE Input` → `CABLE Output` a `−24 dBFS` poi silenzio | `dotnet test Voce.sln -c Release` | `CABLE Input` 44100 Hz 2ch → `CABLE Output` 48000 Hz 2ch float32: **RMS `−27.10 dBFS`, Picco `−24.00 dBFS`, `440.0 Hz`**; coda silenzio **RMS/Picco `−96.00 dBFS`**. Adattamento automatico attivo. | `superato` |
| F2-OBS-METER | Movimento meter `CABLE Output` in GUI OBS Studio | Ispezione visiva OBS | In attesa verifica operatore | `da verificare` |
| F3-ML-EXPORT | Export RNNoise ufficiale Xiph (`rnnoise10Ga_12.pth`) in LiteRT statico + parità PyTorch (200 frame) | `voce/ml/export_rnnoise_litert.py` & `export_rnnoise_int8.py` | `fp32`: `rmse=4.42e-8`, `corr=0.9999999999997` (11.02 MB); `fp16`: `rmse=2.64e-5`, `corr=0.99999990` (5.53 MB); `int8`: `rmse=8.70e-3`, `corr=0.990516` (2.79 MB) | `superato` |
| F3-NPU-SM8850 | Esecuzione reale su Qualcomm Hexagon HTP V81 (`nonCpuFull=true` + log QNN) | `:app:connectedDebugAndroidTest` (`NpuHardwareBenchmarkTest`) su `25102PCBEG` | **`NPU_FP16`**: `verified=NPU HTP V81`, `fullAcc=true`, `nonCpuFull=true`, `warmup=27.12 ms`, `analysis_p50=0.08 ms`, `infer_p50=1.08 ms (p95=1.12 ms)`, `synth_p50=0.03 ms`, **`total_p50=1.19 ms, p95=1.23 ms, p99=1.52 ms`**, `pause_delta=-16.74 dB`. **`NPU_INT8`**: **`total_p50=1.19 ms, p95=1.24 ms, p99=1.52 ms`**, `pause_delta=-16.64 dB`. **`CPU_FP16`**: `total_p50=0.33 ms, p95=0.79 ms, p99=0.90 ms`, `pause_delta=-17.61 dB`. Logcat conferma `libQnnHtp.so`, `BackendType: Htp(2)`, `HtpPerformanceMode: Burst(2)`, `qnn_partition_0`. *(Nota: stimolo sintetico consonanti `cons_delta` da raffinare con voce/fricativa tonale).* | `superato` |
| F4-HOTSPOT | WinRT Hotspot `6 GHz → 5 GHz` + coesistenza Wi-Fi + QR v2 | `Voce.Hotspot` / MSIX `wiFiControl` | Probe BE200 `6 GHz=False`, `5 GHz=True`, `2.4 GHz=True` verificato; accensione live hotspot con telefono in attesa | `da verificare` |
| F4-CROSS-SRTP | Test incrociati Kotlin ↔ C# bit-per-bit RTP L16 + SRTP RFC 7714 + loopback DTLS 1.2 | `dotnet test Voce.sln -c Release` (`8/8` passati) + `gradlew test` | DTLS 1.2 + `SRTP_AEAD_AES_128_GCM` + pin SHA-256 + drop pre-auth + token `auth` → `ready` + decrypt 480 campioni + anti-replay (`585 ms`) | `superato` |
| F5-HYPEROS | Profiling Perfetto v54.0 baseline (3 s) su HyperOS 4 | `voce/scripts/profile_hyperos.ps1 -DurationSec 3` | Traccia `247 KB` acquisita e poi rimossa per igiene repo; batteria `75%`, temperatura `23.0 °C`, `Thermal Status: 0`. Sessioni lunghe a schermo bloccato ancora da eseguire. | `superato` |
| F6-UI | UI Compose M3 & WPF rosso 8-bit (Sezione J) | In corso | Da aggiornare alla direzione definitiva `VOCE rosso 8-bit` | `da verificare` |
| F7-BUILD-AUDIO | Build audio base `Voce.Desktop.msix` (`10.24 MB`) + `app-debug.apk` | `scripts/build-msix.ps1` + `gradlew assembleDebug` | Pacchetti base generati; da rigenerare dopo estensione A/V | `superato` |
| F7-NODEBUG | Flusso completo con debug wireless disattivato | Prova operatore | Da eseguire manualmente | `da verificare` |
| F7-30MIN | Sessioni da 30 min (CPU, NPU, NPU ottimizzata) + 4 preset APV × 30 min + Studio 60 min | Prova operatore | Da eseguire manualmente | `da verificare` |
| F7-100IMP | 100 impulsi correlati microfono → OBS (p50 < 50 ms, p95 < 100 ms) | `voce/scripts/measure_e2e_latency.py` | Script validato su ritardo sintetico `42.5 ms` (`100/100`, `0` dropout, `p50=p95=p99=42.5 ms`); misura reale su OBS da eseguire | `da verificare` |
| AV-OPENAPV | Compilazione `oapv.dll` + binding C# `Voce.Video` + parità `oapv_app_dec.exe` | `OpenApvParityTests` | `oapv.dll` (32 export, commit `c1d5c27c`) **parità bit-a-bit** su 5 frame 4:2:2 10-bit | `superato` |
| AV-PROOF1 | Prova #1: Camera2 → `c2.qti.apv.encoder` → file test breve su `25102PCBEG` | `am instrument` (`CameraApvHardwareProofTest`) | **30 frame reali** `1920×1080`, `profile=33 (422_10)`, `chroma=2 (4:2:2)`, `bitDepth=10`, `HLG10`, `TIMESTAMP_SOURCE=REALTIME`, `p50=223624 B`, `p95=438934 B` (`8.51 MB` totali). Matrice completa salvata in `docs/capacita-video.json`. | `superato` |
| AV-PROOF2 | Prova #2: decode campione reale #1 su Windows con OpenAPV | `oapv_app_dec.exe -i proof1_studio60.apv -v 2` | **`30/30` frame decodificati** in **`94 ms` (`3 ms/frame`, `319.149 fps`)**, exit code `0`. File temporaneo eliminato dopo la prova. | `superato` |
| AV-COLOR | 8 LUT originali 65³ `.cube` + `Voce.Color` D3D11 FP16 + parità CPU/GPU | `ColorPipelineTests` | `3/3` passati su RTX 5080 (`Neutra <= 1 codice @ 10 bit`, `Argento` `R==G==B`, SHA-256 catalogo, rifiuto `.cube` malformati) | `superato` |
| AV-OPUS | OPUS 500 kbps CBR 10 ms (`opus.dll v1.5.2` + Android `Concentus 1.0.2`) | `Opus500KbpsTests` + `AudioPipelineAndOpusTest` | Stereo: `500.000 bps` esatti; Mono: limite interno codec `300.000 bps`; `OPUS_GET_LOOKAHEAD > 0`; entro MTU `<= 1200 B` | `superato` |
| AV-SENSOR-OIS | Full Sensor / Open Gate + 5 modalità OIS/EIS + doppio profilo HEVC Main 10 / APV | `SensorAndStabilizationTest` + `NvdecHevcProbe` | Tutte le 7 modalità readout e 5 modalità stabilizzazione verificate da test unitari | `superato` |
| AV-SYNC | `Voce.Sync` + trasporto APV/HEVC DTLS-SRTP + `VideoRtpReassemblerTests` | `dotnet test Voce.sln -c Release` | `AvSyncStressTests` `3/3` + `VideoRtpReassemblerTests` `2/2` (`opusLookaheadNs` integrato una sola volta) | `superato` |
| AV-VCAM | `Voce.VirtualCamera.Source.comhost.dll` + `camera-qa` (oracle esterno, 3 trial) | `camera-qa/CameraQA.csproj` + `VirtualCameraQaTests` | **3/3 trial `failures=0` (`7/7` scenari verdi)**: 1080p, repeat PTS avanzato, UHD→1080p downscale 2×2, return, stale-1500ms→offline, offline, new-clock riancoraggio. Registrazione UAC `regsvr32` + apertura da OBS **da verificare**. | `superato` |
| AV-MSIX | Release `1.3.0-rc3` (`20261227-rc3`, `59` file MSIX) + `audit-rc2/Probe` | `dotnet test` + `audit-rc2/Probe` + `scripts/build-msix.ps1` + Gradle | **49/49 test Windows `superato`**, NVDEC RTX 5080 **1080p `p95=4.72 ms` (`247.51 fps`, `18.7 KB/f`)** e **4K `p95=12.63 ms` (`82.40 fps`, `56.4 KB/f`)**, `stop` `20/20`, `resample` `10/10` (`6000/6000`), Android `:app`/`:color`/`:transport`/`:apv`/`:audio` + lint `0` errori + APK `versionCode=4` installata. MSIX non firmato. | `superato` |
