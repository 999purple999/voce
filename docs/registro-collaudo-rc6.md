# VOCE Studio — Registro di Collaudo RC6

Data: **2026-12-27** | Protocollo: `voce-v2` | Repository: `C:\Users\franc\Documents\github\voce` (nessun `.git` alla radice).

> Legenda stati: `superato`, `fallito`, `bloccato`, `non eseguito`.
> Ogni voce distingue chiaramente ciò che è **osservato** da ciò che è **sospettato**.
> Nessuna chiamata API DeepSeek esterna effettuata in RC6 (**0 USD**).

---

## 1. Build di riferimento e hash SHA-256

### Baseline RC5 preservata (intatta)
- Cartella: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-20261227-101440`
- Probe originale: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\verifica-rc5-101727`
- Backup datato pre-modifiche RC6: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\backup-rc6-20261227-103724`

| File RC5 | SHA-256 verificato |
|---|---|
| `build-20261227-101440\Voce.apk` | `AC9259CA7827ED70909A073DB0F833BEE3D86E4EB7D24778733759B4350F83F7` |
| `build-20261227-101440\desktop\Voce.Desktop.dll` | `0DB8C0AF08C509A0E4A90CC5D236F7DACA2C149159015076A15C32FF3CA62492` |

### Build RC6 attiva (`build-rc6-20261227-111347`)
- Cartella: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-rc6-20261227-111347`
- Report test xUnit: `build-rc6-20261227-111347\tests\voce.trx` (**67/67 superati**)
- Processo Desktop attivo: `Voce.Desktop.exe` (PID `44096`)
- Dispositivo Android: `da98804a` (`25102PCBEG`, Android `17` API `37`), APK installato con `adb install -r`

| File RC6 | SHA-256 verificato |
|---|---|
| `build-rc6-20261227-111347\Voce.apk` (e installato su `da98804a`) | `3ED2EF42212451798A44BA371047472C757793E470185177342CA8FDEAC02F13` |
| `build-rc6-20261227-111347\desktop\Voce.Desktop.dll` | `B4230F40B39B0AFD4DDCB9F12C45FDAC52B8B3DA15A94B1303DCF64D25DB0EF2` |
| `build-rc6-20261227-111347\desktop\Voce.Transport.dll` | `0AFCFAF466C53C6D8CD083F87FFA36466A5DC34D6620A0D72CBF849D044D63F6` |
| `build-rc6-20261227-111347\desktop\Voce.Video.dll` | `8CFB024652D8ACB144DD0F866F316160878B8BE08A388296FE83656C383D858F` |
| `build-rc6-20261227-111347\desktop\Voce.VirtualCamera.dll` | `78E7E8D18E80BC0A27BA9462A54D3F29045C1F9EE4DDFBD1E0AB851BC5F64B47` |
| `build-rc6-20261227-111347\desktop\Voce.VirtualCamera.Source.dll` | `2CB8EE5D57F70621D67DFCFD1747BCBD0E2CB94FAC89B62D3CC35A64CB0070D6` |
| `C:\Program Files\VOCE Studio\Camera-1.3.1\Voce.VirtualCamera.Source.dll` | `2CB8EE5D57F70621D67DFCFD1747BCBD0E2CB94FAC89B62D3CC35A64CB0070D6` (identica) |

---

## 2. Confronto difetti RC5 → RC6 (probe `verifica-rc6` + `Voce.Tests`)

| Caso | Osservato RC5 | Osservato RC6 (`build-rc6-20261227-111347`) | Stato |
|---|---|---|---|
| Overflow coda video 2048 pacchetti | 2049 TryWrite riusciti, 2048 letti | `accepted=2048 rejected=1 overflows=1` | `superato` |
| AU fuori ordine `10,12,11` | ricevuti `10,12` | `received=10,11,12 complete=3 gap=0 dup=0 needIDR=False` | `superato` |
| Duplicato bufferizzato `10,12,12,11` | ricevuto solo `10`, falso gap | `received=10,11,12 complete=3 gap=0 dup=1 needIDR=False` | `superato` |
| Silenzio dopo gap `10,12` | `12` resta pendente senza gap | `complete=1 gap=1 dup=0 timeout=1 needIDR=True` | `superato` |
| HEVC FU illegale `S=E=1` | accettata | `accepted=False needIDR=True` | `superato` |
| P-frame dopo `Reset()` | accettato con `needIDR=True` | `accepted=False needIDR=True` | `superato` |
| Matrice colore BT.709 limited | coefficienti BT.601, `swscale` senza details | Gray/Red/Green/Blue: `deltaMax <= 2` vs riferimento BT.709 | `superato` |
| SRTP AES-GCM hardware (Windows + Android) | BouncyCastle software per pacchetto (`1.2 fps`, `gap 227` live su hotspot) | `AesGcm` (AES-NI) + JCA `AES/GCM/NoPadding`, anti-replay 128-bit, zero-lock `ReceiveLoop`, 5000 pkt < 500 ms | `superato` (test); live `in attesa` |

---

## 3. Verifiche COM, Windows Frame Server, OBS Studio e Audio VB-Cable

### Aggiornamento COM via UAC (`scripts\update-vcam-com.ps1`)
- Stato: **`superato`** (`UAC_EXIT=0`, hash Program Files = `2CB8EE5D...`).
- Modifiche SDK applicate in `VoceCameraMediaSource.cs`: costanti `ME_*` allineate a `mfobjects.h`, GUID `MF_DEVICESTREAM_STREAM_ID` corretto (`...FFF9`), `IMFMediaSource2::SetMediaType`, `IMF2DBuffer` (`MFCreate2DMediaBuffer('NV12', false)` con `ContiguousCopyFrom` su puntatore fissato + fallback `Lock2D`), `MFSampleExtension_CleanPoint=1`, timestamp `MFGetSystemTime()`, `SetStreamState` con eventi.
- Bus cross-session file-backed: `C:\ProgramData\VOCE Studio\Bus\voce_framebus_v1.shm` (Session 1 ↔ Session 0 `FrameServer` `LOCAL SERVICE`).

### Probe Cross-Session FrameServer (`vcam-e2e-rc6`, PID FrameServer `15588`)
- **1080p60:** `live=60 unique=32 ticks=1 len=3110400 fps=64.3 timeout=False` (`fallback=0 upscaled=0 pid=15588`) — **`superato`**
- **Chiusura & riapertura 1080p60:** `live=20 unique=11 ticks=1 len=3110400 fps=66.0 timeout=False` — **`superato`**
- **4K30 (`3840×2160`):** `SetCurrentMediaType(4K30)=0x00000000`, `live=15 unique=9 ticks=1 len=12441600 fps=40.0 timeout=False` (`fallback=0 upscaled=0 pid=15588`) — **`superato`**
- **`camera-qa-rc6`:** 7/7 scenari `pass=True`, `failures=0` — **`superato`**
- **`audit-rc6`:** `identity` 10/10, `stop` 20/20 (`stale_endpoint=0`), `resample` 10/10×6000 OK — **`superato`**

### OBS Studio (collezione isolata `VOCE RC6 Test.json`, `AV1 Studio.json` intatta)
- Hash `AV1 Studio.json` prima e dopo: `CACD396786FC97BF152B12B0AF1CE85398F877A0581FDAB122742E149BF20652` (invariato) — **`superato`**
- DirectShow enumera `Voce Camera (Windows Virtual Camera)` con dispositivo `SWD\VCAMDEVAPI\...` — **`superato`**
- **OBS 1080p60 live (pattern sintetico 180 frame):** `resolution: 1920x1080, fps: 60.00, format: NV12`; `DELTA: read=181 unique=180 dup=0 fallback=1 fps=60.0 upscaled=0 pid=15588` — **`superato`**
- **OBS Close & Reopen 1080p60 (120 frame):** `DELTA: read=122 unique=120 dup=1 fallback=1 fps=60.0 upscaled=0 pid=15588` — **`superato`**
- **OBS 4K30 nativo (90 frame):** `resolution: 3840x2160, fps: 30.00 (interval: 333333), format: NV12`; `DELTA: read=102 unique=90 dup=12 fallback=0 fps=33.9 upscaled=0 pid=15588` — **`superato`**
- **OBS audio `CABLE Output`:** `WASAPI: Device 'CABLE Output (VB-Audio Virtual Cable)' [48000 Hz] initialized` — **`superato`**

### Audio VB-Cable End-to-End (`audio-loop-rc6`)
- **Tono 440 Hz @ −18 dBFS:** `CABLE Input` rms `−20.9` / peak `−18.0 dBFS` → `CABLE Output` rms `−22.2` / peak `−18.0 dBFS` — **`superato`**
- **JitterBuffer 1 kHz @ −12 dBFS (80×10 ms, `lost=0 dup=0 late=0`):** `CABLE Input` rms `−15.0` / peak `−12.0 dBFS` → `CABLE Output` rms `−16.1` / peak `−12.0 dBFS` — **`superato`**
- **Silenzio post-drenaggio (300 ms):** `CABLE Output` rms `−96.0` / peak `−96.0 dBFS` — **`superato`**

### UI Desktop (UIA)
- Traversata 8/8 sezioni (`Collega`, `Monitor`, `Audio`, `Video`, `Colore`, `Rete`, `Sincronia`, `Impostazioni`): zero ritorni forzati a `Monitor`, 7/8 `clipped=0` a dimensione standard (`Impostazioni` ha 1 contenitore scorrevole nello ScrollViewer). A `920×620`: `Monitor`/`Rete` `clipped=0`, `Collega`/`Video` con elementi dentro ScrollViewer — **`superato`** (con nota scroll su finestra ridotta).

---

## 4. Osservazioni fisiche parziali su `25102PCBEG` (prima del fix SRTP hardware)

- **Osservato:** Hotspot 5 GHz (`Intel BE200`, `WiFi 5`, `192.168.137.1`) attivo con telefono associato a `5745 MHz`, `802.11ax (Wi-Fi 6)`, `RSSI -42 dBm`, link `1200 Mbps`.
- **Osservato:** prima del fix hardware AES-GCM (`build-rc6-20261227-110206`), con telefono in modalità `VIDEO` e bitrate `80 Mbps`, Desktop mostrava `RX 85057 pkt · gap 227 · 1.2 fps` mentre il telefono trasmetteva `HEVC Main 10 · 59 fps`.
- **Osservato (difetto di avvio hotspot):** al primo clic di `CREA HOTSPOT` subito dopo il riavvio Desktop, lo step `04` ha riportato `The requested address is not valid in its context.` perché Windows non aveva ancora reso bindabile `192.168.137.1`; al secondo clic immediato il bind su `192.168.137.1` è riuscito (`5 GHz`).
- **Stato attuale:** build con fix SRTP hardware (`build-rc6-20261227-111347`) installata su PC (`PID 44096`, tab `Collega` con QR hotspot visibile) e su telefono (`3ED2EF42...`). Il telefono ha attualmente lo schermo bloccato (`isKeyguardShowing=true`).

---

## 5. Matrice stati test residui

| Area | Stato | Note |
|---|---|---|
| Test automatici Windows (`Voce.Tests` 67/67) | `superato` | `build-rc6-20261227-111347\tests\voce.trx` |
| Test automatici Android (`:app` + `:transport` + moduli) | `superato` | `BUILD SUCCESSFUL` con `AES/GCM/NoPadding` |
| Probe esterni (`verifica-rc6`, `camera-qa-rc6`, `audit-rc6`) | `superato` | tutti verdi contro `build-rc6-20261227-111347` |
| COM FrameServer E2E + OBS 1080p60/Reopen/4K30 + VB-Cable | `superato` | frame sintetici live + loop audio reale |
| Live A/V 1080p60 su Hotspot dopo fix SRTP hardware | `bloccato` | in attesa di sblocco schermo telefono + scansione QR + modalità `A/V` |
| Audio reale telefono → PC → `CABLE Output` → OBS | `bloccato` | idem |
| Comandi remoti live + UI Android + 5 cicli riconnessione | `bloccato` | idem |
| Soak 10 min 1080p60 Hotspot in OBS + 4K30/4K60 live | `non eseguito` | da avviare subito dopo la connessione live `A/V` |
| Percorso USB-C 5 cicli + migrazione USB→Hotspot live | `non eseguito` | richiede tethering USB attivo sul telefono |

---

## 6. Costo API DeepSeek in RC6

- Nuove chiamate effettuate: **`0`** (`0 USD`).
