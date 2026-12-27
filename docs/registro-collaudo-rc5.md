# VOCE Studio — Registro di Collaudo RC5 (`build-20261227-101440`)

Data: **2026-12-27** | Protocollo: `voce-v2` | Repository: `C:\Users\franc\Documents\github\voce` (nessun `.git` alla radice; backup incrementale salvato in `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\backup-rc5\`).

## 1. Artefatti RC5 e SHA-256

| Artefatto | Percorso | SHA-256 |
|---|---|---|
| `Voce.apk` | `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-20261227-101440\Voce.apk` | `AC9259CA7827ED70909A073DB0F833BEE3D86E4EB7D24778733759B4350F83F7` |
| `Voce.Desktop.dll` | `...\build-20261227-101440\desktop\Voce.Desktop.dll` | `0DB8C0AF08C509A0E4A90CC5D236F7DACA2C149159015076A15C32FF3CA62492` |
| `Voce.Video.dll` | `...\build-20261227-101440\desktop\Voce.Video.dll` | `43488332BB35E3BE8D4301F08E16A9DCEB2ABF0D4771E4D62F676F9621B1FB1F` |
| `Voce.Transport.dll` | `...\build-20261227-101440\desktop\Voce.Transport.dll` | `A7B3F4240BE7DC3CF5011DD36F88CE964ED0993B23E02CB5DBF2033802DBD1B4` |
| `Voce.VirtualCamera.Source.comhost.dll` | `...\build-20261227-101440\desktop\Voce.VirtualCamera.Source.comhost.dll` | `F83283893DE49F98DD4B23FEC2F8395B3F25CD29F9F56A3498BA8C04A382E74B` |

*(Backup incrementale dei 10 file modificati: `$work\backup-rc5\`.)*

## 2. Correzioni implementate e verificate

### 2.1 Artefatti HEVC RTP & Preview senza tearing (`video-final.md`)
- **`HevcRtpDepacketizer.cs`**:
  - `_hasExpectedSeq` preservato tra AU (azzerato solo in `Reset()`).
  - Controllo gap su ogni pacchetto prima del ramo timestamp con wrap 16-bit (`delta = (ushort)(seq - _expectedSeq)`), finestra di riordino limitata a 8 pacchetti, deduplica, `_discardUntilIdr` fino a IDR completo dopo gap/corruzione.
  - Validazione rigorosa `NalTypeFu`: `isStart == _fuInProgress`, `origType` costante, rifiuto Single NAL durante FU aperta, limite byte incluso header 2B.
  - Esposti contatori reali: `PacketsReceived`, `SeqGaps`, `DuplicatesDropped`, `OutOfOrderRecovered`, `DiscardedUntilIdr`, `CompleteAccessUnits`, `IncompleteAccessUnitsDropped`.
  - Aggiunto `MarkQueueOverflow()`.
- **`VoceSessionManager.cs`**:
  - Coda `_videoChannel` portata da `64` (`DropOldest`) a **`2048` pacchetti** con `FullMode = BoundedChannelFullMode.DropWrite` (mai drop intra-AU silenzioso).
  - Su overflow chiama `HevcDepacketizer.MarkQueueOverflow()` e `RequestIdrRateLimited()` (max 1 ogni 500 ms).
  - Aggiunti contatori reali `VideoQueueOverflows`, `IdrRequestsSent`, `VideoPublishFps`.
- **`MainViewModel.cs` (`OnPreviewFrameReady`)**:
  - Snapshot esclusivo `_previewCopyBuf` + limite 30 fps (`>= 33 ms`) e gate atomico `_previewPending`: eliminato l'aliasing sul ring buffer del decoder.
- **`HevcHardwareDecoder.cs` & `LibSwScaleConverter.cs`**:
  - Verifica esplicita del codice di ritorno `CUDA_SUCCESS` su entrambe le `cuMemcpy2D_v2` (Y e UV).
  - Integrato wrapper opzionale per `C:\Program Files\obs-studio\bin\64bit\swscale-9.dll` + `avutil-60.dll` con fallback automatico.

### 2.2 Race `wifi_offer` e Audio Opus −96 dBFS
- **`VoceViewModel.kt`**: `startReadyKeepalive()` interroga `pollControlMessages()` ogni **`100 ms`** (heartbeat ogni `1000 ms`) e invia subito `{"type":"wifi_offer_ack","tid":"..."}` alla ricezione di `wifi_offer`.
- **`VoceSessionManager.cs`**: `CreateHotspotAndStartReceiverAsync` invia `wifi_offer` con `tid` e attende `wifi_offer_ack` (`TaskCompletionSource`, timeout `1500 ms`) prima di chiudere il listener USB e aprire quello hotspot.
- **`Opus500KbpsTests.cs`**: aggiunto test end-to-end `OpusDualMono500Kbps_IntoJitterBuffer_PreservesMinus24DbfsToneLevel` (tono `440 Hz @ −24 dBFS` → `OpusAudioEncoder 2ch 500 kbps` → `OpusAudioDecoder` → `AdaptiveJitterBuffer` → `AudioMeterSnapshot.Compute`) **superato**. Il percorso `VoceAudioService.kt` invia dual-mono dichiarato correttamente in `session_negotiate` (`audioChannels: 2`).

### 2.3 Webcam COM `0x80004002 E_NOINTERFACE`
- **Diagnosi live riprodotta** su `C:\Program Files\VOCE Studio\Camera-1.3.1\Voce.VirtualCamera.Source.comhost.dll`:
  - `CoCreateInstance(IUnknown / IMFActivate / IMFAttributes)` → `0x00000000`
  - `MFCreateVirtualCamera` → `0x00000000`
  - **`IMFVirtualCamera.Start` → `0x80004002 (E_NOINTERFACE)`**
- **Fix implementato** in `VoceCameraMediaSource.cs`:
  - Aggiunte `IMFMediaSourceEx`, `IMFGetService`, `IKsControl` su `VoceCameraMediaSource` e `IMFMediaStream2`, `IKsControl` su `VoceCameraMediaStream`.
  - Aggiunti attributi Frame Server (`MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE`, `MF_DEVICESTREAM_STREAM_CATEGORY`, `MF_DEVICESTREAM_STREAM_ID`, `MF_DEVICESTREAM_FRAMESERVER_SHARED`, `MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES`).
  - `Wave3IntegrationTests` ora verifica `QueryInterface` di tutte le interfacce e attributi.
  - Cartella `C:\Program Files\VOCE Studio\Camera-1.3.1` non scrivibile senza elevazione (`CAM_DIR_WRITABLE=False`): creato lo script amministratore **`scripts/update-vcam-com.ps1`** per aggiornare e registrare la nuova `.comhost.dll`.

## 3. Risultati misurati (confronto prima / dopo)

| Verifica | Risultato | Esito |
|---|---|---|
| Test unitari Windows (`Voce.Tests.csproj -c Release`) | **`53/53` passati** (`0` falliti, `2 s`) | `superato` |
| Build COM x64 (`Voce.VirtualCamera.Source.csproj`) | **`0` warning, `0` errori** | `superato` |
| Android offline (`:app:assembleDebug testDebugUnitTest`) | **`BUILD SUCCESSFUL` in `11 s`** | `superato` |
| Installazione APK RC5 su `25102PCBEG` | `Success` (senza cancellare dati) | `superato` |
| Oracle esterno `camera-qa` su `build-20261227-101440` | **`3/3` trial `failures=0` (`7/7` scenari verdi)** | `superato` |
| Benchmark HEVC **1080p** Main 10 NVDEC (`144/144`) — **`libswscale`** (OBS) | `p50=5.39 ms`, `p95=5.86 ms`, `184.38 fps`, `16,259 B/f` | `superato` |
| Benchmark HEVC **4K** Main 10 NVDEC (`144/144`) — **`libswscale`** (OBS) | `p50=20.09 ms`, `p95=20.88 ms`, `49.80 fps`, `53,967 B/f` | `superato` |
| Benchmark precedente HEVC **1080p / 4K** — **`managed-parallel`** | 1080p `p95=4.72 ms (247.51 fps)` / 4K `p95=12.63 ms (82.40 fps)` | `superato` *(più veloce di `libswscale` single-thread)* |
| `audit-rc2/Probe` (`stop`/`resample`) | `MissingMethodException` su `DtlsSrtpServer(string)` preesistente della RC4 (firma aggiornata a `identityFile`) | `non verificato` (richiede ricompilazione di `audit-rc2/Probe.csproj`) |
| `IMFVirtualCamera.Start` dopo patch COM | Richiede esecuzione elevata di `scripts/update-vcam-com.ps1` in `C:\Program Files\VOCE Studio\Camera-1.3.1` | `non verificato` (blocco permessi non elevati) |
| Diretta fisica Hotspot / USB-C 10 min + OBS (`Voce Camera` + `CABLE Output`) | Non eseguita automaticamente senza elevazione COM e operatore OBS | `non verificato` |

## 4. Spesa e chiamate DeepSeek API
- **Nuove chiamate effettuate in questa sessione**: **`0`** (`0 USD`), come richiesto dai vincoli economici.
- **Utilizzo precedente riportato**: 3 revisioni fase 1 + 5 chiamate fase 2 (`114.038` token input, `79.482` token output incluso ragionamento; solo `video-final.md` conclusa con contenuto utilizzabile). Nessun chiave API è stata letta o stampata.
