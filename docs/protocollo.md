# Voce • Protocollo di trasporto A/V cifrato (v2)

Data aggiornamento: **2026-12-27** (RC9).  
Trasporto esclusivo **UDP + DTLS 1.2 (`use_srtp`, `SRTP_AEAD_AES_128_GCM` RFC 7714)** su hotspot Wi-Fi locale BE200 (5 GHz preferita se 6 GHz non supportata da Windows) o LAN privata. **Nessun fallback in chiaro.**

---

## 1. Formato QR Voce v2 (canonico, monouso, scadenza breve)

Formato canonico URI UTF-8 con percent-encoding:

```
voce://v2?ssid=<SSID>&sec=<WPA3|WPA2|LAN>&pwd=<PWD>&ip=<IPv4>&port=<PORT>&fp=<SHA256_HEX>&sid=<SID>&tok=<TOKEN>&exp=<UNIX_SEC>&pc=<PC_NAME>
```

- `sec=WPA3` / `sec=WPA2`: hotspot Windows BE200 (con `ssid` e `pwd` casuali di sessione).
- `sec=LAN`: rete Wi-Fi privata esistente (`ssid` e `pwd` vuoti; il telefono verifica `TRANSPORT_WIFI`).
- `fp`: impronta SHA-256 del certificato DTLS effimero del PC.
- `tok`: segreto monouso autenticato dentro DTLS prima di accettare qualsiasi pacchetto RTP/SRTP.
- Nessuna credenziale o token viene scritto nei log.

---

## 2. Flussi RTP/SRTP (doppio profilo video + OPUS)

| Flusso | Payload Type (PT) | Clock RTP | Formato / Codec | Note |
|---|---|---|---|---|
| **Audio** *(default produzione)* | **`111`** | `48.000 Hz` | **OPUS** (`audio/opus`), **48 kHz**, **10 ms** (480 campioni/ch), **CBR**, Complexity 10, Fullband, DTX off, target **500.000 bps** *(limite codec `libopus 1.5.2`: stereo = `500 kbps` esatti, mono = `300 kbps` max interno)* | Estensione RFC 8285 ID `1` (8 byte big-endian `captureNs`) |
| **Audio L16** *(solo diagnostica)* | **`96`** | `48.000 Hz` | PCM 16-bit big-endian mono | Vettori di test retrocompatibili |
| **Video APV** | **`97`** | `90.000 Hz` | **APV 4:2:2 10-bit** (`c2.qti.apv.encoder` → `oapv.dll`) | SSRC separato; header frammentazione privato 32 byte |
| **Video HEVC Main 10** | **`98`** | `90.000 Hz` | **HEVC Main 10** (default RC7: `16 Mbps` 1080p60 Camera, `24 Mbps` 4K30, `35 Mbps` 4K60) / **HEVC SDR Rec.709** (`10 Mbps` 1080p60 Schermo, `6 Mbps` 720p60, `8 Mbps` 1080p30) | SSRC separato; **RFC 7798** (Single NAL + FU type `49`) |

*(L'header frammentazione privato si applica perché `draft-ietf-avtcore-rtp-apv` è ancora Internet-Draft non finalizzato come RFC.)*

### Header frammentazione video (32 byte, **big-endian**)

| Offset | Campo | Tipo | Significato |
|---|---|---|---|
| `0` | `version` | `u8` | `1` |
| `1` | `flags` | `u8` | `bit0=keyframe`, `bit1=endOfFrame`, `bit2=hdrHlg10`, `bit3=paused` |
| `2` | `epoch` | `u32` | Epoca video (incrementata ad ogni cambio formato/codec) |
| `6` | `frameId` | `u64` | ID progressivo frame |
| `14` | `captureNs` | `u64` | Timestamp di cattura nel dominio comune monotono |
| `22` | `totalBytes` | `u32` | Lunghezza totale unità di accesso completa |
| `26` | `offset` | `u32` | Offset del frammento |
| `30` | `length` | `u16` | Byte payload nel frammento (`≤ 1120 B`, datagramma UDP totale `≤ 1200 B`) |

Regole di sicurezza sul ricevitore (`VideoRtpReassembler.cs`):
- Validazione di `offset + length ≤ totalBytes ≤ maxFrameBytes` **prima** di allocare.
- Scarto di frammenti duplicati, sovrapposti, fuori limite o con `epoch < currentEpoch`.
- Pool limitato di buffer (`ArrayPool<byte>`) e massimo numero di frame in volo.
- **Mai** decodificare un frame incompleto.

---

## 3. Canale di controllo autenticato (DTLS)

Messaggi JSON su DTLS (separati dalla coda video):
- `auth` / `ready` (verifica token monouso prima di accettare RTP/SRTP)
- `session_negotiate` / `session_ack` ? negoziazione autenticata (`audioCodec`: `OPUS|NONE`, `audioChannels`: 1..2, `opusLookaheadSamples`, `videoCodec`: `HEVC|APV|NONE`, `videoSource`: `CAMERA|SCREEN|NONE`, `streamId`, `generation`, `ssrc` opzionale, `videoProfile`: `hevc_main|hevc_main10|apv_422_10`, `bitDepth`: 8|10, `width`, `height`, `rotationDeg`: 0|90|180|270, `fpsNum`, `fpsDen`, `colorRange`: `limited|full`, `colorMatrix`: `bt709|bt2020`, `colorTransfer`: `sdr|hlg|pq`, `preset`, `audioSource`: `mic|system|mic+system|none`, `timestampDomain`: `monotonic-shared|elapsedRealtimeNanos`). I client legacy senza `videoSource` restano `CAMERA`. Per `SCREEN` tutti i campi formato/colore/timestamp sono obbligatori; risposta `session_ack` `{ok:true, source, streamId, generation, videoProfile, bitDepth}` oppure `{ok:false, errorCode, errorMessage}` con rifiuto esplicito (`ERR_SOURCE_UNSUPPORTED`, `ERR_SCREEN_CODEC_UNSUPPORTED`, `ERR_SCREEN_NEGOTIATION_INVALID`).
- `screen_start_req` (`requestId`, `preset`, `includeAudio`, `preferredFormat`) / `screen_stop_req` (`requestId`) / `screen_consent_state` (`state`: `awaiting_consent|preparing|live|denied|revoked|stopped|error`, `detail`, `width`, `height`, `fps`, `rotationDeg`). Sul PC `state=live` dal telefono viene normalizzato in `preparing` finch? non viene pubblicato il primo frame HEVC valido; solo allora `ScreenConsentState` diventa `live` (`LIVE_FIRST_FRAME`). Transizioni non ammesse vengono ignorate (`ERR_SCREEN_STATE_INVALID` per stati sconosciuti). Allo Stop/Revoca/Rifiuto il PC azzera `ActiveVideoSource`, avanza la generazione e pubblica il feed neutro in `SharedCameraFrameBus`.
- `wifi_offer` (`tid`, `sid`, `uri`) / `wifi_offer_ack` / `wifi_offer_reject` / `wifi_migrate_failed` (`tid`, `sid`, `reason`). **RC8:** `tid` e `sid` devono essere entrambi non vuoti e corrispondere esattamente all'offerta pendente in ACK, rifiuto e fallimento migrazione; `sid` ? l'ID della sessione USB autenticata (`DtlsSrtpServer.CurrentSessionId`) e viene conservato anche dopo la chiusura dell'invito USB.
- `clock_sync_req` (`t1`) / `clock_sync_resp` (`t1, t2, t3`) per mappa affine `PC(t) = p0 + a*(t - t0)`
- `camera_capabilities` / `camera_snapshot` / `camera_cmd` / `camera_cmd_ack` (`commandId`, `epoch`, `revision`, `expiresAtMs`, valori assoluti)
- `bandwidth_probe_start` / `bandwidth_probe_result` (goodput 15 s prima di UHD 60, soglia `p95 ≤ 70%`)
- `video_pause` / `audio_mute` / `session_stop` / `video_rotation` (`rotationDeg`, `source`) *(RC9)*

---

## 4. Generazione, cambio sorgente e anti-frame-stale (RC8)

- `generation` ? monotona crescente per sessione video (`videoEpoch` Android); cambi di `videoSource`, `streamId` o `generation` su `session_negotiate` avanzano `VideoSessionGeneration`, svuotano la coda d'ingresso, resettano il depacketizer HEVC e il decoder NVDEC, e pubblicano il feed neutro sul bus virtual camera.
- Il primo frame HEVC valido e pubblicato dopo il cambio ? l'unico evento che porta `ScreenConsentState` da `preparing` a `live`; nessun frame della sorgente precedente attraversa la transizione.
- `DtlsSrtpServer` propaga l'SSRC RTP in `VideoRtpPacketEvent.Ssrc` per diagnostica e futura selezione multi-stream; l'SSRC di sessione resta quello annunciato in `ready`.
- LUT Camera/Log: `HasActiveColorGrade` ? sempre `false` quando `ActiveVideoSource == SCREEN` (frame compositati SDR Rec.709, nessun doppio grading).

## 5. Rotazione live e colore 10-bit (RC9)

- `video_rotation` dal telefono aggiorna `ActiveVideoRotationDeg`; il PC applica anche l'offset manuale `RUOTA 90?`. Preview e uscita virtual camera usano rotazione esatta + aspect-fit su canvas 1920x1080/3840x2160 con matte nero limited, senza stretching.
- `session_negotiate` accetta `colorGradedOnPhone` (booleano) e `cameraSourceBitDepth` (8/10) come metadati aggiuntivi; `colorGradedOnPhone=true` disattiva la LUT desktop per evitare doppio grading.
- Catena Camera Main10 con LUT: P010 10 bit -> `GpuColorPipeline.ProcessP010ToBgraFrame` -> BGRA8 -> NV12 8 bit per FrameBus/OBS; uscita OBS resta NV12 8 bit limitata BT.709 documentata.
