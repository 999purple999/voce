# VOCE Studio A/V

**VOCE Studio A/V** trasforma uno smartphone Android in una sorgente wireless/USB-C **multi-stream sincronizzata** per **Windows** e **OBS Studio**:

- **Microfono wireless Opus 500 kbps** (48 kHz CBR 10 ms) con **soppressione del rumore neurale RNNoise** eseguita sul telefono tramite **LiteRT** e acceleratore **Qualcomm Hexagon HTP V81** (`SM8850`), con fallback CPU.
- **Fotocamera & Schermo sincronizzati**: streaming **HEVC Main / Main10** (decodifica hardware NVIDIA NVDEC su Windows) e opzione **APV 4:2:2 10-bit** (OpenAPV `oapv.dll`), cattura schermo `MediaProjection` indipendente, pipeline **LUT 3D 65³ D3D11**, composizione **PiP GPU**.
- **Uscite Windows native per OBS**: webcam virtuale Media Foundation (`Voce Camera` via `SharedCameraFrameBus` + server COM `Voce.VirtualCamera.Source`) e instradamento audio WASAPI verso **VB-CABLE** (`CABLE Input` → `CABLE Output`).
- **Rete locale cifrata (`voce-v2`)**: Hotspot PC 5 GHz (WinRT `NetworkOperatorTetheringManager`), discovery USB-C (`48721`), auto-reconnect hotspot (`48722`), abbinamento QR `voce://v2`, canale unico UDP `48720` multiplexato **DTLS 1.2 + SRTP `AEAD_AES_128_GCM`** con 3 SSRC separati e sincronizzazione clock affine (`CLOCK_BOOTTIME` ↔ `QPC`).

## Struttura del repository

- `android/` — Progetto Android Studio (Kotlin, Compose Material 3, `minSdk = compileSdk = targetSdk = 37`, 10 moduli Gradle): `:app`, `:audio`, `:inference`, `:transport`, `:diagnostics`, `:clock`, `:apv`, `:camera`, `:color`, `:design`.
- `windows/Voce.sln` — Soluzione `.NET 10` x64 (11 progetti C#): `Voce.Desktop`, `Voce.Hotspot`, `Voce.Transport`, `Voce.Audio`, `Voce.Video`, `Voce.Color`, `Voce.Sync`, `Voce.VirtualCamera`, `Voce.VirtualCamera.Source`, `Voce.Tray`, `Voce.Tests`.
- `third_party/` — Git submodule ufficiali: `openapv` (`v1.1.4.0`, BSD-3-Clause) e `opus` (`v1.5.2`, BSD-3-Clause).
- `ml/` — Script Python riproducibili per esportare RNNoise in LiteRT FP32/FP16/INT8 (`export_rnnoise_litert.py`, `export_rnnoise_int8.py`, `generate_calibration_data.py`, `model_manifest.json`).
- `docs/` — Documentazione tecnica (`protocollo.md`, `contratto-sessione.md`, `modello-ia.md`, `guida-obs.md`, `licenze.md`, `fonti.md`, `verifica.md`, registri di collaudo e vettori di test).
- `scripts/` — `gen_vectors.py`, `generate_luts.py`, `check_apk_16kb.ps1`, `build-msix.ps1`, `update-vcam-com.ps1`, `profile_hyperos.ps1`, `measure_e2e_latency.py`.

## Clone (con submodule)

```powershell
git clone --recursive https://github.com/999purple999/voce.git
```

Se hai già clonato senza `--recursive`:

```powershell
git submodule update --init --recursive
```

## Build e test

### Windows (.NET 10 x64)

```powershell
cd windows
dotnet restore Voce.sln
dotnet build Voce.sln -c Release
dotnet test Voce.sln -c Release
dotnet publish Voce.Desktop\Voce.Desktop.csproj -c Release -r win-x64 --self-contained false
powershell -ExecutionPolicy Bypass -File ..\scripts\build-msix.ps1
```

### Android (Kotlin, API 37, Gradle 9.9.0)

```powershell
cd android
.\gradlew.bat lint test assembleDebug
powershell -ExecutionPolicy Bypass -File ..\scripts\check_apk_16kb.ps1
```

## Documentazione

- Guida VB-CABLE e OBS: [`docs/guida-obs.md`](docs/guida-obs.md)
- Specifiche protocollo e QR `voce://v2`: [`docs/protocollo.md`](docs/protocollo.md)
- Modello IA e verifica Qualcomm HTP V81: [`docs/modello-ia.md`](docs/modello-ia.md)
- Stato verifiche hardware e software: [`docs/verifica.md`](docs/verifica.md)

## Licenza

**VOCE Studio A/V** è distribuito sotto licenza **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)** — vedi [`LICENSE`](LICENSE).

È inclusa una **Additional Permission ai sensi della Sezione 7 GPLv3** per consentire il linking e la distribuzione con Qualcomm QNN Runtime (`com.qualcomm.qti:qnn-runtime`) e runtime/driver di piattaforma — vedi [`LICENSE-EXCEPTIONS.md`](LICENSE-EXCEPTIONS.md).

L'elenco completo delle dipendenze di terze parti, copyright e componenti esterni non redistribuiti (VB-CABLE, FFmpeg `libswscale`) si trova in [`NOTICE`](NOTICE) e [`docs/licenze.md`](docs/licenze.md).
