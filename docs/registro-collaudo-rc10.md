# VOCE Studio • Registro di collaudo RC10

Data: **2026-12-27** | Versione: **`1.5.1-rc10`** | Build ID: **`20261227-rc10`** | Protocollo: **`voce-v2`**  
Riferimento preservato intatto: **`build-rc9-20261227-120200`**  
Backup incrementali pre-RC10:
- `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\backup-rc10-20261227-120931` (12 file)
- `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\backup-rc10-color-rot` (4 file)

## 1. Artefatti e hash SHA-256

Cartella finale: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-rc10-20261227-121623`

| Artefatto | Percorso | SHA-256 | Nota |
|---|---|---|---|
| APK Android (`versionCode=9`, `1.5.1-rc10`) | `build-rc10-20261227-121623\Voce.apk` | `E16A6E49CE41F8BD3362D41412BB4C1B2D438FCE43A277D5C7F1D84AE921A8FA` | Installato su `da98804a` (`Success`) |
| Windows Desktop DLL | `build-rc10-20261227-121623\desktop\Voce.Desktop.dll` | `6442935895EE569BE70BBF87B100B495EAC0DCF090F54821C671D269F33FD65D` | `1.5.1-rc10` |
| Windows Video DLL | `build-rc10-20261227-121623\desktop\Voce.Video.dll` | `552F8450D6B3242C6BFA4C17AF97989E0A845A1927F67E2838A8B96F08AD041E` | HLG LUT + fusione + rotazione unsafe |
| Windows Transport DLL | `build-rc10-20261227-121623\desktop\Voce.Transport.dll` | `4ED71EF700987427E22EFDEE50A2233CC204056950958DF88E7C90D66E08719A` | Reorder 32 + QPC + RX `AboveNormal` |
| Windows Color DLL | `build-rc10-20261227-121623\desktop\Voce.Color.dll` | `7FBFDBCE98D4B4C466C69A37B302712AA75B5A1D29939D52786AF6EB871B8C69` | **Identica bit-per-bit a RC9** |
| Windows Hotspot DLL | `build-rc10-20261227-121623\desktop\Voce.Hotspot.dll` | `3F6BF7D7CEE587E52ECF771BDB5C5E7C664DC8420ACB2680BC97CD48637DA2F7` | **Identica bit-per-bit a RC9** |
| TRX suite completa Windows | `build-rc10-20261227-121623\tests\voce.trx` | — | **101/101 passati, 0 falliti, 0 saltati** |

## 2. Correzioni implementate in RC10

### A. Pipeline colore reale sul telefono (`Camera 10-bit → LUT → 8-bit → HEVC Main HW`)
- **`CubeLut3D.kt`**: allineato `BUILT_IN_LOOKS` al catalogo Windows (`neutra`, `pelle`, `ambra`, `notte`, `argento`, `porcellana`, `bosco`, `palco`) e aggiunto generatore deterministico `createBuiltInLook(lookId, size = 33)`.
- **`EglLutRenderer.kt`**: aggiunti `uTexMatrix`, `EGL_RECORDABLE_ANDROID` (`0x3142` con fallback), `EGLExt.eglPresentationTimeANDROID` per preservare i timestamp del sensore Camera2, e `createExternalOesTexture()`.
- **`CameraEglColorBridge.kt`** (nuovo): thread GL dedicato `VoceEglColor` che riceve la `SurfaceTexture` da Camera2 (`DynamicRangeProfiles.HLG10` 10-bit quando supportato), applica HLG BT.2020→Rec.709 + LUT 3D 33³ in `highp float` + dithering Bayer 2×2 e invia i frame alla `Surface` dell'encoder hardware **HEVC Main (8-bit BT.709 SDR)**.
- **`Camera2SessionController.kt`**: aggiunto fallback esplicito `HLG10 → STANDARD 8-bit` su `onConfigureFailed` con callback `onDynamicRangeResolved(Boolean)` così la diagnostica non dichiara mai 10-bit se Camera2 negozia 8-bit.
- **`VoceAudioService.kt`**: agganciato `CameraEglColorBridge` nel percorso Camera HEVC (`preferSdr8Bit = true`), aggiornamento live LUT su `color_config` (`color_cmd_ack` con `applied` e `onPhone`), `session_negotiate` aggiornato a `videoProfile="hevc_main"`, `bitDepth=8`, `colorMatrix="bt709"`, `colorTransfer="sdr"`, `colorGradedOnPhone=true`.
- **Nota onestà**: il benchmark sintetico P010→BGRA8 sul PC (`1,74 ms` / `575,6 fps` su RTX 5080) **non** sostituisce la verifica del formato realmente trasmesso dal telefono. Per questo in Windows `VoceSessionManager` ora espone `DecoderBitstreamSummary` letto direttamente da NVDEC (`bitstream=8b/NV12/...` oppure `10b/P016/...`) e `phoneGrade=ON/OFF` in `VideoDiagnosticsText`.

### B. Rotazione Camera nei 4 orientamenti + `RUOTA 90°` (zero interruzione audio/sessione)
- **`VoceAudioService.kt`**: aggiunto `computeCameraUprightRotation(sensorOrientation, isFrontFacing, deviceOrientationDeg)`. La rotazione iniziale e gli aggiornamenti `OrientationEventListener` ora tengono conto di `CameraCharacteristics.SENSOR_ORIENTATION` e `LENS_FACING` invece di inviare l'angolo grezzo del sensore gravità. Gli aggiornamenti `video_rotation` non toccano mai audio, encoder o sessione DTLS.
- **`VideoFrameTransform.cs`**: riscritto con `unsafe fixed` e bande `Parallel.For(0, bands, ...)` per mantenere rotazione 90°/270° BGRA32 e aspect-fit NV12 pillarbox (nero `Y=16, UV=128`, zero stretching) ben sotto il budget 60 fps.

### C. Fix scatti / dropout video (lato Android e Windows)
- **`HevcHardwareDecoder.cs`**: tabelle LUT float precalcolate con interpolazione lineare per `HlgInverseOetf` (1025) e `Bt709Oetf` (4097) al posto di `MathF.Exp`/`MathF.Pow` per pixel; aggiunta passata singola fusa `ConvertP016HlgToSdrNv12AndBgraInto` e parametro `produceNv12Override`.
- **`VoceSessionManager.cs`**: percorso GPU D3D11 P010 automatico anche per HLG10 a LUT off (zero conversione HLG CPU), `ConvertBgraToNv12Reusable` unsafe a bande, `HevcRtpDepacketizer(maxReorderWindow: 32)`, `VideoIngestionQueue` `maxAgeMs=180` con clock QPC, `RequestIdrRateLimited` a `200 ms`, telemetria `ageDrop`, `idr`, `pub`, `p95` inter-frame e `stall>50ms`.
- **`DtlsSrtpServer.cs`**: `ReceiveLoop` su thread dedicato `Voce-UdpRx` con priorità `AboveNormal`.
- **`MainViewModel.cs`**: preview throttling QPC ad alta risoluzione (`8 ms`, eliminato battimento `TickCount64` 15,6 ms).
- **`DtlsSrtpClient.kt`**: pacing mirato solo ai burst grandi (`<= 24 pkt` invio immediato; `> 24 pkt` spalmato fino a `4,5 ms` ogni 8 pkt), riuso `DatagramPacket` e `controlRxBuf`.
- **`VoceAudioService.kt`**: `videoTxQueue = 10`, backoff overflow IDR `1,2 s`, sleep solo-video `5 ms`, log periodico `VIDEO_STATS`.
- **`HevcMain10SurfaceEncoder.kt`**: `KEY_I_FRAME_INTERVAL = 2`, `KEY_MAX_B_FRAMES = 0`, `KEY_LATENCY = 1` (con `runCatching`).
- **`Camera2SessionController.kt`**: selezione esplicita FPS range da `CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES` e log `CAPTURE_DIAG`.

## 3. Verifiche eseguite ed esiti

| Verifica | Esito |
|---|---|
| Windows `Voce.Tests` (`build-rc10-20261227-121623\tests\voce.trx`) | **101/101 passati**, 0 falliti, 0 saltati (inclusi `Rc10VideoSmoothnessTests`: parità HLG fuso, CPU LUT fuso <25 ms, GPU P010 HLG bypass <10 ms, finestra riordino 32 su 23 pkt ooo, rotazione 4 orientamenti + pillarbox nero <25 ms) |
| Android unit test (`:app`, `:apv`, `:color`, `:camera`) | **BUILD SUCCESSFUL**, tutti passati (inclusi `builtInLooksAlignWithCatalogAndGenerateValid33Luts` e `cameraUprightRotationCoversAllFourOrientationsRearAndFront`) |
| Build COM `Voce.VirtualCamera.Source` (x64 Release) | 0 errori (DLL registrata in `Program Files` non sovrascritta) |
| Smoke Hotspot RC10 Desktop (`PID 2788`) | `CREA HOTSPOT` → **`UDP_48720_BOUND=192.168.137.1:48720` (`5,57 s`, `HOTSPOT ON`)**, `WIN_TETHER_ON=On`, `Voce Camera: attiva`, `ESCI DA VOCE` → **`EXITED_CLEANLY=True`**, **`WIN_TETHER_AFTER_EXIT=Off`**, **`UDP_48720_AFTER_EXIT=0`** |
| Installazione APK RC10 su `da98804a` (`25102PCBEG`) | **`Success`**, `versionCode=9`, `versionName=1.5.1-rc10`, attività in primo piano sbloccata (`isKeyguardShowing=false`) |

## 4. Prove fisiche ancora rimaste (richiedono gesto manuale sul telefono / OBS)

1. **Abbinamento live QR → conferma dialogo di sistema Android `WifiNetworkSpecifier`** → verifica nei log `adb logcat -s VoceAudioService VoceHevcEncoder VoceCamera2 VoceEglColor VoceHotspot VoceDtlsClient` di:
   - `VoceHevcEncoder`: `ACTIVE` / `FORMAT_CHANGED` (`c2.qti.hevc.encoder`, `hw=true`, profilo `HEVC Main (8-bit)`),
   - `VoceEglColor`: `BRIDGE_READY ... inputIsHlg=true` e frame effettivamente renderizzati dal ponte EGL 10-bit→LUT→8-bit,
   - `VoceCamera2`: `SESSION_CONFIGURED hlg10=true`, `FPS_RANGE`, `CAPTURE_DIAG` (`frameDurMs ≈ 16.6 ms`),
   - Windows `VideoDiagnosticsText`: `bitstream=8b/NV12/...`, `phoneGrade=ON`, contatori reali `gap`, `idr`, `ovf`, `ageDrop`, `p95`, `stall>50ms`, `OBS` fps/unici/duplicati su collezione isolata (senza toccare `AV1 Studio.json`).
2. **Rotazione fisica in mano nei 4 orientamenti (0°/90°/180°/270°) + 4 clic `RUOTA 90°`** durante diretta Camera + Audio verificando orientamento sia nella preview principale sia in OBS (`Voce Camera`) senza interruzioni audio né reset di sessione.
3. **Collaudo su USB tethering diretto** (al momento del probe sul telefono era attiva solo `wlan0`, nessuna interfaccia `rndis*`/`ncm*`/`usb*`).
