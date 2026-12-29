# VOCE Studio A/V

Use an Android phone as a camera, screen source and microphone in OBS Studio on Windows. VOCE streams over a local Wi-Fi hotspot or USB-C tethering. Camera, screen and audio can run together, with a choice of camera, screen or picture-in-picture for the OBS video feed.

[English](#english) · [Italiano](#italiano)

## English

### First use

**You'll need** an ARM64 Android phone running Android API 37 or newer, a Windows 11 x64 PC (24H2 or newer), OBS Studio and [VB-CABLE](https://vb-audio.com/Cable/) if you want audio in OBS. Hardware encoding, 60 fps, 4K and on-device noise reduction acceleration depend on the phone and the selected mode.

1. Build the Windows app and Android APK (see below). Install the APK, register the VOCE virtual camera from an elevated PowerShell and open `Voce.Desktop.exe`.
2. In VOCE on Windows, start the hotspot and open the pairing QR. Scan it from VOCE on the phone and confirm Android's Wi-Fi prompt. USB-C tethering is available as another connection option.
3. In the phone's **Studio** view, enable **Camera**, **Screen** or **Audio**. Confirm Android's screen-sharing prompt when sharing the display.
4. In OBS, add **Video Capture Device** → **Voce Camera**. For the phone microphone, add **Audio Input Capture** → **CABLE Output** and set the OBS sample rate to **48 kHz**.
5. On the PC, choose the OBS feed in VOCE's **Studio** view. Start at 1080p30 or a supported 1080p60 preset. Verify motion and audio in OBS before going live. Use **Exit VOCE** to stop an app-owned hotspot and quit. Closing the window keeps VOCE running in the system tray.

### Build from source with `just`

Install [Git](https://git-scm.com/), [just](https://just.systems/), Python 3.12+, the **.NET 10 SDK x64**, **Windows SDK 10.0.26100**, CMake/Ninja (or Visual Studio 2022 with the C++ workload and .NET desktop workload) and **Android Studio** with its JDK and **Android SDK Platform 37**. A clean checkout must include the pinned submodules:

```powershell
git clone --recurse-submodules https://github.com/999purple999/voce.git
Set-Location voce
just bootstrap          # checks tools/SDKs and prints missing prerequisites
just test               # Windows functional tests + Android unit tests
just build-windows      # builds opus/openapv natively, then publishes Voce.Desktop
just build-android      # verifies runtime models, builds and stages the debug APK
just package-windows    # creates windows/dist/Voce.Desktop.msix
```

`just build-windows` compiles OpenAPV and Opus from `third_party/` into `artifacts/native/win-x64/Release`; no prebuilt DLLs are tracked. `just build-android` stages the three verified RNNoise LiteRT files from `ml/runtime/models/` (or `ml/.cache/models`) into generated Android assets instead of keeping a second copy under `android/`.

Runtime models and reproducible export:

```powershell
just download-models   # verify/copy runtime models into ml/.cache/models
just test-models       # host CPU LiteRT smoke test (needs ml/.venv from ml/requirements-smoke.txt)
just export-models     # download the verified RNNoise archive and re-export TFLite (needs ml/requirements.txt)
```

Weight redistribution terms for RNNoise/TFLite are still pending maintainer verification; see [docs/license-matrix.md](docs/license-matrix.md).

### Manual commands (without `just`)

```powershell
# Native Windows libraries + .NET publish
powershell -ExecutionPolicy Bypass -File scripts/build_native.ps1 -Configuration Release -Architecture x64
dotnet publish windows/Voce.Desktop/Voce.Desktop.csproj -c Release -r win-x64 --self-contained false -o .\windows\bin\voce-publish

# Functional tests (performance benchmark is separate: --filter "Category=Performance")
dotnet test windows/Voce.Tests/Voce.Tests.csproj -c Release --filter "Category!=Performance"

# Virtual camera registration (elevated PowerShell)
.\scripts\update-vcam-com.ps1 -SourceComDir (Resolve-Path .\windows\bin\voce-publish).Path

# Android (JDK from Android Studio, API 37)
python scripts/models.py runtime
Set-Location android
.\gradlew.bat :app:assembleDebug testDebugUnitTest
```

The debug APK is staged at `artifacts/android/Voce-debug.apk` by `just build-android` (Gradle output remains at `android/app/build/outputs/apk/debug/app-debug.apk`). Installation, COM registration, firewall rules, hardware profiling and signing are explicit recipes, never hidden dependencies of a normal build.

### Project, documentation and status

- `android/` — Kotlin/Compose Material 3 app, capture, encoding, RNNoise/LiteRT and transport.
- `windows/` — C# WPF desktop app, stream receiver, color pipeline, virtual camera and tests.
- `ml/` — RNNoise frontend/export scripts, verified model manifest and runtime model bootstrap.
- Living guides: [OBS setup](docs/guida-obs.md) · [Architecture and protocol](docs/architettura.md) · [Verification](docs/verification.md) · [Known issues](docs/known-issues.md) · [Contributing](CONTRIBUTING.md) · [License matrix](docs/license-matrix.md).
- Design decisions: [Desktop UI: Avalonia ADR](docs/adr/0001-desktop-ui-avalonia.md) · [Platform isolation and Linux PipeWire](docs/linux-pipewire.md).
- This tree is candidate `1.6.1-rc13`. Hardware-specific results and unverified manual scenarios are listed in [docs/verification.md](docs/verification.md); nothing pending is claimed as verified.

## Italiano

### Primo avvio

**Ti servono** un telefono Android ARM64 con API 37 o successiva, un PC Windows 11 x64 (24H2 o successiva), OBS Studio e [VB-CABLE](https://vb-audio.com/Cable/) per usare l'audio in OBS. Codifica hardware, 60 fps, 4K e accelerazione della riduzione del rumore dipendono dal telefono e dalla modalità scelta.

1. Compila l'app Windows e l'APK Android (sotto). Installa l'APK, registra la webcam virtuale VOCE da PowerShell come amministratore e avvia `Voce.Desktop.exe`.
2. Sul PC, avvia l'hotspot da VOCE e apri il QR di abbinamento. Scansionalo dal telefono nell'app VOCE e conferma la richiesta Wi-Fi di Android. Puoi usare anche il tethering USB-C.
3. Nella schermata **Studio** del telefono, attiva **Fotocamera**, **Schermo** o **Audio**. Per condividere lo schermo conferma la richiesta di Android.
4. In OBS aggiungi **Dispositivo di acquisizione video** → **Voce Camera**. Per il microfono aggiungi **Cattura audio in ingresso** → **CABLE Output** e imposta OBS a **48 kHz**.
5. Nella schermata **Studio** sul PC scegli cosa inviare a OBS, tra camera, schermo e schermo con camera in riquadro. Parti da 1080p30 o da un preset 1080p60 supportato. Controlla immagine e audio prima della diretta. Usa **Esci da VOCE** per chiudere l'app e spegnere l'hotspot creato da VOCE; la **X** mantiene l'app nell'area di notifica.

### Compilazione con `just`

Installa Git, [just](https://just.systems/), Python 3.12+, **.NET 10 SDK x64**, **Windows SDK 10.0.26100**, CMake/Ninja (oppure Visual Studio 2022 con workload C++ e .NET desktop) e **Android Studio** con il suo JDK e **Android SDK Platform 37**. Il clone deve includere i sottomoduli fissati:

```powershell
git clone --recurse-submodules https://github.com/999purple999/voce.git
Set-Location voce
just bootstrap
just test               # test funzionali Windows + unit test Android
just build-windows      # compila nativamente opus/openapv e pubblica Voce.Desktop
just build-android      # verifica i modelli runtime, compila e copia l'APK debug
just package-windows    # genera windows/dist/Voce.Desktop.msix
```

`just build-windows` compila OpenAPV e Opus dai sottomoduli in `artifacts/native/win-x64/Release` (nessuna DLL precompilata nel repository). `just build-android` prepara i tre file LiteRT verificati da `ml/runtime/models/` (o `ml/.cache/models`) negli asset generati di Android. I comandi manuali equivalenti sono nella sezione inglese; registrazione COM, regole firewall, profiling hardware e firma restano ricette esplicite.

I termini di redistribuzione dei pesi RNNoise/TFLite sono in attesa di verifica da parte del maintainer: vedi [docs/license-matrix.md](docs/license-matrix.md).

### Documentazione e stato

- [Guida OBS e VB-CABLE](docs/guida-obs.md)
- [Architettura, protocollo e sessione](docs/architettura.md)
- [Verifica e prove](docs/verification.md)
- [Problemi noti](docs/known-issues.md)
- [Contribuire](CONTRIBUTING.md)
- [Matrice licenze](docs/license-matrix.md)
- [ADR interfaccia desktop Avalonia](docs/adr/0001-desktop-ui-avalonia.md)
- [Isolamento piattaforma e Linux PipeWire](docs/linux-pipewire.md)

Il progetto è in fase candidate `1.6.1-rc13`; prestazioni e prove fisiche non ancora eseguite sono elencate in [docs/verification.md](docs/verification.md).

## License / Licenza

GPL-3.0-or-later. See [LICENSE](LICENSE), [additional permissions for supported runtimes](LICENSE-EXCEPTIONS.md), [third-party notices](NOTICE) and the machine-readable [REUSE](REUSE.toml) metadata ([license matrix](docs/license-matrix.md)).
