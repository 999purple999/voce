# Avalonia simulated shell (prototype)

Non-production prototype for issue #9 (WPF → Avalonia proposal). It renders the VOCE
Studio / Dispositivi / Opzioni shell with **simulated state only** — no network,
hardware, WASAPI, COM or Windows modules are referenced. The goal is to validate the
XAML/control layout and MVVM seam before extracting `Voce.Desktop.Core`.

```powershell
dotnet run --project prototypes/avalonia-shell
```

This project is intentionally **not** part of `windows/Voce.sln` or the Windows/Android
CI build. See `docs/adr/0001-desktop-ui-avalonia.md` for the comparison with WPF and Qt
and the phased migration plan.
