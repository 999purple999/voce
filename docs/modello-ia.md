# Modello IA e verifica NPU — Voce

Data aggiornamento: **2026-12-26**.

## 1. Origine e verifica integrità

- **Architettura**: [Xiph RNNoise](https://github.com/xiph/rnnoise) (v0.2+, `cond_size = 128`, `gru_size = 384`).
- **Archivio pesi ufficiale**: `rnnoise_data-0a8755f8e2d834eff6a54714ecc7d75f9932e845df35f8b59bc52a7cfe6e8b37.tar.gz`
- **SHA-256 verificato**: `0a8755f8e2d834eff6a54714ecc7d75f9932e845df35f8b59bc52a7cfe6e8b37` (corrisponde esattamente a `model_version` upstream).
- **Checkpoint selezionato**: `rnnoise10Ga_12.pth` (confermato identico a `src/rnnoise_data.c` confrontando `conv1.bias[:5]`).
- **Licenza**: codice sorgente RNNoise sotto **BSD-3-Clause**. L'archivio pesi upstream non include un file LICENSE separato (vedi `docs/licenze.md`).

## 2. Perché frontend Kotlin puro + LiteRT CPU/NPU

In base alla Postilla vincolante 8.01 è escluso codice applicativo C/C++ scritto a mano in `android/`. La verifica su Maven Central ha trovato soltanto `com.orctom:rnnoise-java:1.1.1` (gennaio 2018, desktop, non `arm64-v8a` e non allineato a 16 KB). Pertanto:
- Analisi spettrale e sintesi (biquad passa-alto, finestra Vorbis 960, FFT/IFFT 960 punti con scala `1/960` su forward FFT, 32 bande `eband20ms`, ricerca pitch, DCT con costante `sqrt(2/22)`, pitch filter, decay smoothing `0.6`, overlap-add) sono in **Kotlin puro** (`:inference/RnnoiseFrontendDsp.kt`).
- La rete neurale ufficiale viene eseguita tramite **LiteRT `CompiledModel`** (`2.5.0`):
  - **Riferimento CPU**: `Accelerator.CPU`
  - **NPU Qualcomm**: `Accelerator.NPU` con `litert-npu-runtime-qualcomm:2.5.0` e `com.qualcomm.qti:qnn-runtime:2.53.0` su **SM8850 (Hexagon HTP V81)**.

## 3. Forme statiche I/O (singolo frame, batch = 1)

| Direzione | Indice | Nome | Forma | Tipo | Descrizione |
|---|---|---|---|---|---|
| Input | 0 | `features` | `[1, 65]` | `float32` | 32 DCT energia log + 32 DCT correlazione pitch + 1 pitch |
| Input | 1 | `conv1_state` | `[1, 130]` | `float32` | 2 frame precedenti di `features` |
| Input | 2 | `conv2_state` | `[1, 256]` | `float32` | 2 frame precedenti uscita `conv1` |
| Input | 3 | `gru1_state` | `[1, 384]` | `float32` | Stato nascosto `gru1` |
| Input | 4 | `gru2_state` | `[1, 384]` | `float32` | Stato nascosto `gru2` |
| Input | 5 | `gru3_state` | `[1, 384]` | `float32` | Stato nascosto `gru3` |
| Output | 0 | `gains` | `[1, 32]` | `float32` | Guadagni per banda `[0, 1]` (sigmoid) |
| Output | 1 | `vad` | `[1, 1]` | `float32` | Probabilità attività vocale `[0, 1]` |
| Output | 2..6 | `*_state_out` | identiche agli stati input | `float32` | Stati ricorrenti aggiornati |

Operatori usati (100% primitivi, nessun op dinamico): `CONCATENATION`, `SLICE`, `FULLY_CONNECTED`, `TANH`, `LOGISTIC`, `ADD`, `SUB`, `MUL`, `DEQUANTIZE` (solo varianti pesi FP16/INT8).

## 4. Artefatti esportati e parità frame-per-frame (200 frame vs PyTorch)

Riproducibili con `voce/ml/export_rnnoise_litert.py` e `voce/ml/export_rnnoise_int8.py`:

| File | Dimensione | `gains_rmse` | `gains_max_abs_err` | Correlazione guadagni | `vad_rmse` |
|---|---|---|---|---|---|
| `rnnoise_fp32.tflite` | `11.02 MB` | `4.42e-8` | `9.24e-7` | `0.9999999999997` | `1.55e-7` |
| `rnnoise_fp16.tflite` | `5.53 MB` | `2.64e-5` | `6.95e-4` | `0.99999990` | `6.75e-5` |
| `rnnoise_int8.tflite` | `2.79 MB` | `8.70e-3` | `2.16e-1` | `0.990516` | `1.85e-2` |

## 5. Verifica runtime Qualcomm SM8850 (Hexagon HTP V81)

L'app mostra il badge **NPU HTP V81** **solo** quando `CompiledModel.isNonCpuFullyAccelerated()` restituisce `true` (oppure **NPU parziale** se solo una parte del grafo viene delegata). In modalità `Auto`, se la NPU non è disponibile o fallisce la compilazione, il sistema passa in modo esplicito a **CPU LiteRT** e riporta il motivo nella schermata Dettagli.
I risultati misurati sul dispositivo reale `25102PCBEG` sono registrati in `docs/verifica.md`.
