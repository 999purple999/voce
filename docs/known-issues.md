# VOCE Studio — Stato RC3 e Problemi Residui (`1.3.0-rc3`)

Data: **2026-12-27** | Build ID: `20261227-rc3` | Protocollo: `voce-v2`.

## Risolti e verificati in `1.3.0-rc3`
- **`camera-qa` (`VoceCameraMediaSource` / `SharedCameraFrameBus`)**: da 4 fallimenti su 7 (RC2) a **`0` fallimenti su tutti e 3 i trial (`7/7` passati)**. Implementati:
  - `PublishedQpcTicks` e soglia producer fermo (`500 ms` -> offline neutro).
  - Downscale NV12 `3840×2160 → 1920×1080` con filtro box 2×2 (e negoziazione media type UHD `3840×2160 @ 30`).
  - Avanzamento PTS monotono su frame duplicati (`DuplicateFramesCount`) e riancoraggio su nuova `Epoch` / clock sorgente con `MFSampleExtension_Discontinuity`.
  - Propagazione `MFSampleExtension_Token`, mutex `10 ms` (invece di `200 ms`), `TryReadFrameDetailed` con `BufferTooSmall`.
  - Separazione `_frameBusGeneration` vs `_controlEpoch` e singolo grading coerente tra preview e `FrameBus` su HEVC.
- **Ottimizzazione zero-alloc `HevcHardwareDecoder` (RTX 5080 NVDEC)**: ring buffer 3-slot riusabile NV12/BGRA + `ConvertNv12ToBgra32Into` parallelo + toggle `ProduceBgraPreview`.
  - **1080p Main 10 (`144/144`)**: `p50=3.89 ms`, **`p95=4.72 ms`** (`247.51 fps`), **`18,721 B/frame`** (era `9.05 ms` / `11.42 MB/frame` -> **610× meno allocazioni**).
  - **4K Main 10 (`144/144`)**: `p50=12.20 ms`, **`p95=12.63 ms`** (`82.40 fps`), **`56,449 B/frame`** (era `33.44 ms` / `45.67 MB/frame` -> **809× meno allocazioni**, ora sopra i 60 fps).
- **Android UI, dominio USB-C e accessibilità (`versionCode=4`)**:
  - In modalità esclusiva `USB-C`, la card QR Wi-Fi è nascosta, `openScanner()` rifiuta il pairing Wi-Fi e appare **`PASSA A WI-FI`**.
  - Deduplica `searchUsbNow()` con contatore `#seq` e timestamp `HH:mm:ss`.
  - Tab **`OPZIONI`** resa direttamente operativa (backend IA, modello FP16/INT8/FP32, gain, WifiLock, WakeLock); **`DISPOSITIVI`** vuoto ora presenta azioni dirette.
  - `ModalBottomSheet` configurato con `skipPartiallyExpanded = true` e `navigationBarsPadding()`.
  - Semantiche `selectableGroup()`, `Role.RadioButton` / `Role.Tab`, stato `checked=true` / `selected=true` confermati da dump UIAutomator su `25102PCBEG` (`under 48dp = 0`). *(Nota tecnica: Jetpack Compose imposta intenzionalmente `clickable=false` sul controllo già selezionato, motivo per cui lo script esterno `verify-accessibility.py` conta solo i 2 nodi non selezionati per gruppo).*
- **Windows WPF & Identità durevole**:
  - `ControlTemplate` completo scuro ad alto contrasto per tutte le `ComboBox` (`Themes/VoceRosso8Bit.xaml`).
  - Rail sinistra compressa con icona centrata e label nascosta, layout compatto adattivo `Monitor` (`920×620 DIP`), guida overlay nascosta offline, `AutomationId` univoci per diagnostica, conferma esplicita prima di `Dimentica`.
  - `PcDurableIdentity` (DPAPI `%LOCALAPPDATA%\Voce\pc_identity.bin`), `TransportMigrationCoordinator` (isteresi 10 s + guardia identità peer), fix reset backoff `UsbNetworkDiscoveryService` (solo su evento reale) e nonce stabile per peer.
  - Persistenza `PeerStore.Upsert` spostata dopo il completamento DTLS autenticato su entrambi i lati.
- **Contratto comandi**: `Camera2SessionController.applyState(): Boolean`, gestione `preset`, `aspect`, `fullSensor`, `oversampling`, `resetFov`, `noiseMode` e merge parziale `color_config` con ACK onesti (`applied=false` + `RESTART_REQUIRED` quando serve riavvio stream).

## Verifiche residue che richiedono presenza fisica / elevazione UAC
1. **Registrazione COM `Voce Camera` & OBS**: clic su **`Installa / Ripara`** in `VOCE Studio → Impostazioni` (accettando prompt UAC per `icacls` + `regsvr32`) e verifica apertura `Voce Camera` in OBS Studio.
2. **Sessione live end-to-end USB-C / Wi-Fi QR → OBS**: test fisico con Tethering USB attivo o scansione QR, cambio percorso Wi-Fi ↔ USB-C in diretta, 100 impulsi correlati e prove lunghe da 30/60 min.
3. **EGL LUT pre-encoder Android live**: modulo `:color` pronto e testato; l'inserimento della surface EGL tra `Camera2` e `MediaCodec` richiede la sessione di test live video su `25102PCBEG`.
4. **Firma MSIX**: `windows/dist/Voce.Desktop.msix` (`1.3.0.0`, 59 file) è aggiornato ma non firmato.
