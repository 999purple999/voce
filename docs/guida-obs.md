# Guida rapida OBS Studio — Voce Studio A/V

1. **Audio (`CABLE Output`)**
   - Installare manualmente VB-CABLE dal sito ufficiale https://vb-audio.com/Cable/ (Voce **non** installa il driver in silenzio e **non** ripiega sugli altoparlanti).
   - In OBS aggiungere una sorgente **Cattura audio in ingresso**, selezionare **`CABLE Output (VB-Audio Virtual Cable)`**, impostare il progetto a **48 kHz**.
   - **Disattivare** in OBS qualsiasi soppressione rumore aggiuntiva e qualsiasi monitoraggio in loop (RNNoise gira già sul telefono su NPU Qualcomm prima di OPUS 500 kbps).
   - Premere **TEST TONO -24 dBFS** in Voce Desktop e verificare che il meter di `CABLE Output` si muova e torni a silenzio.

2. **Video (`Voce Camera`)**
   - In OBS aggiungere **Dispositivo di acquisizione video** → **`Voce Camera`**.
   - Impostare il frame rate del progetto al valore reale scelto (`60 fps` o `30 fps`).
   - L'overlay di framing (area sensore, area stabilizzazione OIS, area trasmessa) resta **solo sul monitor Voce** e non viene mai impresso nella webcam.
   - Le LUT 3D 65³ sono applicate prima della consegna a OBS (nessuna doppia LUT).

3. **Calibrazione sincronia A/V**
   - Registrare con consenso un breve battito di mani o impulso LED in OBS.
   - Non impostare lo stesso offset sia in Voce sia in OBS: usare il trim manuale in Voce (`±250 ms` a passi di `1 ms`) e verificare la costanza tra inizio e fine sessione.
   - Il ritardo algoritmico di Opus (`OPUS_GET_LOOKAHEAD`) è già compensato una sola volta da `Voce.Sync`.

4. **Registrazione master opzionale**
   - Disattivata per impostazione predefinita. Se abilitata su disco con spazio ≥ 512 MB, salva flusso grezzo pre-LUT + audio PCM + CSV timestamp + JSON sidecar colore senza ricodifica nascosta.
