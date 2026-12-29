# Contributing to VOCE Studio A/V

Thanks for helping improve VOCE. Contributions are accepted under **GPL-3.0-or-later** with the GPLv3 Section 7 additional permission in [`LICENSE-EXCEPTIONS.md`](LICENSE-EXCEPTIONS.md). By submitting a change you confirm you have the right to license it under these terms.

## Setup

1. Install the prerequisites listed in the [README](README.md) (`just`, Python 3.12+, .NET 10 SDK x64, Windows SDK 10.0.26100, CMake/Ninja or Visual Studio 2022 C++ workload, Android Studio with JDK and Android SDK Platform 37).
2. Clone with submodules and run the checks:
   ```powershell
   git clone --recurse-submodules https://github.com/999purple999/voce.git
   Set-Location voce
   just bootstrap
   just lint-license
   just test
   ```
3. `just package-windows` builds the MSIX locally. COM registration, firewall changes, hardware profiling and signing are explicit recipes and must never become implicit build steps.

## Workflow

- Open or reference an existing issue (`#1`–`#10`) and keep pull requests small and focused. Use `Closes #N` only when the whole issue is verified.
- Do not commit build outputs, `artifacts/`, `ml/.cache/`, `ml/out/`, `windows/dist/`, test logs, credentials, pairing QR codes, private device identifiers or personal audio. `.gitignore` covers the usual outputs; check `git status` before committing.
- New source/config/doc files need an SPDX header or an entry in `REUSE.toml`. Run `just lint-license` after adding files.
- Preserve compatibility of the Android → hotspot/USB-C → Windows → OBS path: Camera + Screen + Audio streams, pairing/reconnection, virtual camera, color presets and A/V sync.
- Keep platform-specific code isolated. See [docs/linux-pipewire.md](docs/linux-pipewire.md) and [docs/adr/0001-desktop-ui-avalonia.md](docs/adr/0001-desktop-ui-avalonia.md) before adding Windows-only dependencies to shared code.

## Checks per change

| Area | Command |
|---|---|
| Tool/SDK preflight | `just bootstrap` |
| Windows functional tests | `just test-windows` |
| Windows performance test (isolated) | `just test-perf` |
| Android unit tests | `just test-android` |
| Runtime model smoke (CPU LiteRT) | `just test-models` |
| REUSE / license metadata | `just lint-license` |
| Windows packaging (MSIX) | `just package-windows` |
| Android APK | `just build-android` |

Windows functional and performance tests are split with xUnit categories because CPU contention makes the HLG smoothness benchmark noisy; run `just test-perf` without parallel builds. Android instrumentation tests (`connectedDebugAndroidTest`) and physical OBS/hotspot scenarios require dedicated hardware and are tracked in [docs/verification.md](docs/verification.md). Report what you actually ran, including hardware, OS and tool versions.

## Commit and PR notes

- Explain the user-visible behavior, tests run and any hardware/licensing caveats.
- Do not assert a license for third-party assets (especially RNNoise weights/TFLite or Qualcomm QNN terms) without maintainer confirmation.
- For documentation, update `docs/` or the GitHub Wiki, avoid duplicating long guides, and use Mermaid diagrams instead of ASCII art.
