#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Copy the built APK to the stable artifacts path and print its SHA-256."""
from __future__ import annotations

import argparse
import hashlib
import shutil
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--src", type=Path, default=ROOT / "android" / "app" / "build" / "outputs" / "apk" / "debug" / "app-debug.apk")
    parser.add_argument("--dst", type=Path, default=ROOT / "artifacts" / "android" / "Voce-debug.apk")
    args = parser.parse_args()
    src = args.src.resolve()
    if not src.is_file():
        raise SystemExit(f"APK non trovato: {src}. Esegui prima 'just build-android'.")
    dst = args.dst.resolve()
    dst.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(src, dst)
    print(f"APK: {dst} ({dst.stat().st_size} bytes) SHA256={hashlib.sha256(dst.read_bytes()).hexdigest()}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
