# Verifica e prove — VOCE Studio A/V (`1.6.1-rc13`)

Data verifica locale: **2026-12-29**. Build ID: `20261229-rc13` · protocollo `voce-v2`.
Stati ammessi: **superato**, **fallito**, **bloccato**, **da verificare**.
Nessun IP privato, seriale ADB, segreto, QR o audio personale è incluso in questo documento.

## 1. Esito automatico candidate `1.6.1-rc13`

| Area | Comando | Evidenza misurata | Stato |
|---|---|---|---|
| Build nativa Windows | `just build-native` | OpenAPV `c1d5c27` e Opus `ddbe483` compilati in `artifacts/native/win-x64/Release` (`opus.dll`, `oapv.dll`, `oapv_app_dec.exe`); metadati e hash in `artifacts/native/win-x64/Release/build-info.json`; nessuna DLL tracciata in `windows/native/`. | superato |
| Test funzionali Windows | `just test-windows` | **121/121** passati (0 falliti, 0 saltati): suite funzionale `Category!=Performance`, include parità OpenAPV, LUT/hash, trasporto, sync, virtual camera e 3 test `PlatformContractTests`. | superato |
| Benchmark Windows isolato | `just test-perf` | **1/1** passato su RTX 5080 Laptop: HLG smoothness CPU ≈ 11,74 ms / GPU ≈ 1,97 ms; eseguito separatamente per evitare contenzione CPU. | superato |
| Test unitari Android | `just test-android` | **47 test** in **18 suite** (XML Gradle), **0 failure**; include `ContrastVerificationTest` sui token di fallback WCAG AA. | superato |
| Export e runtime modelli | `just download-models`, `just export-models`, `just test-models` | 3 modelli LiteRT verificati per SHA-256/dimensione; export da archivio ufficiale `rnnoise_data-0a8755f8…` confrontato con `ml/model_manifest.json`; smoke test CPU LiteRT con 6 input / 7 output per FP32, FP16 e INT8. **NPU non coperta da questo test host.** | superato (CPU/export) |
| APK Android | `just build-android` | Build debug con asset generati da `ml/runtime/models` (un solo bootstrap runtime); 3 asset `assets/models/rnnoise_*.tflite` nell'APK con hash del manifest; APK copiato in `artifacts/android/Voce-debug.apk` (196.846.687 byte, SHA-256 `c8b750f431df66dfd4f742d517e3ea662f5347054eb87cfd6f9fd45108b28439`). | superato |
| Packaging Windows | `just package-windows` | Publish `win-x64` includes COM host `Voce.VirtualCamera.Source.comhost.dll`; MSIX `1.6.1.0` generato in `windows/dist/Voce.Desktop.msix` (27.967.847 byte, SHA-256 `7210f676a02083e12bc9eed0e964865547b215ee602c7b48f4f159c94e551f32`); manifest publish (55 file) in `artifacts/windows/publish-manifest.json`. MSIX non firmato. | superato |
| REUSE 3.3 | `just lint-license` (`python -m reuse lint`) | `reuse` 6.0.0: **0** licenze mancanti/invalide, **304/304 file** con copyright e licenza (5 identificatori: GPL-3.0-or-later, BSD-3-Clause, CC0-1.0, Apache-2.0, LicenseRef-Voce-RNNoise-Weights-Pending). | superato |
| Contratti piattaforma | `just test-windows` + build `Voce.Platform`/`Voce.Linux.PipeWire` | `net10.0` senza API Windows; 3 test simulati audio/video/segreti/hotspot. | superato (simulato) |
| Prototipo Avalonia | `dotnet build prototypes/avalonia-shell -c Release` | Compila con Avalonia 12.2.2, 0 warning / 0 error; shell Studio/Dispositivi/Opzioni con stato simulato, esclusa da soluzione e CI. | superato (prototipo) |
| `just` / CI | `.github/workflows/ci.yml` | Workflow Windows (native + test + publish/MSIX), Android (models + smoke + unit test + APK), REUSE; dipendenze da submoduli fissati e `just` 1.60.0. | da verificare su GitHub Actions |
| Clone pulito con spazi + `core.autocrlf=true` | vedi §2 | Esito registrato dopo il commit finale del branch. | da verificare / aggiornato sotto |

## 2. Prova clone ricorsivo in percorso con spazi (`core.autocrlf=true`)

Procedura: clone del branch remoto in una directory con spazi, `core.autocrlf=true`, verifica
`just test-windows` / `just build-android` / `just lint-license`. L'esito effettivo e gli
eventuali errori di trasporto Git sono riportati nel commento/PR di consegna e aggiornati
qui dopo l'esecuzione. In caso di fallimento del trasporto Git (rete), viene registrato
l'errore e la stessa commit viene verificata da un albero esportato pulito + archivi dei
sottomoduli fissati.

## 3. Verifiche fisiche e manuali (non dichiarate come eseguite in questa review)

Le prove seguenti richiedono hardware Android/Windows, OBS, privilegi UAC o un runner
Linux con PipeWire e restano **da verificare** finché non vengono eseguite con un operatore:

| Scenario | Stato | Note |
|---|---|---|
| Android → hotspot Wi-Fi 5 GHz → Windows → OBS (Camera + Schermo + Audio) | da verificare | Richiede telefono API 37, hotspot e OBS reali. |
| Android → USB-C tethering → Windows → OBS e riconnessione Wi-Fi ↔ USB-C | da verificare | Richiede cavo dati e consenso tethering. |
| Registrazione COM `Voce Camera` (UAC) e apertura in OBS / Fotocamera Windows | da verificare | `regsvr32`/ACL richiedono amministratore; comando in [guida-obs.md](guida-obs.md). |
| Meter `CABLE Output`, labiale, 100 impulsi, sessioni 30/60 min senza debug wireless | da verificare | Procedura in [guida-obs.md](guida-obs.md). |
| NPU Qualcomm SM8850 / APV hardware / profilo HyperOS | da verificare in questa review | Evidenze storiche della baseline sono nella storia Git (documenti RC rimossi dal tree corrente); non sono state rieseguite qui. |
| Material 3 su dispositivo: TalkBack, font 200%, rotazione portrait/landscape | da verificare | Build e test unitari verdi; manca test strumentato su device. |
| Firma MSIX / distribuzione | da verificare | MSIX generato non firmato; firma, deploy e firewall sono ricette esplicite. |
| Linux PipeWire → OBS | da verificare | Contratti e backend simulato testati; daemon PipeWire reale non ancora collegato. Vedi [linux-pipewire.md](linux-pipewire.md). |
| iOS | bloccato | Scope non confermato dal maintainer; nessun runner Apple/signing disponibile. |

## 4. Baseline e cronologia

- Baseline `main` verificata: `fb8ab628094461483301d67e34ce7cb8a4f7b9d5`. Evidenza storica: albero esportato pulito ~478 MiB (main ~281 MiB + sottomoduli ~197 MiB), build Android 47/47 test, APK ~196,8 MB, suite Windows 119 test (118 funzionali + 1 performance dopo separazione categoria); LUT verificate su clone con `core.autocrlf=true` grazie a `.gitattributes`.
- I registri RC5–RC12, i manifest di release e gli screenshot RC2/RC3 sono stati rimossi dal tree corrente per l'issue #5 (restano nella storia Git); il riepilogo vivo è questo documento.
- Nessuna prova è dichiarata `superato` senza un comando o una misura registrata; le voci hardware non rieseguite restano `da verificare`.
