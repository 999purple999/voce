# VOCE Studio - Contratto condiviso di sessione, stati ed errori (`voce-v2` / `1.5.0-rc9`)

Data: **2026-12-27** | Build ID: `20261227-rc9`.

## 1. Assi di stato indipendenti

| Asse | Valori canonici | Significato |
|---|---|---|
| `TransportPreference` | `AUTO` (`Automatico`), `USB_C` (`USB-C`), `WIFI` (`Wi-Fi`) | Preferenza scelta dall'utente (separata dal dispositivo!) |
| `ActiveTransportPath` | `NONE`, `USB_TETHERING`, `WIFI_HOTSPOT`, `WIFI_LAN` | Percorso fisico/IP realmente verificato dal traffico |
| `PairingRelation` | `UNPAIRED`, `PAIRED` | Relazione di fiducia salvata in Keystore / DPAPI |
| `ConnectionState` | `DISCONNECTED`, `SEARCHING`, `PAIRING_VERIFY`, `AUTHENTICATING`, `CONNECTED`, `RECONNECTING` | Stato del canale autenticato |
| `MediaState` | `IDLE`, `STARTING`, `LIVE_AUDIO`, `LIVE_VIDEO`, `LIVE_AV`, `DEGRADED`, `STOPPING` | Stato dei flussi multimediali effettivi |
| `OutputState` | `VB-CABLE` e `Voce Camera` indipendenti | Disponibilità e stato reale dei sink Windows |
| `VideoSource` *(RC7)* | `NONE`, `CAMERA`, `SCREEN` | Sorgente video esclusiva negoziata (`CAMERA` o `SCREEN` via `MediaProjection`) |
| `ScreenConsentState` *(RC8)* | `idle`, `awaiting_consent`, `preparing`, `live`, `denied`, `revoked`, `stopped`, `error` | Stato del consenso Android per condivisione schermo intero SDR Rec.709; `live` solo al primo frame HEVC valido pubblicato dal PC |

> **Regole vincolanti**:
> - *Abbinato* = relazione salvata.
> - *Connesso* = canale autenticato attivo (heartbeat valido).
> - *In diretta* = primi dati reali ricevuti per ciascun canale selezionato.
> - La scelta del telefono (`peerId`) e la scelta del trasporto (`TransportPreference`) sono comandi distinti.

## 2. Discovery USB-C senza QR / senza ADB (`voce-disc-v1`)

- Porta UDP locale sul link USB tethering: **`48721`**.
- Beacon JSON UTF-8 limitato al link (broadcast sottorete + unicast al gateway del link USB, rate-limit `1/2/4/8 s` poi `15 s` + jitter, debounce eventi `300 ms`):

```json
{
  "v": "voce-disc-v1",
  "role": "pc|phone",
  "peerId": "<id pseudonimo stabile>",
  "name": "<nome leggibile PC o modello telefono>",
  "fp": "<SHA-256 hex cert>",
  "dtlsPort": 48720,
  "nonce": "<hex casuale 16 byte>",
  "ts": 1798330000
}
```

## 3. Confronto numerico a 6 cifre (pairing USB senza QR)

Formula identica su Windows C# e Android Kotlin:

```
SHA-256("voce-pair-v1|" + pcFpLower + "|" + phoneFpLower + "|" + nonceLower)
code = (bigEndianUInt32(digest[0..3]) % 1_000_000).toString().padStart(6, '0')
```

Richiede conferma esplicita su entrambi gli schermi prima di salvare il peer nel `TrustedPeerStore` (Android Keystore / Windows DPAPI).

## 4. Codici errore canonici

| Codice | Significato |
|---|---|
| `ERR_USB_TETHER_OFF` | Nessuna interfaccia di tethering USB rilevata (o cavo solo ricarica) |
| `ERR_USB_NO_DATA` | Interfaccia USB attiva ma nessun beacon VOCE dal peer |
| `ERR_QR_EXPIRED` | QR scaduto (rigenerare dal PC) |
| `ERR_FINGERPRINT_MISMATCH` | Impronta certificato non corrispondente |
| `ERR_PEER_REJECTED` | Abbinamento rifiutato dall'utente o limite tentativi superato |
| `ERR_SWITCH_FAILED` | Commutazione percorso fallita (mantenuto il percorso precedente) |
| `ERR_FIREWALL_PUBLIC` | Profilo rete Windows Public senza regola minima UDP |
| `ERR_VCAM_NOT_REGISTERED` | Sorgente COM `Voce Camera` non registrata |
| `ERR_DECODER_UNAVAILABLE` | Nessun decoder video disponibile per il profilo negoziato |

## 6. Contratto `session_negotiate` esteso e ACK hotspot (RC8)

- Campi obbligatori per `videoSource=SCREEN`: `streamId` non vuoto, `generation >= 1`, `videoCodec=HEVC`, `videoProfile` (`hevc_main` ? `bitDepth=8`, `hevc_main10` ? `bitDepth=10`), `width` 320..7680, `height` 240..4320, `rotationDeg` ? {0,90,180,270}, `fpsNum` 1..240, `fpsDen` 1..1001, `colorRange` (`limited|full`), `colorMatrix` (`bt709|bt2020`), `colorTransfer` (`sdr|hlg|pq|smpte2084`), `preset` non vuoto, `audioSource` (`mic|system|mic+system|none`), `timestampDomain` (`monotonic-shared|elapsedRealtimeNanos`). `ssrc` ? opzionale (0 = non dichiarato).
- Client legacy: `videoSource` assente ? `CAMERA` (nessuna rottura). Sorgente sconosciuta ? `ERR_SOURCE_UNSUPPORTED`; Schermo con APV ? `ERR_SCREEN_CODEC_UNSUPPORTED`; metadati Schermo mancanti/incoerenti ? `ERR_SCREEN_NEGOTIATION_INVALID`.
- `session_ack` di rifiuto: `{ "type":"session_ack", "ok":false, "errorCode":"...", "errorMessage":"..." }`; nessuna modifica allo stato sorgente attivo.
- `wifi_offer_ack`, `wifi_offer_reject`, `wifi_migrate_failed`: richiedono `tid` **e** `sid` non vuoti e identici a quelli dell'offerta pendente (`WifiOfferProtocol.IsCorrelated`). Android verifica `sid == previous.sessionId` e lo replica in tutte le risposte.
- Stati schermo: `live` telefonico ? `preparing` sul PC; `live` PC solo dopo primo frame valido. Transizioni ammesse da `ScreenConsentContract.CanTransition`; stato sconosciuto ? `ERR_SCREEN_STATE_INVALID`.

| Nuovo codice | Significato |
|---|---|
| `ERR_SOURCE_UNSUPPORTED` | `videoSource` o codec non riconosciuto/negoziabile |
| `ERR_SCREEN_CODEC_UNSUPPORTED` | Modalit? Schermo richiesta con codec diverso da HEVC |
| `ERR_SCREEN_NEGOTIATION_INVALID` | Metadati Schermo mancanti, fuori range o incoerenti |
| `ERR_SCREEN_STATE_INVALID` | Stato `screen_consent_state` non canonico |

## 7. Rotazione, sorgente Schermo e colore 10-bit (RC9)

- `video_rotation` (`rotationDeg`: 0/90/180/270, `source`: `CAMERA`) inviato dal telefono su cambio orientamento; il PC somma l'offset manuale `RUOTA 90?` e applica `VideoFrameTransform.RotateBgra32` alla preview e `RotateAndFitNv12ToCanvas` al frame pubblicato (canvas 1920x1080 o 3840x2160, pillarbox/letterbox nero limited Y=16/UV=128, nessuno stretching).
- `session_negotiate` pu? includere `colorGradedOnPhone` e `cameraSourceBitDepth`: se `colorGradedOnPhone=true` il PC disattiva la LUT locale per evitare il doppio grading.
- Con LUT attiva su Main10 il PC usa `preview.P010` (10 bit MSB-aligned) tramite `GpuColorPipeline.ProcessP010ToBgraFrame` (matrice/range/HLG coerenti) prima di `ConvertBgraToNv12Reusable`; output FrameBus/OBS resta NV12 8 bit limited BT.709, preview WPF BGRA32 8 bit.
- Versione unica snapshot RC9: Desktop `1.5.0-rc9` (`AssemblyInformationalVersion`), Android `versionCode=8` `1.5.0-rc9`, `BUILD_ID=20261227-rc9`.
