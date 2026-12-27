# Licenze di terze parti e attribuzioni — Voce

Data aggiornamento: **2026-12-26**.

## Android (`voce/android/`)

| Componente | Versione | Licenza | Note |
|---|---|---|---|
| Jetpack Compose BOM / Material 3 | `2026.06.01` | Apache 2.0 | UI dichiarativa Android (VOCE rosso 8-bit) |
| AndroidX CameraX (`camera-*`) | `1.6.0` | Apache 2.0 | Scansione QR locale offline |
| ZXing Core (`com.google.zxing:core`) | `3.6.0` | Apache 2.0 | Decodifica QR locale |
| LiteRT (`com.google.ai.edge.litert:litert`) | `2.5.0` | Apache 2.0 | Runtime `CompiledModel` CPU/NPU (`arm64-v8a`, pagine 16 KB) |
| LiteRT Qualcomm NPU Runtime (`litert-npu-runtime-qualcomm`) | `2.5.0` | Apache 2.0 | Plugin compilatore/dispatch LiteRT Qualcomm (`arm64-v8a`, pagine 16 KB) |
| Qualcomm AI Engine Direct (`com.qualcomm.qti:qnn-runtime`) | `2.53.0` | Qualcomm Software License | Librerie runtime Hexagon HTP V81 per SM8850 |
| Bouncy Castle (`bctls/bcprov/bcpkix-jdk18on`) | `1.87` | MIT / Bouncy Castle License | DTLS 1.2 + `use_srtp` + AES-GCM |
| Concentus (`io.github.jaredmdobson:concentus`) | `1.0.2` | BSD-3-Clause | Port diretto di Xiph `libopus` (compatibile 16 KB) |

## Modello IA (`voce/ml/`)

| Componente | Origine / Hash | Licenza | Note |
|---|---|---|---|
| RNNoise (sorgente/architettura) | https://github.com/xiph/rnnoise | BSD-3-Clause | Analisi/sintesi in Kotlin puro; rete esportata in LiteRT a forme statiche |
| RNNoise pesi ufficiali | `rnnoise_data-0a8755f8...tar.gz` | Progetto Xiph RNNoise | SHA-256 verificato prima della conversione |

## Windows (`voce/windows/`) & Librerie native compilate

| Componente | Versione / Commit | Licenza | Note |
|---|---|---|---|
| **OpenAPV (`oapv.dll`)** | `c1d5c27c43b38345d9caa4fab23fb77384ec5179` (v1.1.4.0) | BSD-3-Clause | Decoder ufficiale APV 4:2:2 10-bit (MSVC 18) |
| **Xiph `libopus` (`opus.dll`)** | `v1.5.2` | BSD-3-Clause | Codec OPUS 48 kHz Float32 (MSVC 18, AVX2/SSE4.1) |
| `Vortice.Direct3D11` / `D3DCompiler` / `DXGI` | `3.9.0` | MIT | Pipeline colore GPU FP16 + LUT 3D 65³ |
| `DirectNCore` | `1.18.0` | MIT | Interop COM Media Foundation (`Voce.VirtualCamera`) |
| `Hardcodet.NotifyIcon.Wpf` | `2.0.1` | CPOL / MIT | Icona tray Windows (`Voce.Tray`) |
| `NAudio` | `3.4.0` | MIT | Enumerazione MMDevice e uscita WASAPI shared |
| `BouncyCastle.Cryptography` | `2.7.0` | MIT / Bouncy Castle License | DTLS 1.2 server + `use_srtp` + AES-GCM |
| `QRCoder` | `1.10.0` | MIT | Generazione QR Voce v2 locale |
| 8 LUT creative 65³ `.cube` (`Assets/Luts/`) | Generazione locale (`scripts/generate_luts.py`) | CC0-1.0 | Originali Voce (`Neutra`, `Pelle`, `Ambra`, `Notte`, `Argento`, `Porcellana`, `Bosco`, `Palco`) |
| VB-CABLE (driver esterno non incluso) | Utente | Donationware / Freeware VB-Audio (https://vb-audio.com/Cable/) | **Non** redistribuito e **mai** installato in silenzio |
| FFmpeg `libswscale` (`swscale-9.dll` + `avutil-60.dll`, caricamento opzionale da OBS Studio) | Installazione OBS utente | LGPL-2.1+ / GPL (dipende dalla build OBS) | **Non** redistribuito da VOCE; usato solo dinamicamente se selezionato (`LibSwScaleConverter`). Default: `managed-parallel` BT.709. |
