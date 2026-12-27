# VOCE Studio • Registro di collaudo RC8 (ciclo di vita hotspot Windows)

Data: **2026-12-27** | Versione: **`1.4.1-rc8`** | Build ID: **`20261227-rc8`** | Protocollo: **`voce-v2`**  
Backup incrementale pre-RC8: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\backup-rc8-20261227-113814`  
Build RC8 isolata (RC6 e RC7 intatte): `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-rc8-20261227-113914`

## 1. Artefatti e hash SHA-256

| Artefatto | Percorso | SHA-256 |
|---|---|---|
| Windows Desktop DLL | `build-rc8-20261227-113914\desktop\Voce.Desktop.dll` | `D9983A35D417ED95466FFF4EB14CAFACE1DF2B139C5BDA5BAC65A41D703D5BF9` |
| Windows Hotspot DLL | `build-rc8-20261227-113914\desktop\Voce.Hotspot.dll` | `9F84E2CDDD2B5A552D9AA8FC15EF9B96832B3ACDC4B1E8399C3E03F5ADAE52A6` |
| APK Android (invariato da RC7) | `build-rc7-20261227-113106\Voce.apk` | `1161A07A1FD1E9B1A47ACC8162C38BED48837594F98FCA3C8D152EE31D6F0433` |
| TRX unit test Windows | `build-rc8-20261227-113914\tests\voce.trx` | **75/75 passati** |

## 2. Correzioni implementate in RC8

1. **Proprietà persistente cifrata DPAPI (`windows/Voce.Hotspot/HotspotOwnershipStore.cs`)**:
   - Salva SSID, passphrase, banda, interfaccia e IPv4 in `%LOCALAPPDATA%\Voce\hotspot-owner.bin` cifrato con `crypt32.dll` (`CryptProtectData` / `CryptUnprotectData`, zero dipendenze NuGet, nessuna password in chiaro su disco).
   - `MatchesActiveAp` richiede corrispondenza **esatta** dell'SSID attivo Windows (`StringComparison.Ordinal`).
2. **Riconciliazione stato reale e attese `InTransition` (`HotspotManager.cs`)**:
   - `ReconcileStateAsync()` legge lo stato effettivo WinRT, attende eventuali `InTransition`, pulisce lo store se `Off`, recupera l'hotspot VOCE se `On` con SSID corrispondente (riconoscendo anche l'interfaccia virtuale `WiFi 5` / `192.168.137.*` su Intel BE200) e lascia intatti gli hotspot esterni.
   - `StopIfCreatedByVoceAsync()` spegne l'hotspot VOCE (anche se il listener non era ancora pronto o dopo un riavvio/crash), **attende e verifica attivamente** che Windows raggiunga `Off` prima di pulire la proprietà e ritorna `HotspotStopResult` con esito reale.
3. **Cancellazione avvio in corso, chiusura verificata e avviso X/tray (`VoceSessionManager.cs`, `MainWindow.xaml.cs`, `VoceTrayController.cs`)**:
   - `StopSessionAsync(alsoStopHotspot: true)` cancella immediatamente `_hotspotStartCts` prima di attendere `_lifecycleLock`, evitando hotspot orfani se si esce durante l'avvio.
   - `RequestExitAsync()` in `MainWindow.xaml.cs` attende `StopSessionAsync(alsoStopHotspot: true)` sia dal pulsante `ESCI DA VOCE` (`BtnExitVoce`) sia dal menu tray `Esci`; se Windows resta `On`/`InTransition`, mostra `MessageBox` con opzioni **Riprova / Esci comunque / Annulla**.
   - Alla chiusura con **X**, la finestra si nasconde nella tray, aggiorna tooltip e mostra una notifica balloon (`ShowBalloonNotice`) chiarendo che VOCE e l'hotspot restano attivi finché non si usa `Esci da VOCE`.
   - `MainViewModel` esegue `ReconcileHotspotOnStartupAsync()` all'avvio.

## 3. Matrice prove reali su Windows (Intel BE200, build RC8)

| Scenario | Stato Windows prima | SSID osservato | Bind UDP `48720` | QR / Azione | Esito chiusura / finale | Esito |
|---|---|---|---|---|---|---|
| Ciclo 1 (`Crea hotspot` → `Esci`) | `Off` | `Voce-B58FBB` | `True` | In-page `Onboarding` | `exited=True`, `Off`, `udp=False` (`20.6 s`) | **superato** |
| Ciclo 2 (`Crea hotspot` → `Esci`) | `Off` | `Voce-D96269` | `True` | In-page `Onboarding` | `exited=True`, `Off`, `udp=False` (`20.9 s`) | **superato** |
| Ciclo 3 (`Crea hotspot` → `Esci`) | `Off` | `Voce-605258` | `True` | In-page `Onboarding` | `exited=True`, `Off`, `udp=False` (`20.7 s`) | **superato** |
| Ciclo 4 (`Crea hotspot` → `Esci`) | `Off` | `Voce-C3D1CC` | `True` | In-page `Onboarding` | `exited=True`, `Off`, `udp=False` (`20.6 s`) | **superato** |
| Ciclo 5 (`Crea hotspot` → `Esci`) | `Off` | `Voce-E9B5FC` | `True` | In-page `Onboarding` | `exited=True`, `Off`, `udp=False` (`20.5 s`) | **superato** |
| **X / tray** (`WindowPattern.Close()`) | `Off` → `On` | `Voce-F770C5` | `True` (`5.1 s`) | `GlobalQrButton=True` | Processo vivo, `On`, `udp=True` dopo **X**; poi cleanup `Off` | **superato** |
| **Uscita durante l'avvio** (`+500 ms`) | `Off` | transitorio | non necessario | annullato | `exited=True`, `Off`, `udp=False` | **superato** |
| **Riapertura dopo chiusura forzata** (`Stop-Process -Force`) | `On` post-kill | `Voce-314CB0` | `True` (recuperato in **`1.2 s`**) | `GlobalQrButton=True` | `Esci da VOCE` → `exited=True`, `Off`, `udp=False` | **superato** |
| **Hotspot esterno già acceso** | `On` | `External-Test-AP` | `False` (non toccato) | avviso esterno | `exited=True`, `External-Test-AP` **ancora `On`**; cleanup finale `Off` | **superato** |

## 4. Test unitari

- `Voce.Tests` (Release): **75/75 passati**, 0 falliti, 0 saltati (inclusi 3 nuovi test in `windows/Voce.Tests/Rc8HotspotLifecycleTests.cs` su round-trip DPAPI senza passphrase in chiaro e matching SSID esatto).
- `Voce.VirtualCamera.Source` (x64 Release): **0 warning, 0 errori**.

## 5. Note residue

- Stato finale Windows verificato al termine del collaudo: **`Off`**.
- Resta invariato da RC7 il collaudo live end-to-end telefono → hotspot → OBS (richiede consenso umano su `WifiNetworkSpecifier` e `MediaProjection`).
