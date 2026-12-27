# Voce — Microfono wireless cifrato per OBS con soppressione rumore neurale

**Voce** trasforma il telefono Android in un microfono wireless locale a bassa latenza per **OBS Studio** su Windows, con:
- **Hotspot locale** generato dal PC (WinRT `NetworkOperatorTetheringManager`, preferenza 6 GHz → 5 GHz, WPA3).
- **Abbinamento QR temporaneo** (schema `voce://v2`, scadenza 120 s, zero credenziali nei log).
- **Trasporto esclusivamente UDP cifrato** (DTLS 1.2 + RFC 5764 `use_srtp` + SRTP `AEAD_AES_128_GCM` RFC 7714, RTP L16 mono 48 kHz big-endian `PT=96`, 480 campioni / 960 byte ogni 10 ms).
- **Soppressione rumore neurale sul telefono** (Xiph RNNoise ufficiale esportato in LiteRT statico FP32/FP16/INT8, backend CPU riferimento e Qualcomm Hexagon HTP V81 su SM8850).
- **Zero codice applicativo Java/C/C++ su Android** (100% Kotlin + Jetpack Compose Material 3 + Gradle Kotlin DSL, `minSdk = compileSdk = targetSdk = 37`).

## Struttura del repository

- `android/` — Progetto Android Studio (5 moduli Kotlin): `:app`, `:audio`, `:inference`, `:transport`, `:diagnostics`.
- `windows/Voce.sln` — Soluzione .NET 10 LTS (5 progetti C#): `Voce.Desktop` (WPF/XAML + `AppxManifest.xml`), `Voce.Hotspot`, `Voce.Transport`, `Voce.Audio`, `Voce.Tests`.
- `ml/` — Pipeline Python riproducibile (`export_rnnoise_litert.py`, `export_rnnoise_int8.py`, `generate_calibration_data.py`, `model_manifest.json`).
- `docs/` — `fonti.md`, `protocollo.md`, `licenze.md`, `modello-ia.md`, `guida-obs.md`, `verifica.md`, `test-vectors/voce_vectors.json`.
- `scripts/` — `gen_vectors.py`, `check_apk_16kb.ps1`, `build-msix.ps1`, `profile_hyperos.ps1`, `measure_e2e_latency.py`.

## Build e test rapidi

### Windows (.NET 10 LTS)
```powershell
cd windows
dotnet restore Voce.sln
dotnet build Voce.sln -c Release
dotnet test Voce.sln -c Release
dotnet publish Voce.Desktop\Voce.Desktop.csproj -c Release -r win-x64 --self-contained false
powershell -ExecutionPolicy Bypass -File ..\scripts\build-msix.ps1
```
Output MSIX: `windows\dist\Voce.Desktop.msix` (include `<DeviceCapability Name="wiFiControl"/>`). Per l'installazione locale occorre firmarlo con un certificato di sviluppo attendibile tramite `signtool.exe`.

### Android (Kotlin, API 37, Gradle 9.9.0)
```powershell
cd android
.\gradlew.bat lint test assembleDebug
powershell -ExecutionPolicy Bypass -File ..\scripts\check_apk_16kb.ps1
.\gradlew.bat connectedDebugAndroidTest
```

### Guida OBS e report verifiche
- Configurazione VB-CABLE e OBS: [`docs/guida-obs.md`](docs/guida-obs.md)
- Stato di tutte le prove (distinte tra simulate, reali su hardware e manuali): [`docs/verifica.md`](docs/verifica.md)
- Specifiche protocollo e QR v2: [`docs/protocollo.md`](docs/protocollo.md)
- Modello IA e matrice SM8850: [`docs/modello-ia.md`](docs/modello-ia.md)
