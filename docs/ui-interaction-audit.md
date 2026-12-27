# VOCE Studio — Audit Interattivo UI (`1.3.0-rc3`)

Data verifica: **2026-12-27** | Build ID: `20261227-rc3` | Protocollo: `voce-v2`.

## 1. Android (`com.voce.mic` `versionCode=4`, `1.3.0-rc3`) su `25102PCBEG`

- **Screenshot acquisiti**:
  - `docs/screenshots/rc3/rc3-android-studio.png` (schermata iniziale offline: nome PC completo `"Nessun PC abbinato"`, singolo pulsante `"SCANSIONA QR PC"`, nessun `-96 dBFS` finto, zero sovrapposizioni).
  - `docs/screenshots/rc3/rc3-android-usbc.png` (dopo tap su `USB-C`: card QR Wi-Fi **rimossa**, presente bottone esplicito **`PASSA A WI-FI`**).
- **Verifica UIAutomator accessibilità (`1200×2608`, `480 dpi`)**:
  - Target cliccabili sotto `48 dp`: **`0`** (`under 48dp 0`).
  - `AUDIO` (`Role.RadioButton` in `selectableGroup`): `checkable="true" checked="true" focusable="true" enabled="true" clickable="false"` (`VIDEO` e `A/V` cliccabili).
  - `Automatico` (`Role.RadioButton` in `selectableGroup`): `checkable="true" checked="true" focusable="true" enabled="true" clickable="false"` (`USB-C` e `Wi-Fi` cliccabili).
  - `STUDIO` (`Role.Tab` in `selectableGroup`): `selected="true" focusable="true" enabled="true" clickable="false"` (`DISPOSITIVI` e `OPZIONI` cliccabili).
  - *Nota*: lo script esterno read-only `verify-accessibility.py` filtra esclusivamente `clickable="true"`, quindi omette il nodo già selezionato da Jetpack Compose (che disabilita `ACTION_CLICK` sull'elemento attivo come da specifiche A11y).
- **Tab operative**: `OPZIONI` espone direttamente gain, backend IA, modelli FP16/INT8/FP32, WifiLock e WakeLock; `DISPOSITIVI` vuoto offre azioni dirette `Scansiona QR PC` e `Cerca via USB-C`.

## 2. Windows Desktop (`Voce.Desktop.exe` `1.3.0-rc3` — `publish/win-x64`)

- Istanza singola live verificata (`PID 16296`, `Responding=True`, `MainWindowTitle="VOCE Studio"`).
- `ControlTemplate` completo scuro ad alto contrasto applicato a tutte le `ComboBox` (`Audio`, `Video`, `Colore`).
- Rail sinistra compressa (`56 DIP`) con icone centrate e label nascoste (`IsRailExpanded`).
- `Monitor` compatto adattivo (`Grid` proporzionale, `920×620 DIP`), CTA `ABBINA UN TELEFONO` quando disconnesso, overlay diagnostico nascosto offline.
- `AutomationId` univoci per ogni pulsante diagnostico (`DiagAction_hevc`, `DiagAction_apv`, `DiagAction_opus`, `DiagAction_vcam`, `DiagAction_vbcable`).
- Conferma modale `MessageBox` prima della revoca dispositivo (`Dimentica`).
