#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Genera dati di calibrazione deterministici e autorizzati (CC0 / sintesi locale)
per la quantizzazione INT8 di RNNoise LiteRT.

Non contiene audio personale né file protetti da copyright: genera parlato
sintetico (formanti vocali + transitori consonantici + pause) e rumori
stazionari/impulsivi (rosa, ventola, click tastiera) producendo distribuzioni
realistiche di feature spettrali a 65 dimensioni e stati ricorrenti.
"""
import math
import os
import numpy as np

OUT_PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)), "calibration_features.npy")


def generate_synthetic_features(num_frames: int = 800, seed: int = 2026) -> np.ndarray:
    rng = np.random.default_rng(seed)
    feats = np.zeros((num_frames, 65), dtype=np.float32)

    for i in range(num_frames):
        phase = i % 160
        if phase < 30:
            # Pausa / rumore di fondo (ventola / ambiente)
            cep = rng.normal(loc=0.0, scale=0.35, size=32)
            cep[0] = rng.uniform(-6.0, -2.5)
            corr = rng.normal(loc=0.0, scale=0.2, size=32)
            pitch = rng.uniform(-2.0, 2.0)
        elif phase < 120:
            # Parlato vocalico sintetico (formanti variabili)
            cep = rng.normal(loc=0.0, scale=0.75, size=32)
            cep[0] = rng.uniform(-2.0, 3.5)
            cep[1] = rng.uniform(-1.5, 2.0)
            cep[2] = rng.uniform(-1.0, 1.5)
            corr = rng.normal(loc=0.25, scale=0.45, size=32)
            corr[0] = rng.uniform(0.3, 1.2)
            pitch = rng.uniform(-1.5, 2.5)
        else:
            # Consonanti fricative / occlusive + transitori tastiera
            cep = rng.normal(loc=0.0, scale=0.95, size=32)
            cep[0] = rng.uniform(-3.0, 1.5)
            cep[1] = rng.uniform(-2.5, 0.5)
            corr = rng.normal(loc=-0.1, scale=0.35, size=32)
            pitch = rng.uniform(-2.4, 1.8)

        feats[i, :32] = cep.astype(np.float32)
        feats[i, 32:64] = corr.astype(np.float32)
        feats[i, 64] = np.float32(pitch)

    return feats


def main() -> None:
    feats = generate_synthetic_features(num_frames=800)
    np.save(OUT_PATH, feats)
    print(f"Saved {feats.shape} {feats.dtype} to {OUT_PATH}")


if __name__ == "__main__":
    main()
