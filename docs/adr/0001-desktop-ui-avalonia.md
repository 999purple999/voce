# ADR 0001 — Interfaccia desktop cross-platform: WPF vs Avalonia vs Qt

- **Status:** proposed (decision open for maintainer review)
- **Data:** 2026-12-29
- **Ambito:** `windows/Voce.Desktop` (UI WPF), con impatto su `Voce.Tray`, packaging e supporto Linux (#9, #10)
- **Vincolo:** il percorso Windows attuale (Android → hotspot/USB-C → Windows → OBS con Camera, Schermo, Audio, pairing/riconnessione, virtual camera, preset, colore e sync) non deve regredire e resta la priorità.

## Contesto

`Voce.Desktop` usa WPF su `net10.0-windows10.0.26100.0`: `MainWindow.xaml` e `ViewModels/MainViewModel.cs` dipendono da `WriteableBitmap`, `DispatcherTimer`, `Window`, `Application` e dalla tray WPF. La logica di sessione (`Services/VoceSessionManager.cs`, ~2.680 righe) orchestra moduli già in gran parte separabili (`Voce.Audio`, `Voce.Transport`, `Voce.Video`, `Voce.Color`, `Voce.Sync`, `Voce.VirtualCamera`, `Voce.Hotspot`), ma mescola ancora chiamate Windows-specifiche (WinRT hotspot, WASAPI, Media Foundation, DPAPI) con lo stato di sessione.

L'issue #9 propone Avalonia; l'issue #10 cita Qt come alternativa possibile su Linux. La scelta va fatta confrontando entrambe, senza assumere che una UI cross-platform possa girare su Windows con le stesse dipendenze native.

## Opzioni

| Criterio | WPF (stato attuale) | Avalonia UI (proposta) | Qt 6 (Quick/C++ o C# binding) |
|---|---|---|---|
| Piattaforme | Solo Windows | Windows, Linux, macOS (stesso C#/XAML-like) | Windows, Linux, macOS, embedded |
| Riuso codice C# esistente | Massimo (già WPF) | Alto: MVVM, binding, `MainViewModel` e ViewModel riconciliabili; XAML da migrare | Nullo per C#; richiede layer C++/QML o binding C# (QtSharp/Qml.NET non maturi) |
| Integrazione Windows attuale | Nativa | Buona su Windows; P/Invoke/COM/WinRT restano dietro interfacce | Buona, ma l'ecosistema .NET (NAudio, Vortice, DirectN, BouncyCastle) andrebbe riscritto |
| Integrazione Linux | Nessuna | UI sì; audio/video/sink richiedono backend nativi (PipeWire, GStreamer/FFmpeg) | UI e multimedia PipeWire nativi (Qt Multimedia usa PipeWire come backend raccomandato) |
| UI Material 3 / stile | Tema WPF custom attuale | Stili Avalonia; tema Fluent; nessun vincolo WPF | QML con controlli Qt Quick; Material disponibile |
| Packaging Windows | MSIX esistente | MSIX + publish self-contained; testabile su Windows oggi | Richiede toolchain Qt (licenza LGPL/commerciale da verificare per linking statico) |
| Competenze e manutenzione | Baseline attuale | C# condiviso con test e logica; curva XAML moderata | Doppio stack (C++/QML + C#) e licenza/notice Qt da valutare |
| Licenza | MIT/.NET | MIT (Avalonia), compatibile GPLv3 | LGPLv3/GPLv3 o commerciale; da verificare con la Section 7 e il packaging |
| Prototipazione | — | Possibile shell C# con stato simulato senza toccare `Voce.Desktop` | Richiede SDK Qt e binding, più pesante da prototipare qui |

## Decisione proposta

**Adottare Avalonia come percorso aperto per la migrazione della UI desktop (#9)**, mantenendo WPF come implementazione Windows stabile finché la parità non è verificata su hardware reale. Qt resta documentato come alternativa valida soprattutto per un backend Linux nativo (PipeWire/OBS), ma non è raccomandato come sostituto diretto della UI C# perché imporrebbe di duplicare o riscrivere i moduli .NET e introdurrebbe un secondo stack linguistico.

Motivi principali:

1. Avalonia condivide C# e il modello MVVM con i ViewModel esistenti; la logica di sessione può essere isolata dietro interfacce (`Voce.Platform`) e riusata da entrambe le UI.
2. Una UI Avalonia può essere pubblicata su Windows senza rinunciare ai moduli nativi attuali (WASAPI, FrameServer COM, NVDEC, D3D11) e su Linux con implementazioni PipeWire/OBS separate.
3. Qt non offre un riuso significativo del codice C# e aggiungerebbe complessità di licensing/packaging senza risolvere da solo l'isolamento di `VoceSessionManager`.

## Conseguenze e piano di migrazione

1. **Fase 0 (fatta in questa review):** progetto `Voce.Platform` con interfacce/record di piattaforma, test su implementazioni simulate, ADR e prototipo Avalonia con stato simulato (`prototypes/avalonia-shell/`, escluso dalla build Windows/CI).
2. **Fase 1:** estrarre da `VoceSessionManager` le dipendenze piattaforma dietro `IPlatformHotspot`, `IPlatformAudioOutput`, `IPlatformAudioEndpoints`, `IPlatformVideoSink`, `IPlatformSecretStore`; adattatori Windows sottili e test invariati.
3. **Fase 2:** portare `MainViewModel` su una libreria `Voce.Desktop.Core` indipendente da WPF (`ObservableObject` proprio, nessun `DispatcherTimer`/`WriteableBitmap`); la UI WPF diventa un adattatore.
4. **Fase 3:** costruire `Voce.Desktop.Avalonia` con parità funzionale Monitor/Studio, Audio, Video, Colore, Rete, Sincronia, Impostazioni, tray e onboarding; confronto side-by-side con WPF su Windows.
5. **Fase 4:** su Linux, `Voce.Desktop.Avalonia` usa `Voce.Platform` + backend PipeWire/OBS; nessun modulo Windows viene referenziato dalla build Linux. Vedi [../linux-pipewire.md](../linux-pipewire.md).

## Rischi e mitigazioni

- **Regressioni Windows:** la migrazione UI resta opt-in e la suite Windows (`just test-windows`) + prove OBS restano il gate; nessun cambio al percorso di produzione senza verifica manuale OBS.
- **Libreria Avalonia e XAML:** introdurre un prototipo in `prototypes/` non referenziato dalla soluzione; valutare versione stabile e licenza MIT nei notice.
- **WinRT/COM:** le API Windows non cross-platform restano negli adattatori Windows; la UI parla solo con interfacce e DTO di `Voce.Platform`.
- **Licenza Qt:** se in futuro si scegliesse Qt per Linux, verificare termini LGPL/commerciali e notice prima di qualunque distribuzione.
