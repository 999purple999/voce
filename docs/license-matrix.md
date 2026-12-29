# Matrice di provenienza e licenze — VOCE Studio

Verifica REUSE 3.3: `python -m reuse lint` → **269/269 file** con copyright e licenza,
5 identificatori usati (`GPL-3.0-or-later`, `BSD-3-Clause`, `CC0-1.0`, `Apache-2.0`,
`LicenseRef-Voce-RNNoise-Weights-Pending`). Comando locale: `just lint-license`.

La licenza del progetto resta **GPL-3.0-or-later** con la permission aggiuntiva
Sezione 7 in [`LICENSE-EXCEPTIONS.md`](../LICENSE-EXCEPTIONS.md); i submoduli
upstream non sono stati modificati.

| Percorso / gruppo | Provenienza | Titolare / copyright | Licenza o stato | Evidenza |
|---|---|---|---|---|
| `LICENSE`, `LICENSES/GPL-3.0-or-later.txt` | Testo GPLv3 | Free Software Foundation / progetto 999purple999 | `GPL-3.0-or-later` + Section 7 | `LICENSE`, `LICENSE-EXCEPTIONS.md` |
| Codice e configurazione VOCE (`android/**/src/**`, `windows/**`, `scripts/**`, `ml/*.py`, `justfile`, `.github/**`) | Progetto | 2026 999purple999 | `GPL-3.0-or-later` | Intestazioni SPDX esistenti + annotazioni `REUSE.toml` |
| Documentazione e screenshot progetto (`README.md`, `NOTICE`, `docs/**`) | Progetto | 2026 999purple999 | `GPL-3.0-or-later` (annotazione); screenshot storici da selezionare | `REUSE.toml`, verifica link |
| `third_party/opus/**` (gitlink `ddbe483`) | Xiph Opus `v1.5.2` | 2001–2023 Xiph.Org, Skype Limited, Octasic, Jean-Marc Valin, Timothy B. Terriberry, CSIRO, Gregory Maxwell, Mark Borgerding, Erik de Castro Lopo, Mozilla, Amazon | `BSD-3-Clause` | `third_party/opus/COPYING`, `LICENSE_PLEASE_READ.txt`, `third_party/NOTICE.md` |
| `third_party/openapv/**` (gitlink `c1d5c27`) | OpenAPV `v1.1.4.0` | 2022 Samsung Electronics Co., Ltd. | `BSD-3-Clause` | `third_party/openapv/LICENSE`, `third_party/NOTICE.md` |
| `windows/Assets/Luts/*.cube`, `catalog.json` | Generati da `scripts/generate_luts.py` | 2026 999purple999 | `CC0-1.0` | `catalog.json`, `REUSE.toml` |
| `android/gradle/wrapper/*`, `android/gradlew*` | Gradle wrapper | Gradle, Inc. e contributori | `Apache-2.0` | `LICENSES/Apache-2.0.txt`, header wrapper |
| `ml/runtime/models/*.tflite` (bootstrap runtime; asset APK generato) | Export progetto da pesi RNNoise Xiph (hash archivio `0a8755f8...`) | Xiph.Org / contributori VOCE (titolarità pesi da confermare) | **PENDING** `LicenseRef-Voce-RNNoise-Weights-Pending` | `ml/model_manifest.json`, `LICENSES/LicenseRef-Voce-RNNoise-Weights-Pending.txt` |
| Archivio pesi/checkpoint RNNoise (`ml/upstream`, rimosso dal tree corrente) | `https://media.xiph.org/rnnoise/models/` | Xiph.Org | Codice RNNoise `BSD-3-Clause`; **pesi senza LICENSE nell'archivio: da verificare** | `ml/model_manifest.json` (`modelArchiveUrl`, hash), `scripts/models.py` |
| `docs/test-vectors/voce_vectors.json`, `sample_synth_422_10.apv` | Script progetto + vettore RFC 7714 §16.2 + campione sintetico | 2026 999purple999 / IETF per il vettore RFC | `GPL-3.0-or-later` (annotazione progetto); **attribuzione RFC/campione da confermare** | `scripts/gen_vectors.py`, test incrociati |
| `docs/capacita-video.json`, `docs/registro-collaudo-rc*.md`, manifest release | Evidenze di test progetto | 2026 999purple999 | `GPL-3.0-or-later`; log storici da archiviare e ripulire da percorsi locali | `REUSE.toml`, piano documentazione |
| Dipendenze Maven/NuGet (non sorgenti nel repo; incluse in APK/publish) | Jetpack Compose/Material 3, AndroidX, CameraX, ZXing, LiteRT, BouncyCastle, Concentus, NAudio, Vortice, DirectN, QRCoder, Hardcodet, xUnit, Microsoft.NET.Test.Sdk | Rispettivi upstream | Apache-2.0 / MIT / BSD-3-Clause / Bouncy Castle; QNN proprietario con Section 7 | `NOTICE`, `docs/licenze.md`, file `.csproj`/`libs.versions.toml` |

## Voci che richiedono una decisione del maintainer

1. **Pesi RNNoise e TFLite derivati:** l'archivio ufficiale
   `rnnoise_data-0a8755f8...tar.gz` non contiene un file LICENSE separato; il codice
   RNNoise è BSD-3-Clause ma non si estende per supposizione ai pesi. Confermare i
   termini di redistribuzione dei pesi e dei tre `.tflite` in `ml/runtime/models/`
   (o indicare la rimozione/il canale di download autorizzato). Fonte:
   <https://media.xiph.org/rnnoise/models/> e `ml/model_manifest.json`.
2. **QNN Runtime:** `com.qualcomm.qti:qnn-runtime:2.53.0` è incluso nell'APK; la
   `LICENSE-EXCEPTIONS.md` lo richiama come “Qualcomm AI Hub Model License /
   Qualcomm Software License”. Confermare i termini effettivi del pacchetto Maven e
   se servono notice aggiuntivi nell'APK.
3. **Vettori e campioni di test:** confermare che il vettore RFC 7714 in
   `docs/test-vectors/voce_vectors.json` e `sample_synth_422_10.apv` possono essere
   distribuiti con l'annotazione progetto attuale.
4. **Documentazione, screenshot e Wiki:** confermare la licenza preferita per i
   contenuti narrativi/screenshot (GPL-3.0-or-later come annotato o CC-BY) e la
   politica di archiviazione dei registri RC storici.

## Note operative REUSE

- `reuse` è installato con `pip install reuse` (testato con 6.0.0 / specifica 3.3).
- I file senza commenti (LUT, TFLite, JSON, wrapper JAR, manifest XML, configurazioni
  Gradle) sono coperti da `REUSE.toml`; i submoduli restano intatti e le loro
  attribuzioni sono in `third_party/NOTICE.md`.
- `LicenseRef-Voce-RNNoise-Weights-Pending` è un marcatore esplicito di stato, **non**
  una licenza concessa: va sostituito con l'identificatore definitivo appena il
  maintainer conferma i termini dei pesi.
- Il controllo `reuse lint` è eseguibile con `just lint-license` ed è incluso nella
  CI; resta bloccante per la conformità machine-readable, mentre la decisione sui
  pesi/QNN è tracciata sopra come voce legale aperta.
