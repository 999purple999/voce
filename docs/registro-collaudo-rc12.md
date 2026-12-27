# Registro di collaudo — VOCE Studio RC12 (`1.6.0-rc12`, `versionCode=11`)

Data: **2026-12-27**  
Build ID: `20261227-rc12`  
Cartella staging: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-rc12-20261227-132346`  
Backup incrementale pre-RC12: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\backup-rc12-20261227-131611`

## Artefatti e SHA-256
- **Windows Desktop (`Voce.Desktop.dll`)**: `75EE7E92A3F02AF08F2FBBE1CCAC3A4EA3F6B85A84FB62ECFEA8BF8D75979B82`
  - Distribuito in percorso canonico: `C:\Users\franc\AppData\Local\VOCE Studio\current\Voce.Desktop.exe`
- **Android APK (`Voce.apk`, `versionCode=11`, `1.6.0-rc12`)**: `A2EBFD76FB7A1D6F0DE30F146F8CA83AF85C389F8EBFDCC6C8D9B629FB97D1AB`

## Lavoro preservato (RC9 / RC10 / RC11 + NACK DeepSeek)
- Recupero pacchetti video **NACK** di DeepSeek preservato integralmente: `Rc11NackRecoveryTests`, `HevcRtpDepacketizer` (finestra 1024, timeout 300 ms), `SrtpAesGcmCipher` (finestra replay 2048 bit sui canali video), `VideoRetransmissionBuffer` (ora isolato per **Camera** e **Schermo**!), `QrScannerScreen.kt` (patch 12:43).
- Auto-connessione senza QR RC11 (`HotspotProfileStore`, `auth_trusted`, beacon UDP `48722`, regole firewall permanenti `VOCE-Studio-UDP-Local-In` e `VOCE-Studio-Current-Exe-In`).
- Grading colore 10-bit→LUT→8-bit su telefono (`CameraEglColorBridge`) e rotazione 4 orientamenti RC10.
- `AV1 Studio.json` e DLL COM registrata `Voce.VirtualCamera.Source.dll` intatti.

## Novità integrate in RC12 (4 fronti)

### 1. Pipeline Video Multi-Stream parallela (Camera + Schermo + Audio) e HW end-to-end
- **Android `:transport`**:
  - `HevcRtpPacketizerSession` isolata per stream (`HevcRtpPacketizer` mantenuto retrocompatibile).
  - `DtlsSrtpClient`: 3 contesti SRTP/RTP indipendenti (`ssrc` audio, `cameraSsrc` Camera, `screenSsrc` Schermo) con `VideoRetransmissionBuffer` separati, `DatagramPacket` riusati e pacing fuori da `udpSendLock` (riduce contesa Audio/Video).
  - Gestione NACK stream-aware (`"stream": "camera"|"screen"`).
- **Android `VoceAudioService`**:
  - Sostituita l'esclusività `CAMERA XOR SCREEN` con 3 tracce parallele indipendenti nello stesso Foreground Service (`MICROPHONE | CAMERA | MEDIA_PROJECTION`), ognuna attivabile/disattivabile a caldo (`setAudioTrackEnabled`, `setCameraTrackEnabled`, `startScreenTrackLive`, `stopScreenTrackLive`).
  - Seconda istanza hardware `HevcMain10SurfaceEncoder` dedicata allo Schermo.
  - Thread `Voce-ControlRx` dedicato (poll 2 ms) per NACK e riconfigurazione live.
- **Windows `Voce.Transport` & `Voce.Desktop`**:
  - `DtlsSrtpServer`: 3 cipher SRTP indipendenti (`audio` 128-bit, `camera` 2048-bit, `screen` 2048-bit), `screenSsrc` negoziato in `ready`, evento dedicato `ScreenVideoPacketReceived`.
  - `VoceSessionManager`: worker NVDEC paralleli per Camera (`_hevcDecoder`) e Schermo (`_screenHevcDecoder`), `maxAgeMs: 350` sulle code video, gestione non distruttiva di `session_negotiate` per `streamRole`.
  - Compositing Picture-in-Picture NV12 zero-alloc (`VideoFrameTransform.CompositePipNv12`) con switcher uscita OBS (`Auto | Camera | Screen | ScreenPipCamera`).

### 2. Astrazione Dispositivi PC, Connessione Persistente & Storico
- Modello `DiscoveredPcDevice` (`CONNECTED`, `ONLINE`, `USB_READY`, `SAVED`) su Android: i PC abbinati e raggiungibili vengono mostrati come dispositivi (non reti Wi-Fi/SSID raw), con selezione a un tocco.
- Auto-riconnessione persistente con backoff (`1.5s, 3s, 5s, 8s, 10s`) in caso di caduta involontaria della rete (`autoReconnectOnDrop`).

### 3. Dashboard unificata stile OBS Studio, Controlli Hardware-Aligned & Schermo Live
- **Android (`VoceMainScreen.kt`)**: eliminata la separazione rigida `AUDIO | VIDEO | A/V`. Nuova tab **STUDIO** unica con preview live (Camera + badge Schermo live), dock **SORGENTI** (3 toggle indipendenti `CAMERA`, `SCHERMO`, `AUDIO`), **MIXER AUDIO** e azione primaria contestuale.
- **Windows (`MainWindow.xaml` + `MainViewModel.cs`)**: dashboard **STUDIO** unificata come pagina predefinita con preview singola o doppia affiancata (`FOTOCAMERA` + `SCHERMO LIVE`), barra uscita OBS e 3 dock (`SORGENTI`, `MIXER AUDIO`, `CONTROLLI REAL-TIME` con tab `Video (Camera)`, `Schermo (Live)`, `Colore / LUT`).
- **Capacità reali hardware**: `VideoCapabilityFilter.kt` e `PhoneLensCapability.cs` + handshake `device_capabilities` filtrano dinamicamente risoluzioni, FPS massimi (`4K` max 30 fps su posteriori `25102PCBEG`, frontale `1` max 1080p30 senza 4K/OIS, ultrawide `3` senza OIS).
- **Schermo configurabile live**: comando `screen_config` per modificare live bitrate (`4–20 Mbps`, 0 frame persi), risoluzione (`720p`, `1080p`, `Nativo`), FPS (`30`, `60`) e orientamento senza fermare la sessione.

### 4. Sezione Opzioni Mobile completa e Persistenza Preferenze
- Tab **OPZIONI** Android popolato in 4 sezioni ordinate: `1 · VIDEO (FOTOCAMERA)`, `2 · SCHERMO (LIVE)`, `3 · AUDIO & IA`, `4 · DISPOSITIVI & CONNESSIONE`.
- Persistenza automatica locale su entrambi i client: `VocePreferencesStore.kt` (`SharedPreferences`) su Android e `DesktopSettingsStore.cs` (`%LOCALAPPDATA%\Voce\settings.json`, scrittura atomica + fallback su corruzione) su Windows.

## Esiti test automatici
- **Windows (`dotnet test -c Release`)**: **115/115 superati** (inclusi `Rc11NackRecoveryTests` e nuovi `Rc12MultiStreamAndSettingsTests`: 5/5). Nota: `Rc10VideoSmoothnessTests.Hlg10_Fused1080p_CpuAndGpuBypass_AreFast` ha registrato 73 ms durante build Gradle concorrente e **5/5 pass (401 ms)** eseguito senza contesa CPU.
- **Android (`:transport`, `:camera`, `:apv`, `:color`, `:app:testDebugUnitTest`, `:app:assembleDebug --offline`)**: **`BUILD SUCCESSFUL`** (inclusi nuovi `Rc12CapabilitiesAndPrefsTest` e `MultiStreamRtpTest`).
