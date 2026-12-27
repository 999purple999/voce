# VOCE Studio — Regole di build e consegna RC9 finale

Data: **2026-12-27** | Versione unica snapshot: **`1.5.0-rc9`** (`BUILD_ID=20261227-rc9`, protocollo `voce-v2`).
Sorgente: `C:\Users\franc\Documents\github\voce` (senza `.git`: usare backup incrementali, mai worktree Git).
Area lavoro: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione`.

## 1. Build finale verificata
- Cartella: `C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione\build-rc9-20261227-120200`
- APK Android: `Voce.apk` — `versionCode=8`, `versionName=1.5.0-rc9` — SHA-256 `DF75F474BE6269B88FB3B8DE485791283E90A67B626CBF83483D161AD60D9FAB`
- Desktop: `desktop\Voce.Desktop.exe` / `Voce.Desktop.dll` — `FileVersion 1.5.0.0`, `ProductVersion 1.5.0-rc9` — SHA-256 `09AE7CA7C6A68E1E42814278B117A19B78154A07A744789CBD9F82446F5EA463`
- Hotspot DLL: `3F6BF7D7CEE587E52ECF771BDB5C5E7C664DC8420ACB2680BC97CD48637DA2F7`
- Transport DLL: `E3F5D6F6F7337C7FBEF2C5FC7900D06FDE6A700ECA80B6C8F74A473733F3E9A0`
- Video DLL: `C448E6A2351832960A7429D131088AA49810D03E4D374BECB89AB14C3C5006A4`
- Color DLL: `7FBFDBCE98D4B4C466C69A37B302712AA75B5A1D29939D52786AF6EB871B8C69`
- VirtualCamera.Source COM: `2CB8EE5D57F70621D67DFCFD1747BCBD0E2CB94FAC89B62D3CC35A64CB0070D6` (invariata, già registrata in `C:\Program Files\VOCE Studio\Camera-1.3.1\`)
- Test Windows: `tests\voce.trx` — **96/96 superati**; test Android JUnit: **37/37**; build Gradle offline `:app:assembleDebug testDebugUnitTest :apv:testDebugUnitTest :color:testDebugUnitTest`.

## 2. Regole di riproducibilità
1. Non eseguire build/installazioni concorrenti sullo stesso albero sorgente o sullo stesso telefono/hotspot/OBS: un solo scrittore per file condiviso (`VoceSessionManager.cs`, docs protocollo, versioni build).
2. Backup incrementale prima di modificare sorgenti (`backup-rc9-…`, `rc7\backup\post-rc9\…`); non usare Git/worktree immaginari.
3. Android: `JAVA_HOME=C:\Program Files\Android\Android Studio\jbr`; in `voce\android` usare `.\gradlew.bat --offline ...` (nessun download di rete). Non modificare `AV1 Studio.json`; usare una collezione OBS isolata per le prove.
4. Windows: build/publish in cartella con timestamp separata dalle release precedenti; `dotnet test` con output standard nel repo (i test LUT/APV risolvono `Assets/Luts` e `docs/test-vectors` relativamente alla directory di build). Per compilazioni esplorative usare `--artifacts-path` esterno, ma la suite di consegna va eseguita con output standard.
5. Ordine consigliato (PowerShell):
   ```powershell
   $repo='C:\Users\franc\Documents\github\voce'
   $work='C:\Users\franc\Documents\ChatGPT\app-telefono-registrazione'
   $out=Join-Path $work ("build-rc9-" + (Get-Date -Format yyyyMMdd-HHmmss))
   New-Item -ItemType Directory -Path $out -ErrorAction Stop | Out-Null
   New-Item -ItemType Directory -Force -Path "$out\tests" | Out-Null
   $env:JAVA_HOME='C:\Program Files\Android\Android Studio\jbr'
   Set-Location "$repo\android"
   .\gradlew.bat --offline :app:assembleDebug testDebugUnitTest :apv:testDebugUnitTest :color:testDebugUnitTest
   if ($LASTEXITCODE) { throw 'Android build/test falliti' }
   Copy-Item 'app\build\outputs\apk\debug\app-debug.apk' "$out\Voce.apk" -ErrorAction Stop
   Set-Location "$repo\windows"
   dotnet build Voce.VirtualCamera.Source/Voce.VirtualCamera.Source.csproj -c Release -p:Platform=x64 --no-restore
   if ($LASTEXITCODE) { throw 'Build COM fallita' }
   dotnet test Voce.Tests/Voce.Tests.csproj -c Release --no-restore --results-directory "$out\tests" --logger 'trx;LogFileName=voce.trx'
   if ($LASTEXITCODE) { throw 'Test Windows falliti' }
   dotnet publish Voce.Desktop/Voce.Desktop.csproj -c Release -r win-x64 --self-contained false --no-restore -o "$out\desktop"
   if ($LASTEXITCODE) { throw 'Pubblicazione Desktop fallita' }
   Get-FileHash "$out\Voce.apk","$out\desktop\Voce.Desktop.dll"
   ```
6. Installazione telefono: `adb -s da98804a install -r <build>\Voce.apk`; avvio `com.voce.mic/.MainActivity`. Per il PC chiudere l'eventuale VOCE in tray prima di aprire la nuova copia dalla cartella `desktop`; l'hotspot/COM vanno provati uno alla volta.
7. Sicurezza: nessun URI QR/token/passphrase nei log o nei file consegnati; le credenziali hotspot sono effimere e il file di ownership è cifrato DPAPI. Rimuovere eventuali dump temporanei con token prima della consegna.

## 3. Correzioni finali DeepSeek rispetto a RC9
- Allineamento versione `Voce.Desktop.csproj` a `1.5.0-rc9` (Assembly/File `1.5.0.0`) coerente con `BuildInfo.cs` e Android `versionCode=8`.
- Wiring unico del grading P010 10 bit (`ApplyColorGradeFromP010IfEnabled`) con fallback a BGRA8 e log su errore LUT GPU; nessun doppio grading su Schermo.
- Contratto condiviso e ACK hotspot `tid`+`sid` rigorosi; diagnostica SRTP/reorder; docs aggiornati (sezioni RC8/RC9).
- Evidenza live reale e sua anomalia aperta: vedi `docs/registro-collaudo-rc9.md` §7.3–7.4 (gap/IDR frequenti con ~4-10 fps decodificati; serve diagnosi contatori SRTP e nuovo test con telefono sbloccato).
