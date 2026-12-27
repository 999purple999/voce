# Licenze, conformità GPLv3 e attribuzioni — VOCE Studio A/V

Data aggiornamento: **2026-12-27**.

## Licenza di VOCE Studio A/V

**VOCE Studio A/V** è rilasciato sotto licenza **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)**, con **Additional Permission ai sensi della Sezione 7 GPLv3** per il linking con Qualcomm QNN Runtime e runtime/driver proprietari di piattaforma:

- Testo integrale GPLv3: [`../LICENSE`](../LICENSE)
- Eccezione Sezione 7 GPLv3: [`../LICENSE-EXCEPTIONS.md`](../LICENSE-EXCEPTIONS.md)
- Attribuzioni complete terze parti: [`../NOTICE`](../NOTICE)

> **Perché GPLv3 e non GPLv2?** Il client Android dipende da librerie **Apache-2.0** (Jetpack Compose, AndroidX CameraX, ZXing, Google LiteRT), che sono pienamente compatibili con **GPL-3.0-or-later** ma incompatibili con GPLv2-only. Le restanti librerie di prima e terza parte sono sotto MIT, BSD-3-Clause o CC0-1.0, tutte compatibili con GPLv3.

## Android (`voce/android/`)

| Componente | Versione | Licenza | Note |
|---|---|---|---|
| Jetpack Compose BOM / Material 3 | `2026.06.01` | Apache-2.0 | UI dichiarativa Android (VOCE rosso 8-bit) |
| AndroidX Core / Lifecycle / Activity / CameraX | `1.17.0` / `2.9.4` / `1.11.0` / `1.6.0` | Apache-2.0 | Infrastruttura Android e scansione QR locale offline |
| Kotlin Coroutines Android | `1.10.2` | Apache-2.0 | Concorrenza asincrona |
| ZXing Core (`com.google.zxing:core`) | `3.6.0` | Apache-2.0 | Decodifica QR locale |
| LiteRT (`com.google.ai.edge.litert:litert`) | `2.5.0` | Apache-2.0 | Runtime `CompiledModel` CPU/NPU (`arm64-v8a`, pagine 16 KB) |
| LiteRT Qualcomm NPU Runtime (`litert-npu-runtime-qualcomm`) | `2.5.0` | Apache-2.0 | Plugin compilatore/dispatch LiteRT Qualcomm (`arm64-v8a`, pagine 16 KB) |
| Qualcomm AI Engine Direct (`com.qualcomm.qti:qnn-runtime`) | `2.53.0` | Qualcomm AI Hub Model License | Runtime Hexagon HTP V81 per SM8850; **coperto da Additional Permission Sez. 7 GPLv3** (`LICENSE-EXCEPTIONS.md`) |
| Bouncy Castle (`bctls/bcprov/bcpkix-jdk18on`) | `1.87` | MIT / Bouncy Castle License | DTLS 1.2 + `use_srtp` + AES-GCM |
| Concentus (`io.github.jaredmdobson:concentus`) | `1.0.2` | BSD-3-Clause | Port diretto di Xiph `libopus` (compatibile 16 KB) |

## Modello IA (`voce/ml/`)

| Componente | Origine / Hash | Licenza | Note |
|---|---|---|---|
| RNNoise (sorgente/architettura) | https://github.com/xiph/rnnoise | BSD-3-Clause | Analisi/sintesi in Kotlin puro; rete esportata in LiteRT a forme statiche |
| RNNoise pesi ufficiali | `rnnoise_data-0a8755f8...tar.gz` | Progetto Xiph RNNoise | SHA-256 verificato prima della conversione (`ml/model_manifest.json`) |

## Windows (`voce/windows/`) & Librerie native compilate

| Componente | Versione / Commit | Licenza | Note |
|---|---|---|---|
| **OpenAPV (`oapv.dll`, `oapv_app_dec/enc.exe`)** | `c1d5c27c43b38345d9caa4fab23fb77384ec5179` (`v1.1.4.0`) | BSD-3-Clause | Decoder ufficiale APV 4:2:2 10-bit (Copyright 2022 Samsung Electronics Co., Ltd.) |
| **Xiph `libopus` (`opus.dll`)** | `ddbe48383984d56acd9e1ab6a090c54ca6b735a6` (`v1.5.2`) | BSD-3-Clause | Codec OPUS 48 kHz Float32 (Copyright 2001–2023 Xiph.Org et al.) |
| `Vortice.Direct3D11` / `D3DCompiler` / `DXGI` | `3.9.0` | MIT | Pipeline colore GPU FP16 + LUT 3D 65³ + compositor PiP |
| `DirectNCore` | `1.18.0` | MIT | Interop COM Media Foundation (`Voce.VirtualCamera.Source`) |
| `Hardcodet.NotifyIcon.Wpf` | `2.0.1` | MIT | Icona tray Windows (`Voce.Tray`, verificato da `.nuspec` 2.0.1) |
| `NAudio` | `3.4.0` | MIT | Enumerazione MMDevice e uscita WASAPI shared |
| `BouncyCastle.Cryptography` | `2.7.0` | MIT / Bouncy Castle License | DTLS 1.2 server + `use_srtp` + AES-GCM |
| `QRCoder` | `1.10.0` | MIT | Generazione QR Voce v2 locale |
| `xUnit` (solo test) | `2.9.3` | Apache-2.0 | Suite test unitari/integrazione |
| 8 LUT creative 65³ `.cube` (`Assets/Luts/`) | Generazione locale (`scripts/generate_luts.py`) | CC0-1.0 | Originali Voce (`Neutra`, `Pelle`, `Ambra`, `Notte`, `Argento`, `Porcellana`, `Bosco`, `Palco`) |
| VB-CABLE (driver esterno non incluso) | Utente | Donationware / Freeware VB-Audio (https://vb-audio.com/Cable/) | **Non** redistribuito e **mai** installato in silenzio |
| FFmpeg `libswscale` (`swscale-9.dll` + `avutil-60.dll`, caricamento opzionale da OBS Studio) | Installazione OBS utente | LGPL-2.1+ / GPL (dipende dalla build OBS) | **Non** redistribuito da VOCE; usato solo dinamicamente se selezionato (`LibSwScaleConverter`). Default: `managed-parallel` BT.709. |
