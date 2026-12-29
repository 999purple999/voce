# Architettura, protocollo e sessione — VOCE Studio A/V

Aggiornato alla candidate **1.6.1-rc13** (protocollo `voce-v2`). Documento unico per architettura, trasporto, contratto di sessione e modello IA. Le decisioni di migrazione piattaforma sono in [adr/0001-desktop-ui-avalonia.md](adr/0001-desktop-ui-avalonia.md) e [linux-pipewire.md](linux-pipewire.md).

## 1. Vista d'insieme

```mermaid
flowchart LR
  subgraph Phone["Android (Kotlin, API 37, arm64-v8a)"]
    CAM[Camera2 / MediaProjection] --> ENC[Encoder HEVC / APV]
    MIC[AudioRecord] --> DSP[RNNoise Kotlin + LiteRT CPU/NPU]
    DSP --> OPUS[Opus 48 kHz 10 ms]
    ENC --> RTP[SRTP / RTP]
    OPUS --> RTP
    UI[Material 3 UI] --- CAM
    UI --- DSP
  end
  subgraph Link["Locale"]
    WIFI[Hotspot Wi-Fi 5 GHz / LAN]
    USB[Tethering USB-C + discovery UDP 48721]
  end
  subgraph PC["Windows Desktop (C#/.NET 10 WPF)"]
    SRV[DTLS 1.2 SRTP server] --> DEC[HEVC NVDEC / APV OpenAPV]
    SRV --> AOUT[Opus decode → WASAPI CABLE Input]
    DEC --> COLOR[Voce.Color D3D11 FP16 + LUT 3D]
    COLOR --> SYNC[Voce.Sync]
    AOUT --> SYNC
    SYNC --> BUS[SharedCameraFrameBus / Voce Camera MF]
  end
  RTP --> WIFI --> SRV
  RTP --> USB --> SRV
  BUS --> OBS[OBS Studio: Voce Camera + CABLE Output]
  AOUT --> OBS
```

- **Android** (`android/`): moduli Gradle `:app`, `:camera`, `:apv`, `:audio`, `:clock`, `:color`, `:design`, `:diagnostics`, `:inference`, `:transport`. La UI è Compose **Material 3** con colore dinamico Material You e palette di fallback verificata WCAG AA; nessun font/forma pixel personalizzata.
- **Windows** (`windows/`): `Voce.Desktop` (WPF, ViewModel + `VoceSessionManager`), `Voce.Audio` (WASAPI), `Voce.Hotspot` (WinRT/netsh), `Voce.Transport` (DTLS-SRTP, DTLS, RTP), `Voce.Video` (NVDEC/OpenAPV), `Voce.Color` (D3D11 + LUT), `Voce.Sync`, `Voce.VirtualCamera`, `Voce.VirtualCamera.Source`, `Voce.Tray`, `Voce.Tests`.
- **Nativo**: OpenAPV `v1.1.4.0` (`c1d5c27`) e Opus `v1.5.2` (`ddbe483`) sono sottomoduli fissati compilati da `scripts/build_native.ps1` in `artifacts/native/win-x64/<Configuration>`; nessuna DLL precompilata è versionata.
- **Modelli**: `ml/` contiene script di export, manifest con hash verificati e un solo bootstrap runtime dei tre `.tflite`; gli asset Android sono generati in build da Gradle.

## 2. Trasporto e protocollo `voce-v2`

Trasporto esclusivo **UDP + DTLS 1.2 con `use_srtp` (`SRTP_AEAD_AES_128_GCM`, RFC 7714)** su hotspot Wi-Fi locale o LAN privata. Nessun fallback in chiaro.

### QR di abbinamento

```text
voce://v2?ssid=<SSID>&sec=<WPA3|WPA2|LAN>&pwd=<PWD>&ip=<IPv4>&port=<PORT>&fp=<SHA256_HEX>&sid=<SID>&tok=<TOKEN>&exp=<UNIX_SEC>&pc=<PC_NAME>
```

- `fp` è l'impronta SHA-256 del certificato DTLS effimero del PC; `tok` è un segreto monouso autenticato dentro DTLS prima di accettare RTP/SRTP.
- `sec=LAN` usa una rete privata esistente (`ssid`/`pwd` vuoti); `WPA3`/`WPA2` usano l'hotspot Windows con credenziali casuali di sessione.
- Nessuna credenziale o token è scritta nei log. Il QR è monouso e a scadenza breve.

### Flussi RTP/SRTP

| Flusso | PT | Clock | Formato |
|---|---|---|---|
| Audio (produzione) | `111` | 48 kHz | Opus 48 kHz, 10 ms, CBR, complexity 10, fullband, DTX off, target 500 kbps stereo (limite interno mono 300 kbps). Estensione RFC 8285 ID 1 con `captureNs`. |
| Audio L16 (diagnostica) | `96` | 48 kHz | PCM 16 bit big-endian mono (vettori di test). |
| Video APV | `97` | 90 kHz | APV 4:2:2 10-bit (`c2.qti.apv.encoder` → `oapv.dll`), SSRC separato, header di frammentazione privato 32 byte. |
| Video HEVC | `98` | 90 kHz | HEVC Main 10 (Camera) o HEVC SDR Rec.709 (Schermo), SSRC separato, RFC 7798 (Single NAL + FU type 49). |

Header di frammentazione video (32 byte big-endian): `version=1` (u8), `flags` (u8: keyframe/endOfFrame/hdrHlg10/paused), `epoch` (u32), `frameId` (u64), `captureNs` (u64), `totalBytes` (u32), `offset` (u32), `length` (u16 ≤ 1120 B, datagramma ≤ 1200 B).

Il ricevitore valida `offset + length ≤ totalBytes ≤ maxFrameBytes` prima di allocare, scarta duplicati/sovrapposizioni/epoche obsolete e non decodifica mai frame incompleti. Per APV, non essendo ancora una RFC RTP finale, il formato privato è documentato e coperto da vettori condivisi (`docs/test-vectors/`).

### Canale di controllo DTLS (JSON)

- `auth` / `ready`: verifica del token monouso prima di accettare media.
- `session_negotiate` / `session_ack`: codec (`OPUS|NONE`, `HEVC|APV|NONE`), sorgente (`CAMERA|SCREEN|NONE`), `streamId`, `generation`, `videoProfile`, `bitDepth`, dimensioni, rotazione, fps razionali, colore (`colorRange`, `colorMatrix`, `colorTransfer`), preset, `audioSource`, `timestampDomain`; per `SCREEN` tutti i campi formato/colore/timestamp sono obbligatori. Rifiuti espliciti con `ok:false` e `errorCode`.
- `screen_start_req` / `screen_stop_req` / `screen_consent_state`: stati `idle`, `awaiting_consent`, `preparing`, `live`, `denied`, `revoked`, `stopped`, `error`. Il PC passa a `live` solo dopo il primo frame HEVC valido pubblicato.
- `wifi_offer` / `wifi_offer_ack` / `wifi_offer_reject` / `wifi_migrate_failed`: `tid` e `sid` devono corrispondere all'offerta pendente.
- `clock_sync_req` / `clock_sync_resp` per la mappa affine `PC(t)=p0+a*(t-t0)`.
- `camera_capabilities` / `camera_snapshot` / `camera_cmd` / `camera_cmd_ack`, `bandwidth_probe_start` / `result`, `video_pause`, `audio_mute`, `video_rotation`, `session_stop`.

### Discovery USB-C (`voce-disc-v1`)

Sulla porta UDP locale **48721** del link di tethering, beacon JSON con `v`, `role`, `peerId`, `name`, `fp`, `dtlsPort` (48720), `nonce`, `ts`. Rate-limit con backoff e debounce. Il pairing senza QR usa il codice a 6 cifre:

```text
SHA-256("voce-pair-v1|" + pcFpLower + "|" + phoneFpLower + "|" + nonceLower)
code = bigEndianUInt32(digest[0..3]) % 1_000_000, zero-padded a 6 cifre
```

Richiede conferma esplicita su entrambi gli schermi prima di salvare il peer in Keystore (Android) o DPAPI (Windows).

## 3. Contratto di sessione

Assi indipendenti:

| Asse | Valori |
|---|---|
| `TransportPreference` | `AUTO`, `USB_C`, `WIFI` |
| `ActiveTransportPath` | `NONE`, `USB_TETHERING`, `WIFI_HOTSPOT`, `WIFI_LAN` |
| `PairingRelation` | `UNPAIRED`, `PAIRED` (fiducia persistente) |
| `ConnectionState` | `DISCONNECTED`, `SEARCHING`, `PAIRING_VERIFY`, `AUTHENTICATING`, `CONNECTED`, `RECONNECTING` |
| `MediaState` | `IDLE`, `STARTING`, `LIVE_AUDIO`, `LIVE_VIDEO`, `LIVE_AV`, `DEGRADED`, `STOPPING` |
| `VideoSource` | `NONE`, `CAMERA`, `SCREEN` |
| `ScreenConsentState` | `idle`, `awaiting_consent`, `preparing`, `live`, `denied`, `revoked`, `stopped`, `error` |

**Regole vincolanti:** *Abbinato* = relazione salvata; *Connesso* = canale autenticato con heartbeat valido; *In diretta* = primi dati reali ricevuti per ciascun canale selezionato. Scelta del telefono (`peerId`) e scelta del trasporto sono comandi distinti.

```mermaid
stateDiagram-v2
  [*] --> Idle
  Idle --> Initializing: avvio sessione
  Initializing --> HotspotStarting: hotspot richiesto
  Initializing --> ReceiverListening: LAN / USB-C
  HotspotStarting --> HotspotReady
  HotspotReady --> ReceiverListening
  ReceiverListening --> WaitingForPhone
  WaitingForPhone --> Pairing: QR / USB discovery
  Pairing --> Authenticating
  Authenticating --> Negotiating
  Negotiating --> Ready
  Ready --> StreamingAudio
  Ready --> StreamingVideo
  Ready --> StreamingAv
  StreamingAudio --> Reconnecting: caduta
  StreamingVideo --> Reconnecting
  StreamingAv --> Reconnecting
  Reconnecting --> Negotiating: riconnessione
  Ready --> Stopping
  StreamingAudio --> Stopping
  StreamingVideo --> Stopping
  StreamingAv --> Stopping
  Reconnecting --> Stopping
  Stopping --> Idle
```

Codici errore canonici: `ERR_USB_TETHER_OFF`, `ERR_USB_NO_DATA`, `ERR_QR_EXPIRED`, `ERR_FINGERPRINT_MISMATCH`, `ERR_PEER_REJECTED`, `ERR_SWITCH_FAILED`, `ERR_FIREWALL_PUBLIC`, `ERR_VCAM_NOT_REGISTERED`, `ERR_DECODER_UNAVAILABLE`, `ERR_SOURCE_UNSUPPORTED`, `ERR_SCREEN_CODEC_UNSUPPORTED`, `ERR_SCREEN_NEGOTIATION_INVALID`, `ERR_SCREEN_STATE_INVALID`.

### Cambio sorgente, rotazione e colore 10-bit

- `generation` crescente per sessione video; un cambio sorgente/stream/generazione svuota le code, resetta depacketizer/decoder e pubblica il feed neutro in `SharedCameraFrameBus`.
- `video_rotation` aggiorna la rotazione live; il PC somma l'offset manuale 90° e applica rotazione + aspect-fit su canvas 1920×1080/3840×2160 con matte nero limited, senza stretching.
- Con LUT su Main10 il PC usa il percorso P010 → `GpuColorPipeline`; l'uscita virtual camera/OBS resta NV12 8 bit limited BT.709. Se `colorGradedOnPhone=true` la LUT desktop è disattivata.

## 4. Modello IA (RNNoise)

- Architettura [Xiph RNNoise](https://github.com/xiph/rnnoise) (`cond_size=128`, `gru_size=384`); archivio pesi ufficiale `rnnoise_data-0a8755f8…tar.gz` (SHA-256 `0a8755f8e2d834eff6a54714ecc7d75f9932e845df35f8b59bc52a7cfe6e8b37`), checkpoint `rnnoise10Ga_12.pth`.
- Frontend/sintesi (HPF, finestra Vorbis 960, FFT/IFFT 960, 32 bande, pitch, DCT, pitch filter, smoothing, overlap-add) in Kotlin puro in `:inference`.
- Rete eseguita con LiteRT `CompiledModel` 2.5.0: CPU o NPU Qualcomm (`litert-npu-runtime-qualcomm` + `qnn-runtime:2.53.0` su SM8850/HTP V81). Il badge NPU compare solo con accelerazione non-CPU verificata; `Auto` ripiega esplicitamente su CPU con motivo in Diagnostica.
- Forme statiche batch 1: input `features [1,65]`, stati `conv1 [1,130]`, `conv2 [1,256]`, `gru1..3 [1,384]`; output `gains [1,32]`, `vad [1,1]` e stati aggiornati. Il grafo INT8 rinomina internamente gli output GRU (`gru*_out`) mantenendo forma e firma runtime.
- Export riproducibile: `just export-models` scarica l'archivio verificato, estrae il checkpoint ed esegue `ml/export_rnnoise_litert.py` / `ml/export_rnnoise_int8.py` con parità PyTorch su 200 frame; gli output devono corrispondere a `ml/model_manifest.json`. I termini di redistribuzione dei pesi non sono ancora confermati (vedi `docs/license-matrix.md`).

## 5. Pipeline colore e sincronia

- 8 LUT creative 65³ generate da `scripts/generate_luts.py` (CC0) e referenziate da `windows/Assets/Luts/catalog.json` con hash; `.gitattributes` forza LF sui `.cube` perché gli hash siano stabili anche con `core.autocrlf=true`.
- `Voce.Color`: parser `.cube` rigoroso, riferimento CPU tetraedrico, shader D3D11 FP16; `Neutra` entro 1 codice a 10 bit, `Argento` con `R==G==B`, rifiuto di file malformati.
- `Voce.Sync`: orologio comune, `AffineClockAligner`, `JointAvScheduler` con lookahead Opus compensato una sola volta, resampler frazionario ±200 ppm.
