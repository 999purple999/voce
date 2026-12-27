# VOCE Studio • Registro di collaudo RC11

Data: **2026-12-27** | Versione: **`1.5.2-rc11`** | Build ID: **`20261227-rc11`** | Protocollo: **`voce-v2`**  
Backup incrementale pre-RC11: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\backup-rc11-20261227-122630` (16 file).  
Build RC11 archivio: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-rc11-20261227-122807`  
Percorso canonico permanente: `C:\Users\franc\AppData\Local\VOCE Studio\current\Voce.Desktop.exe`

## 1. Artefatti e hash SHA-256

| Artefatto | SHA-256 | Nota |
|---|---|---|
| `Voce.apk` (`versionCode=10`, `1.5.2-rc11`) | `4A1276B298D4C0D3B98DCC9E2E1FA9F18E6BAB0C02605459A8A5C8713E1046B5` | Installato su `da98804a` (`Success`) |
| `Voce.Desktop.dll` (`1.5.2-rc11`) | `50F027A9156BC134A9803945C725B9B6DD96096FE326F988505FD57474827286` | In esecuzione da `current\` (`PID 26372`) |
| `Voce.Hotspot.dll` | `660D585A598E97B8423FBD40E6293C97FFC9147605BB35083D7CB435DBA18D8D` | Profilo stabile DPAPI + regola firewall permanente |
| `Voce.Transport.dll` | `A56D69DF522A0EFCA82459C8ADB3FD20867809A2354B6B27689C932BD137698A` | `auth_trusted` + beacon UDP `48722` `voce-hs-v1` |
| TRX suite completa Windows | `build-rc11-20261227-122807\tests\voce.trx` | **105/105 passati, 0 falliti, 0 saltati** |

## 2. Novità RC11

### A. Auto-ricerca hotspot PC e riconnessione senza QR
- **Windows**:
  - `HotspotProfileStore` (`HotspotOwnershipStore.cs`): salva in modo cifrato DPAPI (`%LOCALAPPDATA%\Voce\hotspot-profile.bin`) SSID e passphrase stabili per il PC locale (con `RotateStableProfile()` per invalidazione volontaria). Tutta la protezione hotspot esterno RC9 (`EvaluateOwnership`, `ReconcileStateAsync`, `StopIfCreatedByVoceAsync`) resta invariata.
  - `TrustedPeerStore.cs`: aggiunge `ReconnectSecretHex` (32 byte / 64 hex), verifica constant-time `FindByTrustedAuth(...)` e `HasAutoReconnectHotspotPeers()`.
  - `DtlsSrtpServer.cs`: primo `auth` emette `reconnectSecret` cifrato dentro DTLS; nuovo comando `auth_trusted` autentica un PC già abbinato anche dopo riavvio server senza token QR (e rifiuta i revocati con `ERR_PEER_REVOKED`); responder UDP locale `voce-hs-v1` sulla porta `48722` per scoperta silenziosa (`pcName`, `fp`, `dtlsPort`, zero credenziali in chiaro).
  - `MainViewModel.cs`: all'avvio del Desktop, se esiste almeno un telefono abbinato per auto-reconnect e nessun hotspot esterno è attivo, avvia automaticamente l'hotspot.
- **Android**:
  - `TrustedPeerStore.kt`: salva in Android Keystore (AES-256-GCM) `hotspotSsid`, `hotspotSecurity`, `hotspotPassphrase`, `lastIp`, `lastPort`, `reconnectSecretHex`.
  - `HotspotConnector.kt`: aggiunge `WifiNetworkSuggestion` persistente (rimossa con `DIMENTICA`), probe silenzioso UDP `voce-hs-v1` (0 popup se già associato all'hotspot), `findVisiblePairedHotspot(...)` e `resolveGatewayIpv4(...)`.
  - `DtlsSrtpClient.kt`, `VoceViewModel.kt`, `MainActivity.kt`, `VoceMainScreen.kt`: auto-ricerca e riconnessione automatica all'apertura e al ritorno in app (`onResume`), pulsante primario **`Connetti a [PC]`** quando il PC è già abbinato e `CONNETTI` in `DISPOSITIVI` (`CHANGE_WIFI_STATE` dichiarato nel manifest).

### B. Firewall permanente sicuro per tutte le build
- Creato `windows\scripts\Allow-VoceFirewallPermanent.ps1` ed esteso `FirewallRuleService.cs` con `VOCE-Studio-UDP-Local-In` e `VOCE-Studio-Current-Exe-In` (applicate con UAC standard `EXIT_CODE=0`):
  - **`VOCE-Studio-UDP-Local-In`**: `Inbound`, `Allow`, `UDP`, `LocalPort 48720,48721,48722`, `RemoteAddress LocalSubnet`, `Profile Any` (copre sia reti `Private`/`Domain` sia hotspot Windows e Wi-Fi classificati `Public`, rimanendo confinata alla sottorete locale).
  - **`VOCE-Studio-Current-Exe-In`**: regola dedicata all'eseguibile canonico `%LOCALAPPDATA%\VOCE Studio\current\Voce.Desktop.exe`.

## 3. Verifiche eseguite

- **Windows `Voce.Tests`**: **105/105 passati**, 0 falliti, 0 saltati (inclusi `Rc11AutoConnectTests`: profilo stabile DPAPI + rotazione, `FindByTrustedAuth` constant-time, `auth` → `reconnectSecret` → riavvio senza QR → `auth_trusted` → revoca `ERR_PEER_REVOKED`, comando firewall `LocalSubnet`).
- **Android Gradle** (`:app:assembleDebug testDebugUnitTest :transport:testDebugUnitTest`): **`BUILD SUCCESSFUL`**.
- **Regole Firewall Windows**: `VOCE-Studio-UDP-Local-In` (`Enabled=True`, `Allow`, `Inbound`, `Any`) e `VOCE-Studio-Current-Exe-In` (`Enabled=True`, `Allow`, `Inbound`, `Any`).
- **App attive verificate**:
  - `obs64.exe` (`PID 22032`, `Responding=True`, collezione `VOCE Studio`, `AV1 Studio.json` immutato `0B19B722...`).
  - `Voce.Desktop.exe` (`PID 26372`, `Responding=True`, percorso canonico `C:\Users\franc\AppData\Local\VOCE Studio\current\Voce.Desktop.exe`).
  - Telefono `da98804a`: `1.5.2-rc11` (`versionCode=10`) installato e avviato.

## 4. Nota operativa per il primo utilizzo
- **Una sola scansione QR iniziale**: serve abbinare il telefono **una sola volta** con la build RC11 perché venga salvato il segreto di riconnessione `reconnectSecret` + profilo hotspot stabile DPAPI/Keystore. Da tutte le aperture successive, l'app sul telefono ricerca automaticamente l'hotspot del PC e si collega senza QR.
