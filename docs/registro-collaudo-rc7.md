# VOCE Studio • Registro di collaudo RC7

Data: **2026-12-27** | Versione: **`1.4.0-rc7`** | Build ID: **`20261227-rc7`** | Protocollo: **`voce-v2`**  
Backup incrementale sorgenti: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\backup-rc7-20261227-112837`  
Cartella build RC7 (separata da RC6): `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-rc7-20261227-113106`

## 1. Artefatti e hash SHA-256

| Artefatto | Percorso | SHA-256 |
|---|---|---|
| APK Android (`versionCode=6`, `1.4.0-rc7`) | `build-rc7-20261227-113106\Voce.apk` | `1161A07A1FD1E9B1A47ACC8162C38BED48837594F98FCA3C8D152EE31D6F0433` |
| Windows Desktop DLL | `build-rc7-20261227-113106\desktop\Voce.Desktop.dll` | `F965812E07D918676B0D78ED0978523CA0A19831874B8C2D2EEB74D5A72396DA` |
| Windows Hotspot DLL | `build-rc7-20261227-113106\desktop\Voce.Hotspot.dll` | `0F0029BDCEC2B052491C1F4D39106F0FD257CC532200C15D2DDF906E0369F264` |
| COM `Voce Camera` (RC6 invariata) | `C:\Program Files\VOCE Studio\Camera-1.3.1\Voce.VirtualCamera.Source.dll` | `2CB8EE5D57F70621D67DFCFD1747BCBD0E2CB94FAC89B62D3CC35A64CB0070D6` |
| Collezione OBS personale (`AV1 Studio.json`) | `%APPDATA%\obs-studio\basic\scenes\AV1 Studio.json` | `CACD396786FC97BF152B12B0AF1CE85398F877A0581FDAB122742E149BF20652` |

## 2. Modifiche implementate in RC7

1. **Hotspot primo clic e bind UDP affidabile (`Voce.Hotspot`, `VoceSessionManager`)**:
   - `HotspotManager.TryProbeUdpBindable` verifica l'effettiva bindabilità UDP sull'IPv4 dell'interfaccia virtuale prima di confermare l'hotspot (previene `WSAEADDRNOTAVAIL` in stato DAD/tentative).
   - `SocketBindRetryHelper.ExecuteWithBindRetryAsync` ritenta SOLO su errori transitori (`AddressNotAvailable`, `NetworkDown`, `NetworkUnreachable`) e fallisce subito su `AddressAlreadyInUse`/`AccessDenied`.
   - `HotspotBindDiagnostics` raccoglie metriche redatte (`IpDetectMs`, `BindReadyMs`, `BindProbeAttempts`, `LastSocketError`, `TotalMs`) senza credenziali.
   - `wifi_offer_ack` ora richiede corrispondenza esatta di `tid` **e** `sid` (quando `_pendingWifiOfferSessionId` è valorizzato).
2. **Guscio globale WPF e nuova scheda `SCHERMO` (`MainWindow.xaml`, `MainViewModel.cs`, `MainWindow.xaml.cs`)**:
   - Pulsanti globali **`CREA HOTSPOT`** (`GlobalHotspotButton`), **`QR`** (`GlobalQrButton`), pillola **`SRC:`** sempre visibili nella barra superiore su tutte le 9 schede.
   - Eliminato il salto forzato a `Collega` al clic su Hotspot; aggiunto pannello overlay globale `HOTSPOT & QR` (`GlobalQrDrawer`) accessibile da qualsiasi scheda.
   - Nuova scheda **`SCHERMO`** con preview, preset SDR (`1080p60 · 10 Mbps`, `720p60 · 6 Mbps`, `1080p30 · 8 Mbps`), stato consenso `MediaProjection`, `AVVIA SCHERMO` / `ARRESTA SCHERMO`, indicazione sorgente OBS.
3. **Preset HEVC compressi e guardia colore SDR**:
   - Camera default aggiornati da 80/70/150 Mbps a **16 Mbps** (`Studio HEVC 60`), **24 Mbps** (`UHD HEVC 30`), **35 Mbps** (`UHD HEVC 60`).
   - Aggiunti `ScreenPresets` (`1080p60 · 10 Mbps`, `720p60 · 6 Mbps`, `1080p30 · 8 Mbps`, `screen_native`) e `computeAlignedScreenSize` (aspect-ratio preservato, allineamento 16×16).
   - Backoff congestione adattivo con isteresi in `VoceAudioService.kt` (`MediaCodec.PARAMETER_KEY_VIDEO_BITRATE`, pavimento 4 Mbps).
   - `VoceSessionManager.HasActiveColorGrade` bypassa sempre la LUT Camera/Log quando `ActiveVideoSource == "SCREEN"`.
4. **Condivisione schermo intero Android (`MediaProjection`)**:
   - Dichiarato `FOREGROUND_SERVICE_MEDIA_PROJECTION` e aggiunto `mediaProjection` a `VoceAudioService`.
   - Nuovo `ScreenCaptureController.kt` con ordine rigoroso `startForeground` → `registerCallback` → `createVirtualDisplay`.
   - Selettore esclusivo **`CAMERA` / `SCHERMO`**, consenso di sistema in `MainActivity.kt` (anche su `screen_start_req` remoto), `screen_stop_req`, `screen_consent_state`, e **pattern locale `Test 60 fps`** con contatore incrementato ad ogni frame `withFrameNanos`.

## 3. Matrice di verifica RC7

| Verifica | Esito | Evidenza osservata |
|---|---|---|
| Build COM `Voce.VirtualCamera.Source` (x64 Release) | **superato** | 0 warning, 0 errori (`0,51 s`) |
| Suite test Windows `Voce.Tests` (Release) | **superato** | **72/72** passati (67 RC6 + 5 nuovi RC7), 0 falliti, 0 saltati (`voce.trx`) |
| Build + test Android (`:app:assembleDebug :apv:testDebugUnitTest testDebugUnitTest`) | **superato** | **37/37** unit test JUnit passati (0 fail, 0 err, 0 skip); APK compilato |
| Installazione APK RC7 su `25102PCBEG` (API 37) | **superato** | `versionCode=6`, `versionName=1.4.0-rc7`, launch `com.voce.mic/.MainActivity` |
| UIA Desktop RC7 (9 schede) | **superato** | `9/9` aperte (`Nav_Onboarding`..`Nav_Impostazioni` incl. `Nav_Schermo`) |
| Hotspot primo clic a freddo dalla scheda `Schermo` | **superato** | `STILL_ON_SCHERMO=True`, `UDP_48720_BOUND=True` (`192.168.137.1:48720`), zero salti pagina |
| Pannello globale `HOTSPOT & QR` + guardia hotspot preesistente | **superato** | `DRAWER_HEADER_FOUND=True`, `STILL_ON_SCHERMO=True`, rifiuta di sostituire hotspot già attivo |
| UI Android `VIDEO` → `SCHERMO` + preset + `Test 60 fps` | **superato** | `HAS_1080P60=True`, `HAS_720P60=True`, `HAS_SDR=True`, `HAS_TEST60=True`, `CRASH_LINES=0` |
| Cicli 5 avvii a freddo + 5 riavvii BE200 | **non eseguito** | Solo 1 ciclo a freddo completo + 1 test guardia hotspot residuo eseguiti (rimane a DeepSeek) |
| Diretta telefono → hotspot → OBS (post-SRTP hardware + `MediaProjection`) | **non eseguito** | Richiede conferma umana sul telefono per `WifiNetworkSpecifier` e dialogo `MediaProjection` |
| Confronto comparativo `scrcpy` | **non eseguito** | `scrcpy` non installato (`SCRCPY=NOT_FOUND` in `PATH`) |
| Profilazione per stadio HEVC/NVDEC/FrameServer e catena 10-bit Log→LUT | **non eseguito** | Rinviata a DeepSeek in `STATO-GEMINI.md` |

## 4. Limiti residui noti

- Nel secondo test UIA, uccidendo `Voce.Desktop.exe` con `Stop-Process -Force` senza chiudere prima tramite `ARRESTA HOTSPOT`/`ESCI DA VOCE`, l'hotspot di sistema resta acceso e la nuova istanza correttamente non lo sovrascrive.
- Il percorso live end-to-end (Camera e Schermo su hotspot verso OBS) richiede interazione manuale sullo schermo del telefono per approvare i dialoghi Android (`WifiNetworkSpecifier` e `MediaProjection`).
- `adb` segnala ancora un mismatch tra server v40 (altro tool/Android Studio) e client v41 al primo comando dopo pausa; si risolve automaticamente al riavvio del daemon.
