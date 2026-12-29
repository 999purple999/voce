# Problemi noti e decisioni aperte — VOCE Studio A/V (`1.6.1-rc13`)

Stato aggiornato: 2026-12-29. Build ID `20261229-rc13`, protocollo `voce-v2`.
Per l'elenco delle prove eseguite e di quelle ancora manuali vedi [verification.md](verification.md).

## 1. Licenze e conformità (richiedono decisione del maintainer)

1. **Pesi RNNoise e TFLite derivati.** Il codice RNNoise è BSD-3-Clause, ma l'archivio
   ufficiale `rnnoise_data-0a8755f8…tar.gz` non contiene un file LICENSE separato. I tre
   `.tflite` in `ml/runtime/models/` sono export del progetto e sono marcati
   `LicenseRef-Voce-RNNoise-Weights-Pending` (non una licenza concessa). Serve una
   decisione su redistribuzione, rimozione o canale di download autorizzato. Dettagli in
   [license-matrix.md](license-matrix.md) e `ml/model_manifest.json`.
2. **QNN Runtime.** `com.qualcomm.qti:qnn-runtime:2.53.0` è incluso nell'APK; confermare
   i termini effettivi del pacchetto Maven e gli eventuali notice aggiuntivi.
3. **Vettori di test.** `docs/test-vectors/voce_vectors.json` (vettore RFC 7714 §16.2) e
   `sample_synth_422_10.apv` sono usati dai test incrociati; confermare l'attribuzione
   esatta da pubblicare.
4. **Documentazione/Wiki.** I registri RC storici e gli screenshot vecchi sono stati
   rimossi dal tree corrente (storia Git intatta). I nuovi screenshot andranno acquisiti
   solo da build verificate; confermare la licenza preferita per i contenuti narrativi.

## 2. Funzionalità e verifica hardware

- **Stato Material 3 Android:** le schermate Studio/Dispositivi/Opzioni usano
  `MaterialTheme` (colore dinamico Material You con fallback ad alto contrasto), componenti
  M3, touch target ≥ 48 dp, `NavigationBar`/`Scaffold`; è stato rimosso il lock portrait.
  Manca una verifica strumentata su dispositivo reale per TalkBack, font 200% e
  rotazione; non ci sono test UI strumentati in CI.
- **Screenshot:** rimossi tutti gli screenshot RC2/RC3 obsoleti; non sono stati aggiunti
  screenshot nuovi finché non saranno catturati da una build verificata.
- **Test fisici OBS/hotspot/USB-C:** la sessione end-to-end reale, il meter `CABLE Output`,
  il labiale, la riconnessione Wi-Fi ↔ USB-C, la registrazione COM `Voce Camera` e le
  sessioni 30/60 minuti restano da verificare con operatore e hardware dedicato.
- **NPU/APV/hardware:** le misure storiche su dispositivo `25102PCBEG` (HTP V81, APV
  4:2:2 10-bit) sono nella storia Git; non sono state rieseguite in questa review. Lo
  smoke test modelli host copre solo LiteRT CPU.
- **MSIX:** generato ma non firmato; firma, deploy e regole firewall restano passi espliciti
  con privilegi amministrativi.

## 3. Piattaforme e migrazioni aperte

- **Avalonia (#9):** proposta documentata in [adr/0001-desktop-ui-avalonia.md](adr/0001-desktop-ui-avalonia.md);
  prototipo con stato simulato in `prototypes/avalonia-shell/`, escluso da build/CI. WPF
  resta la UI di produzione finché la parità non è verificata.
- **Linux/PipeWire (#10):** contratti `Voce.Platform` e backend simulato
  `Voce.Linux.PipeWire` compilati/testati; daemon PipeWire reale, hotspot Linux,
  packaging e sessione OBS Linux non sono ancora implementati. `VoceSessionManager` usa
  ancora le implementazioni Windows concrete: l'iniezione di `PlatformSessionServices`
  è il prossimo passo descritto in [linux-pipewire.md](linux-pipewire.md).
- **iOS:** scope non confermato dal maintainer; nessun runner Apple, firma o dispositivo
  disponibile. Resta escluso finché non viene richiesto esplicitamente.
- **Qt:** mantenuto nel confronto dell'ADR come alternativa soprattutto per un backend
  Linux nativo; non è la proposta di migrazione UI.
- **Wiki GitHub (#7):** la Wiki è abilitata sul repository ma il repository Git
  `voce.wiki.git` non esiste ancora finché non viene creata la prima pagina dalla UI
  web. Le pagine sono pronte in `docs/wiki/` e la pubblicazione è la ricetta esplicita
  `just publish-wiki` (testata in `--dry-run`); manca solo l'inizializzazione web.

## 4. Note operative

- La registrazione della webcam virtuale, il firewall e il profiling richiedono ricette
  esplicite (`just register-vcam`, `just allow-firewall`, `just profile-hyperos`) e non
  sono dipendenze di build/test.
- I termini di licenza pendenti non bloccano la build locale, ma vanno risolti prima di
  una distribuzione pubblica degli asset interessati.
