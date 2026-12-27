# VOCE Studio • Registro di collaudo RC9

Data: **2026-12-27** | Versione: **`1.5.0-rc9`** | Build ID: **`20261227-rc9`** | Protocollo: **`voce-v2`**  
Backup incrementale pre-RC9: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\backup-rc9-20261227-115416`  
Build RC9 isolata (RC6, RC7, RC8 intatte): `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-rc9-20261227-115702`

## 1. Artefatti e hash SHA-256 (stesso snapshot Android + Windows)

| Artefatto | Percorso | SHA-256 |
|---|---|---|
| APK Android (`versionCode=8`, `1.5.0-rc9`) | `build-rc9-20261227-115702\Voce.apk` | `DF75F474BE6269B88FB3B8DE485791283E90A67B626CBF83483D161AD60D9FAB` |
| Windows Desktop DLL | `build-rc9-20261227-115702\desktop\Voce.Desktop.dll` | `84DEF8503391AA6E18BE31D4F745BF74E5E5A0443C0A1EEB9AD408AD6908B31C` |
| Windows Hotspot DLL | `build-rc9-20261227-115702\desktop\Voce.Hotspot.dll` | `3F6BF7D7CEE587E52ECF771BDB5C5E7C664DC8420ACB2680BC97CD48637DA2F7` |
| Windows Video DLL | `build-rc9-20261227-115702\desktop\Voce.Video.dll` | `C448E6A2351832960A7429D131088AA49810D03E4D374BECB89AB14C3C5006A4` |
| Windows Color DLL | `build-rc9-20261227-115702\desktop\Voce.Color.dll` | `7FBFDBCE98D4B4C466C69A37B302712AA75B5A1D29939D52786AF6EB871B8C69` |
| TRX suite completa Windows | `build-rc9-20261227-115702\tests\voce-all.trx` | **96/96 passati** |

Modifiche DeepSeek preservate integralmente: `SessionNegotiation.cs`, `Rc8SessionContractTests.cs`, `GpuColorPipeline.cs` (P010 zero-alloc), `HevcHardwareDecoder.cs` (pool P010 + `LastCopyMs`/`LastConvertMs`), `DtlsSrtpServer.cs` (`CurrentSessionId`).

## 2. Correzioni RC9 implementate

1. **Protezione sostituzione esterna mid-session e errori osservabili (`HotspotOwnershipStore.cs`, `HotspotManager.cs`)**:
   - `Save()` e `Clear()` restituiscono `OwnershipStoreResult(Success, ErrorMessage)` e popolano `LastError` / `LastPersistenceWarning`.
   - `EvaluateOwnership(memoryExpectedSsid, persistedRecord, actualWindowsSsid)` restituisce `OwnedByVoce | ExternalReplaced | ExternalUnowned | Uncertain`.
   - `ReconcileStateAsync()` e `StopIfCreatedByVoceAsync()` rivalidano **sempre** l'SSID reale di Windows anche quando `ownedByMemory` è vero. Se l'SSID è diverso o illeggibile, VOCE preserva l'hotspot attivo senza spegnerlo né sovrascriverlo.
   - Il rollback dopo bind UDP fallito cattura e mostra l'esito reale di `StopIfCreatedByVoceAsync` (segnalando esplicitamente se Windows risulta ancora `On`/`InTransition`).
2. **Allineamento WPA3 Transition e diagnostica Android per fase (`HotspotManager.cs`, `QrPairingPayload.cs/.kt`, `HotspotConnector.kt`, `VoceViewModel.kt`)**:
   - Windows preferisce `Wpa3TransitionMode` (`WPA3T`) quando supportato e rilegge l'`AuthenticationKind` effettivo dopo `StartTetheringAsync`.
   - Android (`HotspotConnector.kt`) traccia le fasi redatte (`PHASE_WIFI_REQ`, `PHASE_WIFI_AVAIL`, `PHASE_DHCP_OK/FAIL`, `PHASE_WIFI_RETRY`, `PHASE_WIFI_UNAVAILABLE`), attende DHCP IPv4 (2,5 s) per distinguere problemi DHCP da DTLS ed effettua 1 retry automatico WPA2 se WPA3-SAE fallisce in `onUnavailable()`.
3. **Fluidità 60 fps, rotazione live 4 orientamenti e `Ruota 90°` (`VideoFrameTransform.cs`, `VoceSessionManager.cs`, `MainViewModel.cs`, `MainWindow.xaml/.cs`)**:
   - Throttle preview desktop ridotto da `33 ms` a **`14 ms`** con `DispatcherPriority.Render` e contatore `PreviewMeasuredFps`.
   - Waveform `MonitorWaveformCanvas` preallocata una sola volta e aggiornata in-place (zero `Children.Clear()`).
   - `VideoFrameTransform.RotateBgra32` e `RotateAndFitNv12ToCanvas` (con pillarbox nero limited `Y=16, UV=128`, zero stretching) + pulsante **`RUOTA 90°`** (`BtnRotateVideo90`) e messaggio di controllo Android `video_rotation` (`OrientationEventListener` con isteresi ±20°, senza interrompere l'audio).
4. **Encoder hardware verificato e colore 10-bit → LUT → 8-bit (`HevcMain10SurfaceEncoder.kt`, `EglLutRenderer.kt`, `VoceAudioService.kt`, `VoceSessionManager.cs`, `VoceMainScreen.kt`)**:
   - Android espone nome `MediaCodec`, `isHardwareAccelerated`, profilo negoziato, profondità sorgente reale (`HLG10` 10-bit vs `SDR` 8-bit) e contatori `CAM / ENC / TX`.
   - `EglLutRenderer.kt` aggiornato a `precision highp float`, `uDomainMin`/`uDomainMax`, conversione `HLG BT.2020 → Rec.709` e dithering ordinato Bayer 2×2.
   - Windows (`VoceSessionManager.cs`) collega direttamente `GpuColorPipeline.ProcessP010ToBgraFrame` per applicare la LUT 65³ una sola volta sui 10 bit P010 (saltando la conversione CPU P010→BGRA e bloccando la doppia LUT se `colorGradedOnPhone=true`).

## 3. Benchmark P010 → GPU LUT 65³ → BGRA8 (1080p)

| Metrica | Baseline precedente (`04-report.md`) | RC9 (`Rc9RotationAndColorTests`) |
|---|---:|---:|
| Tempo medio / p50 per frame | `21,83 ms` | **`1,74 ms`** |
| Throughput | `8,6 fps` | **`575,6 fps`** |
| Allocazioni gestite per frame | `35.160.534 B` (~35 MB) | **`80 B`** |
| GPU | RTX 5080 Laptop GPU | RTX 5080 Laptop GPU |

## 4. Matrice collaudo reale hotspot Windows RC9 (Intel BE200)

| Scenario | Stato / Auth osservati | SSID | Bind UDP `48720` | QR | Esito uscita / finale | Esito |
|---|---|---|---|---|---|---|
| Ciclo 1 | `On` · `Wpa3TransitionMode` · `5 GHz` | `Voce-D7101D` | `True` (`2,2 s`) | `True` | `exited=True`, `Off`, `udp=False` | **superato** |
| Ciclo 2 | `On` · `Wpa3TransitionMode` · `5 GHz` | `Voce-FF938C` | `True` (`5,4 s`) | `True` | `exited=True`, `Off`, `udp=False` | **superato** |
| Ciclo 3 | `On` · `Wpa3TransitionMode` · `5 GHz` | `Voce-657CA2` | `True` (`2,0 s`) | `True` | `exited=True`, `Off`, `udp=False` | **superato** |
| Ciclo 4 | `On` · `Wpa3TransitionMode` · `5 GHz` | `Voce-B3178C` | `True` (`5,0 s`) | `True` | `exited=True`, `Off`, `udp=False` | **superato** |
| Ciclo 5 | `On` · `Wpa3TransitionMode` · `5 GHz` | `Voce-53684D` | `True` (`5,3 s`) | `True` | `exited=True`, `Off`, `udp=False` | **superato** |
| **Sostituzione esterna mid-session** | VOCE `On` → stop Windows → esterno `On` | `External-Replace-AP` | `True` poi preservato | — | `exited=True`, **`winState=On`**, `ssid=External-Replace-AP` intact; cleanup `Off` | **superato** |
| **Uscita durante l'avvio** (`+500 ms`) | transitorio | — | non necessario | — | `exited=True`, `Off`, `udp=False` | **superato** |
| **Crash recovery** (`Stop-Process -Force`) | `On` → kill → riapri | `Voce-0F4915` | `True` (`1,6 s`) | `True` | `exited=True`, `Off`, `udp=False` | **superato** |

## 5. Test unitari

- **Windows `Voce.Tests`**: **96/96 passati**, 0 falliti, 0 saltati (`voce-all.trx`).
- **Android (`:app`, `:apv`, `:color`, ecc.)**: **37/37 passati**, 0 falliti, 0 errori.
- **COM `Voce.VirtualCamera.Source` (x64 Release)**: 0 warning, 0 errori.

## 6. Verifiche bloccate / da completare col telefono collegato

- **Installazione APK RC9 (`versionCode=8`) sul telefono e diretta live OBS**: al controllo `adb devices -l` di fine ciclo il telefono non risultava collegato via USB (`List of devices attached` vuoto). Appena ricollegato: installare `build-rc9-20261227-115702\Voce.apk` ed eseguire in sequenza:
  1. Prova `QR → WPA3T (eventuale retry WPA2) → DHCP → DTLS` leggendo le righe `PHASE_*` in `logcat -s VoceHotspot`.
  2. Diretta **Schermo 1080p60 10 Mbit/s** (con `Test 60 fps`) e **Camera 1080p60 16 Mbit/s** (10 min in movimento, verifica frame unici in OBS, encoder HW `isHardwareAccelerated=true`, rotazione fisica 4 orientamenti + `RUOTA 90°`, A/V sync microfono).
- **Project Workbench MCP**: non esposto in questa sessione Antigravity; il coordinamento con DeepSeek prosegue tramite `STATO-GEMINI.md` / `STATO-DEEPSEEK.md`.

## 7. Integrazione finale DeepSeek (build `build-rc9-20261227-120200`)

### 7.1 Artefatti e hash verificati
| Artefatto | SHA-256 |
|---|---|
| `build-rc9-20261227-120200\Voce.apk` (`versionCode=8`, `1.5.0-rc9`) | `DF75F474BE6269B88FB3B8DE485791283E90A67B626CBF83483D161AD60D9FAB` |
| `build-rc9-20261227-120200\desktop\Voce.Desktop.dll` (`ProductVersion 1.5.0-rc9`, `FileVersion 1.5.0.0`) | `09AE7CA7C6A68E1E42814278B117A19B78154A07A744789CBD9F82446F5EA463` |
| `...\desktop\Voce.Hotspot.dll` | `3F6BF7D7CEE587E52ECF771BDB5C5E7C664DC8420ACB2680BC97CD48637DA2F7` |
| `...\desktop\Voce.Transport.dll` | `E3F5D6F6F7337C7FBEF2C5FC7900D06FDE6A700ECA80B6C8F74A473733F3E9A0` |
| `...\desktop\Voce.Video.dll` | `C448E6A2351832960A7429D131088AA49810D03E4D374BECB89AB14C3C5006A4` |
| `...\desktop\Voce.Color.dll` | `7FBFDBCE98D4B4C466C69A37B302712AA75B5A1D29939D52786AF6EB871B8C69` |
| `...\desktop\Voce.VirtualCamera.Source.dll` | `2CB8EE5D57F70621D67DFCFD1747BCBD0E2CB94FAC89B62D3CC35A64CB0070D6` (COM invariata) |

- `dotnet test windows/Voce.Tests/Voce.Tests.csproj -c Release --no-restore` (output standard nel repo): **96/96 passati** (`build-rc9-20261227-120200\tests\voce.trx`).
- Gradle offline `:app:assembleDebug testDebugUnitTest :apv:testDebugUnitTest :color:testDebugUnitTest`: **BUILD SUCCESSFUL**, **37/37 test JUnit** (0 fail/error/skip).
- Build `Voce.VirtualCamera.Source` x64 Release: 0 warning/0 errori.
- Smoke UIA build finale: 9/9 schede aperte; hotspot da `GlobalHotspotButton` su scheda Schermo: `auth=WPA3T->WPA3T`, `ipDetect=75ms`, `bindReady=76ms` (1 tentativo), `UDP 192.168.137.1:48720` in ascolto, uscita pulita `ESCI DA VOCE` ? Windows hotspot `Off`.

### 7.2 Modifiche DeepSeek integrate in RC9 finale
- Contratto condiviso `Voce.Transport/SessionNegotiation.cs` + `DtlsSrtpServer.CurrentSessionId/Ssrc`: validazione `session_negotiate` camera legacy / schermo (campi obbligatori profilo, bit depth, dimensioni, rotazione, fps, range/matrice/transfer, preset, audio source, timestamp domain), `session_ack` di rifiuto con `errorCode`, transizioni `ScreenConsentState` (`live` telefono ? `preparing`; `live` PC solo al primo frame HEVC pubblicato), generazione anti-frame-stale + feed neutro.
- `VoceSessionManager`: validatore e ACK di rifiuto; `wifi_offer_ack`/`reject`/`migrate_failed` correlati a **tid + sid entrambi non vuoti** con `_activeUsbSessionId`/`CurrentSessionId`; `RequestScreenStart/Stop` con requestId/preferredFormat; grading LUT direttamente da P010 10 bit con fallback BGRA e diagnostica SRTP (`auth/tx/mal/unauth`), reorder timeout e discard.
- Android: i 3 `session_negotiate` includono `videoProfile`, `bitDepth`, `preset`, `audioSource`, `timestampDomain`, `colorGradedOnPhone`, `cameraSourceBitDepth`; `wifi_offer_reject`/`wifi_migrate_failed` includono `sid`; verifica `offerSid == previous.sessionId`.
- Versione Desktop allineata a `1.5.0-rc9` (`Voce.Desktop.csproj` 1.5.0.0/1.5.0-rc9) insieme ad Android `versionCode=8`.
- Test `Rc8SessionContractTests` 12/12 inclusi nella suite 96/96; docs `protocollo.md` e `contratto-sessione.md` aggiornati con sezioni RC8/RC9.

### 7.3 Prova fisica live osservata (build RC8 Desktop + APK DeepSeek v7, telefono `Da98804a`/`25102PCBEG`)
- Hotspot 5 GHz `Voce-DB5984` attivo; telefono associato a 5805 MHz, `802.11ax Wi-Fi 6`, link 1200 Mbps, RSSI -43 dBm (`cmd wifi status`).
- QR acquisito dalla fotocamera del telefono; sessione DTLS avviata; telefono in `IN DIRETTA` `HEVC Main 10 ? 59 fps` (encoder MediaCodec ~60 fps); Desktop `IN DIRETTA` `SRC: Camera`.
- Desktop: `RX 28512 pkt`, ~`12.8 Mbps`, `overflow 0`, `dup 0`, `ooo 0`, **`gap 129`**, `IDR 39` richiesti (rate-limit 500 ms), `DEC 254`, `PUB 254` (~4-10 fps). Il telefono ha registrato `request_idr` ogni ~500 ms; dopo ~20 s la sessione si ? chiusa per un tap STOP accidentale/azione utente (`MIUIInput ACTION_DOWN/UP` a 11:49:01.8). Il test dimostra il percorso reale QR?hotspot?DTLS?SRTP?HEVC?NVDEC ma **non** soddisfa ancora i 60 fps stabili: i gap/IDR frequenti vanno diagnosticati con i contatori SRTP esposti (`diagnostica estesa`) e risolti prima di accettare 1080p60.
- Benchmark `scrcpy 5.1` (WinGet, non in PATH) via USB: `--video-codec=h265 --max-size=1920 --max-fps=60 --no-audio --no-control --print-fps`, ~18 s: texture `896x1920` D3D11VA, 0-10 fps su schermo statico; log `rc7\evidence\scrcpy-benchmark.log`. Non prova il trasporto VOCE.
- Evidenze: `rc7\evidence\` (screenshot QR, log scrcpy, dump UI); rimossi URI/token temporanei.

### 7.4 Blocchi residui e azione minima
- **Telefono scollegato via USB** (`adb devices -l` vuoto) e schermo bloccato con PIN: per completare diretta Schermo 1080p60 / OBS / soak 10 min / rotazione / revoca consenso serve ricollegare il cavo dati e sbloccare il telefono (PIN), lasciando l'app VOCE in primo piano; `stay_on_while_plugged_in=7` ? gi? impostato via ADB. APK RC9 `versionCode=8` va installato con `adb -s da98804a install -r build-rc9-20261227-120200\Voce.apk`.
- OBS reale su collezione isolata non rieseguito in questa sessione (evidenze sintetiche RC6/RC9 restano valide e distinte dalle prove reali).
- 4K60 e catena EGL LUT pre-encoder Android restano non verificati su hardware; limiti documentati nel report `rc7/coord/04b-report.md`.

### 7.5 Tentativo live RC9 finale (dopo reinstallazione APK `versionCode=8`)
- Telefono ricollegato e sbloccato alle 12:04; installato `build-rc9-20261227-120200\Voce.apk` (`versionCode=8`, `1.5.0-rc9`).
- Build finale avviata da `desktop\Voce.Desktop.exe`: hotspot `Voce-8E59F6` 5 GHz `auth=WPA3T->WPA3T`, `ipDetect=86ms`, `bindReady=87ms` (1 tentativo), UDP `192.168.137.1:48720` in ascolto, drawer QR aperto e finestra in primo piano.
- Dopo l'apertura dello scanner QR, Android ha mostrato `com.android.settings/.wifi.NetworkRequestDialogActivity` con testo `Searching for device?` (richiesta `WifiNetworkSpecifier` partita). Poco dopo il dispositivo USB ? scomparso (`adb devices` vuoto, nessun device PnP Android): il dialogo non ? stato confermato e la prova live RC9 non ? proseguita. Desktop chiuso con `ESCI DA VOCE`; hotspot verificato `Off`.
- Azione minima per riprendere: ricollegare stabilmente il cavo dati, sbloccare il telefono, lasciare lo schermo acceso e confermare il dialogo di sistema della rete hotspot; poi completare Schermo 1080p60/OBS/soak come da ?7.4.
