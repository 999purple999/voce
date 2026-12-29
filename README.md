# VOCE Studio A/V

Use an Android phone as a camera, screen source and microphone in OBS Studio on Windows. VOCE streams over a local Wi-Fi hotspot or USB-C tethering. Camera, screen and audio can run together, with a choice of camera, screen or picture-in-picture for the OBS video feed.

[English](#english) · [Italiano](#italiano)

## English

### First use

**You'll need** an ARM64 Android phone running Android API 37 or newer, a Windows 11 x64 PC (24H2 or newer), OBS Studio and [VB-CABLE](https://vb-audio.com/Cable/) if you want audio in OBS. Hardware encoding, 60 fps, 4K and on-device noise reduction acceleration depend on the phone and the selected mode.

1. Build the Windows app and Android APK using the steps below. Install the APK, register the VOCE virtual camera on Windows and open `Voce.Desktop.exe`.
2. In VOCE on Windows, start the hotspot and open the pairing QR. Scan it from VOCE on the phone and confirm Android's Wi-Fi prompt. USB-C tethering is available as another connection option.
3. In the phone's **Studio** view, enable **Camera**, **Screen** or **Audio**. Confirm Android's screen-sharing prompt when sharing the display.
4. In OBS, add **Video Capture Device** → **Voce Camera**. For the phone microphone, add **Audio Input Capture** → **CABLE Output** and set the OBS sample rate to **48 kHz**.
5. On the PC, choose the OBS feed in VOCE's **Studio** view. Start at 1080p30 or a supported 1080p60 preset. Verify motion and audio in OBS before going live. Use **Exit VOCE** to stop an app-owned hotspot and quit. Closing the window with **×** keeps VOCE running in the system tray.

### Build from source

On Windows, install the **.NET 10 SDK x64** and **Windows SDK 10.0.26100**. For Android, use **Android Studio**, its bundled JDK and **Android SDK Platform 37**. Run the following in PowerShell.

```powershell
git clone --recurse-submodules https://github.com/999purple999/voce.git
Set-Location voce
dotnet build windows/Voce.VirtualCamera.Source/Voce.VirtualCamera.Source.csproj -c Release -p:Platform=x64
dotnet publish windows/Voce.Desktop/Voce.Desktop.csproj -c Release -r win-x64 --self-contained false -o .\windows\bin\voce-publish
dotnet test windows/Voce.Tests/Voce.Tests.csproj -c Release
```

To register **Voce Camera**, run `.\scripts\update-vcam-com.ps1 -SourceComDir (Resolve-Path .\windows\bin\voce-publish).Path` from an elevated PowerShell at the repo root. Launch `.\windows\bin\voce-publish\Voce.Desktop.exe`.

Open `android/` in Android Studio and select its bundled JDK for Gradle. Build and install from Android Studio, or run the wrapper with that JDK configured and API 37 installed.

```powershell
Set-Location android
.\gradlew.bat :app:assembleDebug testDebugUnitTest
```

The APK is at `android/app/build/outputs/apk/debug/app-debug.apk` relative to the repository root. You can install it from Android Studio or with `adb install -r` and the APK path on a connected device.

### Project and status

- `android/` contains the Kotlin app, capture, encoding and noise suppression. `windows/` contains the C# desktop app, stream receiver, virtual camera and tests.
- See the [OBS setup guide](docs/guida-obs.md), [protocol notes](docs/protocollo.md) and [RC12 validation log](docs/registro-collaudo-rc12.md) for technical details and the scenarios tested. These documents are in Italian.
- This is a release candidate source tree. The RC12 log describes that tested build. Actual performance varies with the phone, selected streams, GPU and local network.

## Italiano

### Primo avvio

**Ti servono** un telefono Android ARM64 con API 37 o successiva, un PC Windows 11 x64 (24H2 o successiva), OBS Studio e [VB-CABLE](https://vb-audio.com/Cable/) per usare l'audio in OBS. Codifica hardware, 60 fps, 4K e accelerazione della riduzione del rumore dipendono dal telefono e dalla modalità scelta.

1. Compila l'app Windows e l'APK Android seguendo [i comandi di build](#build-from-source). Installa l'APK, registra la webcam virtuale su Windows come descritto nella sezione di build e avvia `Voce.Desktop.exe`.
2. Sul PC, avvia l'hotspot da VOCE e apri il QR di abbinamento. Scansionalo dal telefono nell'app VOCE e conferma la richiesta Wi-Fi di Android. Puoi usare anche il tethering USB-C.
3. Nella schermata **Studio** del telefono, attiva **Camera**, **Schermo** o **Audio**. Per condividere lo schermo conferma la richiesta di Android.
4. In OBS aggiungi **Dispositivo di acquisizione video** → **Voce Camera**. Per il microfono aggiungi **Cattura audio in ingresso** → **CABLE Output** e imposta OBS a **48 kHz**.
5. Nella schermata **Studio** sul PC scegli cosa inviare a OBS, tra camera, schermo e schermo con camera in riquadro. Parti da 1080p30 o da un preset 1080p60 supportato. Controlla immagine e audio prima della diretta. Usa **Esci da VOCE** per chiudere l'app e spegnere l'hotspot creato da VOCE. La **×** mantiene l'app in esecuzione nell'area di notifica.

### Compilazione e stato

Per Windows usa **SDK .NET 10 x64** e **Windows SDK 10.0.26100**. Per Android usa **Android Studio** con il JDK incluso e **Android SDK Platform 37**. I comandi sono nella [sezione di build](#build-from-source). La registrazione di **Voce Camera** richiede PowerShell come amministratore. L'APK si trova in `android/app/build/outputs/apk/debug/app-debug.apk`.

- [Guida a OBS e VB-CABLE](docs/guida-obs.md)
- [Protocollo e abbinamento](docs/protocollo.md)
- [Registro di collaudo RC12](docs/registro-collaudo-rc12.md)

Il progetto è una release candidate. Il registro descrive la build RC12 collaudata. Le prestazioni effettive variano con telefono, sorgenti attive, GPU e rete locale.

## License / Licenza

GPL-3.0-or-later. See [LICENSE](LICENSE), [additional permissions for supported runtimes](LICENSE-EXCEPTIONS.md) and [third-party notices](NOTICE). Il file [LICENSE-EXCEPTIONS.md](LICENSE-EXCEPTIONS.md) contiene i permessi aggiuntivi. Le dipendenze esterne sono elencate in [docs/licenze.md](docs/licenze.md).
