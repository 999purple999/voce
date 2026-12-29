# Isolamento piattaforma e verticale Linux/PipeWire

Stato: **proposta + seam compilati e testati** (issue #10). Il percorso Windows resta
quello di produzione; il backend Linux è simulato e non dichiara ancora parità funzionale.

## 1. Cosa è stato estratto

La tabella seguente mappa le dipendenze Windows presenti in `VoceSessionManager.cs` e
nei moduli `Voce.*` verso i contratti indipendenti dalla piattaforma in
`windows/Voce.Platform/PlatformContracts.cs` (`net10.0`, nessun riferimento Windows).

| Responsabilità in `VoceSessionManager` | Modulo Windows attuale | Interfaccia `Voce.Platform` | Implementazione Linux prevista |
|---|---|---|---|
| Hotspot Wi-Fi di sessione, probe banda, stop solo se creato da VOCE | `Voce.Hotspot.HotspotManager` (WinRT/netsh) | `IPlatformHotspot` (`ProbeCapabilitiesAsync`, `ReconcileAsync`, `StartAsync`, `StopIfOwnedAsync`) | NetworkManager/wpa_supplicant via D-Bus, oppure hotspot esterno/LAN |
| Uscita audio decodificata Opus verso CABLE Input | `Voce.Audio.WasapiCableOutput` (WASAPI) | `IPlatformAudioOutput` (`Start`, `Stop`, `WriteDecodedAudio`, test tone, meter) | Nodo sorgente PipeWire `voce_cable_input` (virtual sink/source) consumato da OBS |
| Enumerazione endpoint e preferenza virtual cable | `Voce.Audio.AudioEndpointService` | `IPlatformAudioEndpoints` | PipeWire registry / `pactl`/`wpctl` fallback |
| Pubblicazione frame verso voce Camera / OBS | `Voce.VirtualCamera.SharedCameraFrameBus` | `IPlatformVideoSink` (`PublishFrame`, `PublishOffline`, telemetria) | Video sink PipeWire (`voce_camera`) + fallback OBS `pipewire` source / Y4M pipe |
| Identità e peer fidati (DPAPI) | `PcDurableIdentity`, `TrustedPeerStore` | `IPlatformSecretStore` | Secret Service/libsecret con file 0600 fallback |
| Info ambiente e capability | probe WinRT/OS | `IPlatformEnvironment` | PipeWire/daemon version, sessione Wayland/X11 |

`PlatformSessionServices` raggruppa le implementazioni e gestisce il dispose ordinato.
I test `windows/Voce.Tests/PlatformContractTests.cs` verificano il contratto con
`Voce.Linux.PipeWire` simulato (meter audio, frame/drop/epoch video, store segreti,
hotspot esplicitamente non supportato). Il progetto `Voce.Platform` e
`Voce.Linux.PipeWire` sono nella soluzione .NET e compilano anche senza API Windows.

## 2. Perché PipeWire e non ALSA/PulseAudio

- PipeWire è il server audio/video raccomandato sulle distribuzioni Linux moderne e
  supporta in modo nativo nodi audio e video condivisi, sincronizzazione e linking
  dinamico; OBS Studio può acquisire sia il nodo audio sia il nodo video.
- Il binding .NET candidato è [PipeWire.NET](https://github.com/Agash/PipeWire.NET)
  (da valutare per maturità, licenza e supporto .NET 10 prima di introdurlo come
  dipendenza); in alternativa `pw-cat`/`gst-launch`/`ffmpeg` come fallback controllato.
- Qt Multimedia usa PipeWire come backend raccomandato su Linux: questo rafforza
  PipeWire come scelta di backend anche se la UI restasse Qt; la UI proposta resta
  Avalonia (vedi [ADR 0001](adr/0001-desktop-ui-avalonia.md)) per riusare C#/MVVM.

## 3. Verticale minimo eseguibile (piano)

1. **Contratti (fatto):** `Voce.Platform` + `Voce.Linux.PipeWire` simulato + test.
2. **Estrazione sessione:** iniettare `PlatformSessionServices` in
   `VoceSessionManager` (costruttore opzionale, default = adattatori Windows attuali) e
   sostituire le chiamate dirette a `Hotspot`, `AudioOutput`, `AudioEndpoints`,
   `FrameBus` con le interfacce. Gli adattatori Windows restano in `Voce.Desktop` e
   mantengono i test esistenti verdi.
3. **Backend audio PipeWire:** pubblicare un nodo sorgente `voce_cable_input` a 48 kHz
   mono/stereo float32, con il PCM decodificato da Opus; test con `pw-cat --record` e
   meter OBS. In assenza di daemon, restare in stato `Error` esplicito e mai ripiegare
   sugli altoparlanti.
4. **Backend video PipeWire:** esporre `voce_camera` (NV12/P010/BGRA) con timestamp
   monotoni; alternativa immediata per il verticale: il processo `Voce.Desktop.Linux`
   pubblica su un named pipe OBS/`ffmpeg` sotto la stessa interfaccia `IPlatformVideoSink`.
5. **UI Linux:** `Voce.Desktop.Avalonia` (prototipo in `prototypes/avalonia-shell/`) usa
   solo `Voce.Platform` e `Voce.Desktop.Core`; niente WinRT, COM, D3D11 o WPF.
6. **CI Linux:** runner `ubuntu-latest` che compila `Voce.Platform`,
   `Voce.Linux.PipeWire`, `Voce.Tests` (solo test piattaforma) e il prototipo Avalonia;
   test end-to-end PipeWire/OBS in un runner dedicato con daemon PipeWire e OBS
   headless, da aggiungere solo quando il backend reale esiste.

## 4. Criteri di accettazione per chiudere #10

- `dotnet build windows/Voce.Platform/Voce.Platform.csproj` e
  `Voce.Linux.PipeWire` senza API Windows (già verificato in questa review).
- Sessione reale su Linux: Android → rete locale/USB-C → processo Linux → nodo audio
  PipeWire + nodo video PipeWire → OBS, con pairing, riconnessione, sync A/V e stop
  pulito documentati in [verification.md](verification.md).
- Nessuna regressione Windows (`just test-windows`, `just package-windows`, sessione
  OBS manuale).

## 5. Stato attuale e limiti dichiarati

- Implementato e testato: contratti, backend simulato, test unitari, ADR, prototipo
  Avalonia con stato simulato.
- Non implementato: daemon PipeWire reale, hotspot Linux, packaging .deb/AppImage/flatpak,
  sessione fisica Linux→OBS. Questi punti restano aperti e non sono dichiarati verificati.
