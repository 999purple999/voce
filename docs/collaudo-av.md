# Voce • Rapporto di collaudo A/V e stato di accettazione (Sezione K)

Data: **2026-12-26**  
Architettura confermata dall'utente: **Doppio profilo video (HEVC Main 10 + APV)** + **Full Sensor Readout / Open Gate** + **5 modalità OIS/EIS** + **OPUS 500 kbps CBR 10 ms** + **RNNoise NPU Qualcomm HTP V81** + **8 LUT 65³ `.cube` GPU FP16 su RTX 5080** + **Sincronizzazione A/V in nanosecondi** + **UI VOCE rosso 8-bit**.

> Vocabolario stati obbligatorio: **`superato`**, **`fallito`**, **`bloccato`**, **`da verificare`**.  
> Nessun obiettivo incompleto, simulato o dipendente da sessione fisica lunga è dichiarato come `superato`.

---

## 1. Riepilogo verifiche effettivamente misurate

| Area | Prova / Test | Risultato misurato | Stato |
|---|---|---|---|
| **NPU SM8850** | `NpuHardwareBenchmarkTest` su `25102PCBEG` (HyperOS `OS4.0.3.0.XPMEUXM`) | `NPU_FP16`: **`NPU HTP V81`**, `nonCpuFull=true`, `warmup=27.12 ms`, `total_p50=1.19 ms`, `p95=1.23 ms`, `p99=1.52 ms`, `pause_delta=-16.74 dB` (logcat: `libQnnHtp.so`, `BackendType: Htp(2)`, `qnn_partition_0`). | `superato` |
| **OpenAPV Windows** | `oapv.dll` (commit `c1d5c27c`, BSD-3-Clause) vs `oapv_app_dec.exe` (`OpenApvParityTests`) | **Parità bit-a-bit** su 5 frame 320×240 4:2:2 10-bit (`sample_synth_422_10.apv`), 32 export verificati con `dumpbin /EXPORTS`. | `superato` |
| **LUT 65³ + GPU FP16** | `ColorPipelineTests` su RTX 5080 (`Vortice.Direct3D11 3.9.0`) | Tutte le 8 LUT originali (`Neutra`, `Pelle`, `Ambra`, `Notte`, `Argento`, `Porcellana`, `Bosco`, `Palco`) corrispondono a SHA-256 catalogo, monotone, finite. `Neutra` CPU-vs-GPU `<= 1 codice @ 10 bit`. `Argento` `R==G==B`. File `.cube` malformati rifiutati. | `superato` |
| **OPUS 500 kbps (`libopus 1.5.2`)** | `Opus500KbpsTests` (Windows `opus.dll`) + `AudioPipelineAndOpusTest` (Android `Concentus 1.0.2`) | **Stereo**: `500.000 bps` CBR 10 ms esatti, Fullband, Complexity 10, DTX off, `OPUS_GET_LOOKAHEAD > 0`, entro MTU (`<= 1200 B` con header RTP/SRTP). **Mono**: **limite interno verificato di `libopus 1.5.2` = `300.000 bps`**. PLC attivo su perdita. | `superato` |
| **Pipeline Audio Float32 Android** | `AudioPipelineAndOpusTest` | HPF, EQ 3 bande, Noise Gate, Compressore, Gain rampa, Mixer, Limiter `-1 dBFS`, Mute che azzera e svuota ring waveform 2 s. | `superato` |
| **Full Sensor / Open Gate & OIS** | `SensorAndStabilizationTest` | 7 modalità lettura sensore (`Open Gate`, `Full FOV`, `4:3 pillarbox`, `16:9`, `21:9`, `9:16`, `Custom Crop` senza stretching) + 5 modalità stabilizzazione (`OFF`, `OIS Only`, `EIS Only`, `Hybrid` con guardia compatibilità, `Tripod/Studio`). | `superato` |
| **Orologio comune & Sincronia A/V** | `CommonClockTests` (Kotlin) + `AvSyncStressTests` (C#) | Orologio razionale `59.94 fps` (`1501/1502`), regressione `AudioTimestamp` +100 ppm, mappa PTS→cattura con drop, `AffineClockAligner` su jitter + 100 ppm, `JointAvScheduler` con `opusLookaheadNs` integrato una sola volta, card segnale assente dopo 250 ms, `FractionalResampler` ±200 ppm. | `superato` |
| **Trasporto DTLS-SRTP + RTP video** | `DtlsSrtpHandshakeTests` + `VideoRtpReassemblerTests` + `CrossPlatformVectorsTests` | DTLS 1.2 + `SRTP_AEAD_AES_128_GCM`, token monouso, anti-replay, frammentazione/riassemblaggio video 32 byte big-endian (riordino, duplicati, epoca obsoleta, rifiuto lunghezze malformate). | `superato` |
| **VB-CABLE live** | `VbCableAndAudioTests` | `CABLE Input` → `CABLE Output` `-24 dBFS` (`440 Hz`, coda `-96.00 dBFS`). | `superato` |
| **VirtualCamera & NVDEC probe** | `VirtualCameraAndNvdecTests` | `MFCreateVirtualCamera` disponibile su Windows build `26300`; `SharedCameraFrameBus` pubblica pattern numerato e azzera su `Offline`; probe MFT hardware HEVC eseguito. | `superato` |
| **UI rosso 8-bit WCAG AA** | `ContrastVerificationTest` | Tutte le coppie cromatiche (`#FFF0D1`/`#E6B9B0`/`#FFC052` su `#12080A`/`#210D11` e `#12080A` su `#FF363C`) ≥ 4.5:1. | `superato` |
| **Suite Windows completa (`1.3.0-rc3`)** | `dotnet test Voce.sln -c Release` + `camera-qa` + `audit-rc2/Probe` | **49/49 test** `superato`, `camera-qa` **3/3 trial `failures=0` (`7/7`)**, NVDEC RTX 5080 **1080p `p95=4.72 ms / 18.7 KB/f`** (`247.51 fps`) e **4K `p95=12.63 ms / 56.4 KB/f`** (`82.40 fps`), `stop` `20/20`, `resample` `10/10` (`6000/6000`). | `superato` |
| **Android `1.3.0-rc3` (`versionCode=4`)** | Gradle `:app`, `:color`, `:transport`, `:apv`, `:audio`, lint + `adb` + UIAutomator | `BUILD SUCCESSFUL`, lint `0` errori, APK installata su `25102PCBEG`, `under 48dp = 0`, `checked/selected=true` confermati su tutti e 3 i gruppi, `USB-C` nasconde QR Wi-Fi e mostra `PASSA A WI-FI`. | `superato` |

---

## 2. Prove bloccate o da verificare manualmente con operatore

| ID | Prova | Motivo / Procedura | Stato |
|---|---|---|---|
| **Prova #1 (`25102PCBEG` Camera2 → APV)** | `CameraApvHardwareProofTest` via USB | **30 frame reali** `1920×1080`, `422_10`, `chroma=2`, `bitDepth=10`, `HLG10`, `REALTIME`, `auSizeP50=223624 B`, `auSizeP95=438934 B`. Matrice salvata in `docs/capacita-video.json` (lenti `0/2/3/4/1`, OIS su `0/2/4`). | `superato` |
| **Prova #2 (OpenAPV decode campione reale)** | `oapv_app_dec.exe v1.1.4.0` su Windows | **`30/30` frame decodificati**, **`94 ms` totali (`3 ms/frame`, `319.149 fps`)**, exit code `0`. File temporaneo rimosso subito dopo la verifica. | `superato` |
| **AV-VCAM-COM** | Attivazione in-process COM `Voce.VirtualCamera.Source.comhost.dll` nel Windows Camera Frame Server da un secondo processo (OBS / Fotocamera Windows) | Richiede deploy DLL con ACL `LOCAL SERVICE` / `ALL APPLICATION PACKAGES` e registrazione `CLSID\InProcServer32`. `SharedCameraFrameBus` e disponibilità OS `MFCreateVirtualCamera` già verificati. | `da verificare` |
| **K-30MIN** | 4×30 min per preset APV + 10 min display spento + passaggio modalità `Nero` + confronto fps unici | Prova fisica lunga con operatore su dispositivo reale. | `da verificare` |
| **K-60MIN** | Studio 60 (60 min) con ciak/LED a inizio, metà e fine (errore p95 ≤ 20 ms @ 60 fps) | Prova fisica lunga in OBS con riferimento temporale comune. | `da verificare` |
| **K-NODEBUG** | Flusso completo con debug wireless disattivato + hotspot BE200 5 GHz | Prova manuale end-to-end. | `da verificare` |
| **K-OBS-LIP** | Verifica visiva meter `CABLE Output` e offset labiale in OBS Studio | Prova manuale in OBS. | `da verificare` |
