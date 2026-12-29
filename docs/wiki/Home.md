# VOCE Studio A/V ? Wiki

VOCE trasforma un telefono Android ARM64 (API 37+) in fotocamera, sorgente schermo e
microfono per OBS Studio su Windows, via hotspot Wi-Fi locale o tethering USB-C.
Il percorso supportato ?: Android ? hotspot/USB-C ? Windows ? OBS con **Voce Camera** e
**CABLE Output**.

## Guide

- [Guida OBS e VB-CABLE](Guida-OBS) ? configurazione OBS, abbinamento QR/USB-C, preset, colore e sync.
- [Architettura e protocollo](Architettura) ? diagrammi Mermaid, DTLS-SRTP, contratto sessione, modello IA.
- [Verifica e prove](Verifica) ? cosa ? stato testato e cosa richiede hardware reale.
- [Problemi noti](Problemi-noti) ? licenze pendenti, limiti e roadmap.
- [Licenze](Licenze) ? matrice di provenienza e REUSE 3.3.
- [Migrazione desktop Avalonia](Migrazione-desktop) ? confronto WPF/Avalonia/Qt e piano.
- [Linux e PipeWire](Linux-PipeWire) ? contratti `Voce.Platform`, backend simulato e verticale Linux.

## Avvio rapido (sviluppatori)

```powershell
git clone --recurse-submodules https://github.com/999purple999/voce.git
Set-Location voce
just bootstrap
just test
just build-windows
just build-android
just package-windows
```

Il repository principale contiene codice, script, test e documentazione di verifica:
<https://github.com/999purple999/voce>. Le pagine di questa Wiki sono generate da
`docs/wiki/` nel repository; pubblica con `just publish-wiki` dopo aver creato la prima
pagina dalla UI GitHub (GitHub non crea il repository `.wiki.git` finch? non esiste una pagina).

Licenza: **GPL-3.0-or-later** con permessi aggiuntivi Sezione 7 (`LICENSE-EXCEPTIONS.md`).
