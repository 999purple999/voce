# Guida OBS e VB-CABLE — VOCE Studio A/V

Questa guida copre la configurazione OBS sul PC Windows e l'uso quotidiano dell'app Android. Per architettura, protocollo e limiti noti vedi [architettura.md](architettura.md) e [known-issues.md](known-issues.md).

## 1. Audio: `CABLE Output`

1. Installa manualmente **VB-CABLE** dal sito ufficiale <https://vb-audio.com/Cable/>. VOCE non installa driver in silenzio e non ripiega mai sugli altoparlanti di sistema.
2. In OBS aggiungi una sorgente **Cattura audio in ingresso** e seleziona `CABLE Output (VB-Audio Virtual Cable)`. Imposta il progetto a **48 kHz**.
3. Disattiva in OBS qualsiasi soppressione rumore aggiuntiva e qualsiasi monitoraggio in loop: RNNoise gira già sul telefono (CPU LiteRT o NPU Qualcomm) prima di Opus.
4. Premi **Test tono −24 dBFS** in VOCE Desktop: il meter di `CABLE Output` deve muoversi e tornare a silenzio. Se non si muove, controlla in VOCE che l'uscita audio selezionata sia `CABLE Input`, non un dispositivo di riproduzione reale.

## 2. Video: `Voce Camera`

1. Registra la webcam virtuale una sola volta da PowerShell come amministratore:
   ```powershell
   .\scripts\update-vcam-com.ps1 -SourceComDir (Resolve-Path .\windows\bin\voce-publish).Path
   ```
2. In OBS aggiungi **Dispositivo di acquisizione video** → `Voce Camera`. Imposta il frame rate del progetto al valore reale scelto (`60` o `30` fps).
3. L'overlay di framing (area sensore, area OIS, area trasmessa) resta solo sul monitor VOCE e non viene mai impresso nella webcam.
4. Le LUT 3D 65³ vengono applicate prima della consegna a OBS; se il grading è già fatto sul telefono, il PC lo disattiva per evitare una doppia LUT.

## 3. Abbinamento, riconnessione e USB-C

- **Wi-Fi hotspot:** sul PC avvia l'hotspot da VOCE e mostra il QR. Sul telefono tocca **Abbina nuovo PC (QR)**, scansiona il codice e conferma la richiesta Wi-Fi di Android. Il QR è monouso e a scadenza breve; non condividerlo né pubblicarlo.
- **USB-C:** collega il telefono con un cavo dati e attiva il tethering USB. VOCE rileva il PC via discovery locale e mostra un codice numerico a 6 cifre da confermare su entrambi gli schermi. Il percorso USB-C resta disponibile come riserva se il Wi-Fi peggiora.
- **Riconnessione:** un PC abbinato compare in **Dispositivi** con stato Connesso/Online/Salvato; se la connessione cade, VOCE tenta la riconnessione secondo le preferenze in **Opzioni → Dispositivi e connessione** (connessione automatica all'avvio, riconnessione su caduta, trasporto Automatico/USB-C/Wi-Fi).
- In **Studio** le sorgenti **Fotocamera**, **Schermo** e **Audio** si attivano in modo indipendente, anche durante la diretta. La condivisione schermo richiede il consenso esplicito di Android e si ferma quando lo revochi.

## 4. Preset, colore e sincronia A/V

- Parti da 1080p30 o da un preset 1080p60 supportato dal telefono; 4K e 60 fps dipendono da codec e capacità reali della lente (la UI filtra le opzioni disponibili).
- Scegli il codec tra HEVC 8 bit, HEVC Main 10 e APV 4:2:2 10 bit quando supportato; lo schermo usa HEVC SDR Rec.709.
- **Sync A/V:** registra un breve battito di mani o un impulso LED in OBS. Usa il trim manuale in VOCE (±250 ms, passi da 1 ms) e verifica che l'offset resti stabile tra inizio e fine sessione. Il lookahead Opus è già compensato una sola volta da `Voce.Sync`; non impostare lo stesso offset anche in OBS.
- **LUT:** scegli la LUT in VOCE Desktop (Neutra, Pelle, Ambra, Notte, Argento, Porcellana, Bosco, Palco); la preview mostra il risultato prima della diretta.

## 5. Registrazione master opzionale

Disattivata per impostazione predefinita. Se abilitata su disco con almeno 512 MB liberi, salva flusso grezzo pre-LUT + audio PCM + CSV timestamp + JSON sidecar colore senza ricodifica nascosta.

## 6. Prima di andare live

- Verifica meter audio e movimento video in OBS, non solo nella preview di VOCE.
- Prova la riconnessione (spegnimento/riaccensione Wi-Fi o passaggio a USB-C) prima di un evento lungo.
- I test fisici da 30/60 minuti e con debug wireless disattivato sono manuali e tracciati in [verification.md](verification.md).
