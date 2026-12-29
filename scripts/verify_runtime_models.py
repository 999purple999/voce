#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Host-side smoke test for the three RNNoise LiteRT runtime models.

Verifies manifest hashes/sizes, input/output signatures and executes one CPU
LiteRT inference pass per variant. NPU/HTP execution is covered separately by
the Android instrumented benchmark and is not claimed by this script.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

import numpy as np
from ai_edge_litert.interpreter import Interpreter

ROOT = Path(__file__).resolve().parent.parent


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def resolve_model(name: str, meta: dict) -> Path:
    candidates = [
        ROOT / "ml" / ".cache" / "models" / name,
        ROOT / "ml" / "runtime" / "models" / name,
    ]
    for path in candidates:
        if path.is_file() and sha256_file(path).lower() == str(meta["sha256"]).lower():
            return path
    raise SystemExit(
        f"Modello {name} non trovato o non valido in {candidates}. Esegui 'just download-models'."
    )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", type=Path, default=ROOT / "ml" / "model_manifest.json")
    args = parser.parse_args()
    manifest = json.loads(args.manifest.read_text(encoding="utf-8"))
    assets = manifest["runtimeAssets"]
    expected_inputs = {(i["name"], tuple(i["shape"])) for i in manifest["inputs"]}
    expected_output_shapes = [tuple(o["shape"]) for o in manifest["outputs"]]
    expected_output_count = len(expected_output_shapes)
    for name, meta in assets.items():
        path = resolve_model(name, meta)
        if path.stat().st_size != int(meta["bytes"]):
            raise SystemExit(f"{name}: dimensione non coerente con il manifest")
        interp = Interpreter(model_path=str(path))
        interp.allocate_tensors()
        inputs = interp.get_input_details()
        outputs = interp.get_output_details()
        actual_inputs = {(d["name"], tuple(int(x) for x in d["shape"])) for d in inputs}
        actual_output_shapes = [tuple(int(x) for x in d["shape"]) for d in outputs]
        if actual_inputs != expected_inputs:
            raise SystemExit(f"{name}: input inattesi {sorted(actual_inputs)} != {sorted(expected_inputs)}")
        if len(actual_output_shapes) != expected_output_count or sorted(actual_output_shapes) != sorted(expected_output_shapes):
            raise SystemExit(f"{name}: output inattesi {actual_output_shapes} != {expected_output_shapes}")
        # Il grafo INT8 usa nomi interni diversi per gli stati GRU; la firma runtime resta 7 output con le stesse forme.
        output_names = [d["name"] for d in outputs]
        for detail in inputs:
            interp.set_tensor(detail["index"], np.zeros(detail["shape"], dtype=detail["dtype"]))
        interp.invoke()
        for detail in outputs:
            arr = interp.get_tensor(detail["index"])
            if not np.all(np.isfinite(arr)):
                raise SystemExit(f"{name}: output non finito in {detail['name']}")
        print(
            f"  [OK] {name}: sha256={meta['sha256'][:16]}..., inputs={len(inputs)}, "
            f"outputs={len(outputs)} ({', '.join(output_names)}), CPU inference OK"
        )
    print("Smoke test runtime models superato (CPU LiteRT; accelerazione NPU non coperta da questo test host).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
