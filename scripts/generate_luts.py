#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""
Generatore riproducibile delle 8 LUT creative originali 65x65x65 (.cube Iridas) per Voce (Sezione E).
Ordinamento OpenColorIO (FileFormatIridasCube.cpp): R piu' veloce, G intermedio, B piu' lento.
Dominio: [0.0, 1.0] -> [0.0, 1.0]. Nessuna dipende da librerie proprietarie.
"""
import argparse
import hashlib
import json
from pathlib import Path
import numpy as np

REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_OUT_DIR = REPO_ROOT / "windows" / "Assets" / "Luts"
OUT_DIR = DEFAULT_OUT_DIR
SIZE = 65


def smoothstep(edge0, edge1, x):
    t = np.clip((x - edge0) / (edge1 - edge0 + 1e-12), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def s_curve(x, strength):
    # Curva a S morbida centrata su 0.5 con pendenza preservata agli estremi
    centered = x - 0.5
    return np.clip(x + strength * centered * (0.25 - centered * centered) * 4.0, 0.0, 1.0)


def luma_709(rgb):
    return 0.2126 * rgb[..., 0] + 0.7152 * rgb[..., 1] + 0.0722 * rgb[..., 2]


def skin_mask(rgb):
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    # Maschera euristica morbida per incarnati (R > G > B, saturazione contenuta)
    rg = smoothstep(0.02, 0.14, r - g)
    gb = smoothstep(0.01, 0.12, g - b)
    lum = luma_709(rgb)
    lum_ok = smoothstep(0.08, 0.22, lum) * (1.0 - smoothstep(0.85, 0.98, lum))
    return rg * gb * lum_ok


def lut_neutra(rgb):
    return rgb.copy()


def lut_pelle(rgb):
    # Contrasto dolce nei mezzi toni, rossi controllati senza viraggio arancione
    y = s_curve(rgb, 0.16)
    sm = skin_mask(y)[..., None]
    l = luma_709(y)[..., None]
    # Lieve desaturazione rossi eccessivi + attenuazione verde nella pelle
    skin_adj = y.copy()
    skin_adj[..., 0] = np.clip(l[..., 0] + (y[..., 0] - l[..., 0]) * 0.90, 0.0, 1.0)
    skin_adj[..., 1] = np.clip(l[..., 0] + (y[..., 1] - l[..., 0]) * 0.94 + 0.008 * smoothstep(0.2, 0.7, l[..., 0]), 0.0, 1.0)
    skin_adj[..., 2] = np.clip(l[..., 0] + (y[..., 2] - l[..., 0]) * 0.95, 0.0, 1.0)
    return np.clip(y * (1.0 - sm * 0.65) + skin_adj * (sm * 0.65), 0.0, 1.0)


def lut_ambra(rgb):
    # Alte luci calde dorate, ombre neutre, bianchi puliti
    lum = luma_709(rgb)
    hi = smoothstep(0.35, 0.85, lum) * (1.0 - smoothstep(0.92, 1.0, lum))
    out = s_curve(rgb, 0.12)
    out[..., 0] = np.clip(out[..., 0] + 0.045 * hi, 0.0, 1.0)
    out[..., 1] = np.clip(out[..., 1] + 0.020 * hi, 0.0, 1.0)
    out[..., 2] = np.clip(out[..., 2] - 0.035 * hi, 0.0, 1.0)
    return out


def lut_notte(rgb):
    # Ombre petrolio/teal, luci morbide, pelle protetta dalla dominante verde
    lum = luma_709(rgb)
    sh = (1.0 - smoothstep(0.10, 0.55, lum)) * smoothstep(0.0, 0.05, lum)
    sm = skin_mask(rgb)
    teal_strength = sh * (1.0 - sm * 0.85)
    out = s_curve(rgb, 0.22)
    out[..., 0] = np.clip(out[..., 0] - 0.035 * teal_strength, 0.0, 1.0)
    out[..., 1] = np.clip(out[..., 1] + 0.012 * teal_strength, 0.0, 1.0)
    out[..., 2] = np.clip(out[..., 2] + 0.042 * teal_strength, 0.0, 1.0)
    # Soft highlight rolloff
    hi = smoothstep(0.75, 1.0, lum)
    out = out - 0.025 * hi[..., None]
    return np.clip(out, 0.0, 1.0)


def lut_argento(rgb):
    # Monocromatico puro Rec.709 con curva tonale morbida: R == G == B esatto
    l = luma_709(rgb)
    l = s_curve(l, 0.20)
    # Lieve lift dei neri profondi (0.0 -> 0.0 per preservare scala)
    return np.stack([l, l, l], axis=-1)


def lut_porcellana(rgb):
    # Chiave alta delicata, colori tenui, trama e bianchi preservati
    lum = luma_709(rgb)
    lifted = np.power(np.clip(rgb, 0.0, 1.0), 0.90)
    l = luma_709(lifted)[..., None]
    muted = l + (lifted - l) * 0.82
    hi_protect = smoothstep(0.82, 1.0, lum)[..., None]
    out = muted * (1.0 - hi_protect * 0.4) + rgb * (hi_protect * 0.4)
    return np.clip(out, 0.0, 1.0)


def lut_bosco(rgb):
    # Verdi profondi smeraldo con saturazione selettiva, incarnato naturale
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    green_mask = smoothstep(0.02, 0.16, g - np.maximum(r, b) * 0.95)
    sm = skin_mask(rgb)
    gm = green_mask * (1.0 - sm)
    out = s_curve(rgb, 0.18)
    out[..., 0] = np.clip(out[..., 0] - 0.030 * gm, 0.0, 1.0)
    out[..., 1] = np.clip(out[..., 1] + 0.015 * gm - 0.025 * gm * (1.0 - g), 0.0, 1.0)
    out[..., 2] = np.clip(out[..., 2] + 0.010 * gm, 0.0, 1.0)
    return np.clip(out, 0.0, 1.0)


def lut_palco(rgb):
    # Neri profondi, luci colorate incisive con rolloff morbido per evitare clipping LED
    out = s_curve(rgb, 0.30)
    l = luma_709(out)[..., None]
    sat_boost = 1.12 * (1.0 - 0.35 * smoothstep(0.75, 0.98, l[..., 0]))[..., None]
    out = l + (out - l) * sat_boost
    # Soft knee per canali prossimi alla saturazione
    hi = smoothstep(0.85, 1.0, out)
    out = out - 0.04 * (hi * hi)
    return np.clip(out, 0.0, 1.0)


SPECS = [
    ("neutra", "Neutra", "Identità dopo normalizzazione", "Grigi e incarnato invariati", lut_neutra, {"curve": "identity"}),
    ("pelle", "Pelle", "Contrasto dolce nei mezzi toni, rossi controllati", "Volti chiari e scuri senza viraggi arancioni", lut_pelle, {"s_curve": 0.16, "skin_desat_r": 0.90}),
    ("ambra", "Ambra", "Alte luci calde e ombre neutre", "Bianchi puliti e canale rosso integro", lut_ambra, {"s_curve": 0.12, "hi_r": 0.045, "hi_g": 0.020, "hi_b": -0.035}),
    ("notte", "Notte", "Ombre petrolio e luci morbide", "Evitare dominanti verdi sulla pelle", lut_notte, {"s_curve": 0.22, "teal_b": 0.042, "skin_protect": 0.85}),
    ("argento", "Argento", "Monocromatico con risposta tonale morbida", "R, G e B uguali in uscita al 100%", lut_argento, {"s_curve": 0.20, "monochrome": "rec709"}),
    ("porcellana", "Porcellana", "Chiave alta, colori tenui", "Conservare trama e separazione dei bianchi", lut_porcellana, {"gamma": 0.90, "sat": 0.82}),
    ("bosco", "Bosco", "Verdi profondi e saturazione selettiva", "Verificare fogliame e carnagioni nella stessa scena", lut_bosco, {"s_curve": 0.18, "green_shift": True}),
    ("palco", "Palco", "Luci colorate e neri profondi", "Controllare clipping dei LED e posterizzazione", lut_palco, {"s_curve": 0.30, "sat_boost": 1.12, "led_knee": 0.85}),
]


def write_cube(path: Path, title: str, data: np.ndarray):
    # data ha shape (B, G, R, 3) => iterate B outer, G middle, R inner (Iridas / OCIO standard)
    flat = data.reshape(-1, 3)
    with path.open("w", encoding="ascii", newline="\n") as f:
        f.write(f'TITLE "{title}"\n')
        f.write(f"LUT_3D_SIZE {SIZE}\n")
        f.write("DOMAIN_MIN 0.0 0.0 0.0\n")
        f.write("DOMAIN_MAX 1.0 1.0 1.0\n")
        for row in flat:
            f.write(f"{row[0]:.6f} {row[1]:.6f} {row[2]:.6f}\n")


def main():
    global OUT_DIR
    parser = argparse.ArgumentParser(description="Generate the eight VOCE 65^3 .cube LUTs and catalog.json.")
    parser.add_argument("--out-dir", type=Path, default=DEFAULT_OUT_DIR, help="Output directory (default: windows/Assets/Luts under the repository root).")
    args = parser.parse_args()
    OUT_DIR = args.out_dir.resolve()
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    axis = np.linspace(0.0, 1.0, SIZE, dtype=np.float64)
    # Griglia con B più lento (asse 0), G intermedio (asse 1), R più veloce (asse 2)
    b, g, r = np.meshgrid(axis, axis, axis, indexing="ij")
    grid = np.stack([r, g, b], axis=-1)

    catalog = {
        "version": "1.0.0",
        "author": "Voce",
        "license": "CC0-1.0",
        "size": SIZE,
        "domainMin": [0.0, 0.0, 0.0],
        "domainMax": [1.0, 1.0, 1.0],
        "inputSpace": "Rec709-Display",
        "outputSpace": "Rec709-Display",
        "luts": [],
    }

    for lut_id, name, intent, qc, fn, params in SPECS:
        data = np.clip(fn(grid), 0.0, 1.0)
        assert np.all(np.isfinite(data)), f"Valori non finiti in {lut_id}"
        if lut_id == "argento":
            assert np.array_equal(data[..., 0], data[..., 1]) and np.array_equal(data[..., 1], data[..., 2])
        file_name = f"{lut_id}.cube"
        out_path = OUT_DIR / file_name
        write_cube(out_path, f"Voce {name}", data)
        sha256 = hashlib.sha256(out_path.read_bytes()).hexdigest()
        catalog["luts"].append(
            {
                "id": lut_id,
                "name": name,
                "file": file_name,
                "intent": intent,
                "qualityCheck": qc,
                "sha256": sha256,
                "size": SIZE,
                "parameters": params,
            }
        )
        print(f"Generated {out_path.name} ({out_path.stat().st_size} bytes) sha256={sha256[:12]}...")

    cat_path = OUT_DIR / "catalog.json"
    cat_path.write_text(json.dumps(catalog, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"Wrote {cat_path}")


if __name__ == "__main__":
    main()
