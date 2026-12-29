#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Runtime model cache/staging and reproducible RNNoise export helpers."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_MANIFEST = ROOT / "ml" / "model_manifest.json"


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def load_manifest(path: Path) -> dict:
    with path.open("r", encoding="utf-8") as f:
        return json.load(f)


def atomic_copy(src: Path, dst: Path) -> None:
    dst.parent.mkdir(parents=True, exist_ok=True)
    tmp = dst.with_name(f".{dst.name}.{os.getpid()}.tmp")
    try:
        shutil.copy2(src, tmp)
        for attempt in range(8):
            try:
                os.replace(tmp, dst)
                return
            except PermissionError:
                if attempt == 7:
                    raise
                time.sleep(0.15)
    finally:
        tmp.unlink(missing_ok=True)


def runtime_assets(manifest: dict) -> dict:
    assets = manifest.get("runtimeAssets")
    if not isinstance(assets, dict) or not assets:
        raise SystemExit("ml/model_manifest.json non contiene runtimeAssets.")
    return assets


def verify_file(path: Path, meta: dict) -> bool:
    if not path.is_file():
        return False
    expected_size = meta.get("bytes", meta.get("size_bytes"))
    if expected_size is not None and path.stat().st_size != int(expected_size):
        return False
    expected_sha = str(meta.get("sha256", "")).lower()
    return bool(expected_sha) and sha256_file(path).lower() == expected_sha


def cmd_runtime(args: argparse.Namespace) -> int:
    manifest = load_manifest(args.manifest.resolve())
    assets = runtime_assets(manifest)
    cache = Path(args.cache_dir or os.environ.get("VOCE_MODEL_CACHE") or (ROOT / "ml" / ".cache" / "models")).resolve()
    source = Path(args.source_dir or os.environ.get("VOCE_MODEL_SOURCE_DIR") or (ROOT / "ml" / "runtime" / "models")).resolve()
    stage = Path(args.stage_dir or (ROOT / "android" / "inference" / "build" / "generated" / "voceModels" / "assets" / "models")).resolve()
    cache.mkdir(parents=True, exist_ok=True)
    chosen: dict[str, Path] = {}
    errors: list[str] = []

    for name, meta in assets.items():
        expected_sha = str(meta.get("sha256", "")).lower()
        if not expected_sha:
            errors.append(f"{name}: sha256 mancante nel manifest")
            continue
        cache_file = cache / name
        if verify_file(cache_file, meta):
            chosen[name] = cache_file
            continue
        if cache_file.exists():
            errors.append(f"{name}: cache corrotta ({cache_file}); rimuovila e riprova")
            # A corrupted cache entry is not reused; fall through to a clean source only after reporting it.

        source_file = source / name
        if not args.no_bootstrap and source_file.is_file():
            if verify_file(source_file, meta):
                atomic_copy(source_file, cache_file)
                chosen[name] = cache_file
                continue
            errors.append(f"{name}: bootstrap non valido ({source_file})")
        url = meta.get("downloadUrl")
        if url:
            try:
                tmp = cache_file.with_suffix(cache_file.suffix + ".part")
                with urllib.request.urlopen(url, timeout=60) as response, tmp.open("wb") as out:
                    shutil.copyfileobj(response, out)
                if verify_file(tmp, meta):
                    tmp.replace(cache_file)
                    chosen[name] = cache_file
                    continue
                tmp.unlink(missing_ok=True)
                errors.append(f"{name}: download da {url} non supera la verifica SHA-256/dimensione")
            except Exception as exc:
                errors.append(f"{name}: download fallito da {url}: {exc}")
        if not any(e.startswith(name + ":") for e in errors):
            errors.append(
                f"{name}: mancante o non valido in cache ({cache_file}); nessun downloadUrl autorizzato nel manifest. "
                "Esegui 'just export-models' in un ambiente ML verificato e promuovi gli output, "
                "oppure popola la cache/bootstrap dai file verificati."
            )

    if errors:
        for item in errors:
            print(f"ERRORE: {item}", file=sys.stderr)
        raise SystemExit(1)

    stage.mkdir(parents=True, exist_ok=True)
    for old in stage.glob("*.tflite"):
        if old.name not in chosen:
            old.unlink()
    for name, path in chosen.items():
        atomic_copy(path, stage / name)
    stage_manifest = {
        "schema": manifest.get("schema", 2),
        "cacheDir": str(cache),
        "source": str(source) if any((source / n).is_file() for n in chosen) else "cache",
        "assets": {
            name: {
                "path": str(assets[name].get("path", f"models/{name}")),
                "bytes": (stage / name).stat().st_size,
                "sha256": sha256_file(stage / name),
            }
            for name in chosen
        },
    }
    manifest_tmp = (stage.parent / "voce-models.json").with_name(f".voce-models.{os.getpid()}.tmp")
    manifest_tmp.write_text(json.dumps(stage_manifest, indent=2) + "\n", encoding="utf-8")
    os.replace(manifest_tmp, stage.parent / "voce-models.json")
    print(f"Runtime models verificati: {len(chosen)} file -> cache={cache}, stage={stage}")
    for name in chosen:
        meta = assets[name]
        print(f"  [OK] {name} {meta.get('bytes')} bytes sha256={str(meta.get('sha256')).lower()}")
    return 0


def find_ml_python(explicit: str | None) -> Path:
    if explicit:
        return Path(explicit)
    env_python = os.environ.get("VOCE_ML_PYTHON")
    if env_python:
        return Path(env_python)
    candidates = [
        ROOT / "ml" / ".venv" / ("Scripts/python.exe" if os.name == "nt" else "bin/python"),
        ROOT / "ml" / ".venv" / "bin" / "python",
    ]
    for candidate in candidates:
        if candidate.is_file():
            return candidate
    raise SystemExit(
        "Ambiente ML non trovato. Crea ml/.venv e installa le dipendenze: "
        "python -m venv ml/.venv && ml/.venv/... -m pip install -r ml/requirements.txt"
    )


def download_archive(url: str, dest: Path, expected_sha: str, offline: bool, local_archive: Path | None) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    def valid(path: Path) -> bool:
        return path.is_file() and sha256_file(path).lower() == expected_sha.lower()

    if valid(dest):
        return
    candidates = []
    if local_archive:
        candidates.append(local_archive)
    candidates.extend([
        ROOT / "ml" / "upstream" / dest.name,
        dest,
    ])
    for candidate in candidates:
        if candidate.is_file() and candidate.resolve() != dest.resolve() and valid(candidate):
            shutil.copy2(candidate, dest)
            print(f"Archivio upstream copiato da {candidate} -> {dest}")
            return
    if offline:
        raise SystemExit(f"Archivio upstream assente in cache ({dest}) e modalita' offline richiesta.")
    if not url:
        raise SystemExit("URL archivio upstream non configurato in ml/model_manifest.json (modelArchiveUrl).")
    print(f"Download archivio upstream ufficiale: {url}")
    tmp = dest.with_suffix(dest.suffix + ".part")
    try:
        req = urllib.request.Request(url, headers={"User-Agent": "voce-export-models/1"})
        with urllib.request.urlopen(req, timeout=120) as response, tmp.open("wb") as out:
            shutil.copyfileobj(response, out)
    except Exception as exc:
        tmp.unlink(missing_ok=True)
        raise SystemExit(f"Download upstream fallito ({url}): {exc}") from exc
    if not valid(tmp):
        tmp.unlink(missing_ok=True)
        raise SystemExit(f"SHA-256 non valido per l'archivio scaricato da {url}")
    tmp.replace(dest)


def extract_checkpoint(archive: Path, member_name: str, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    with tarfile.open(archive, "r:gz") as tf:
        member = tf.getmember(member_name)
        if not member.isfile():
            raise SystemExit(f"Membro non regolare nell'archivio: {member_name}")
        with tf.extractfile(member) as src, dest.open("wb") as out:  # type: ignore[union-attr]
            shutil.copyfileobj(src, out)


def cmd_export(args: argparse.Namespace) -> int:
    manifest_path = args.manifest.resolve()
    manifest = load_manifest(manifest_path)
    cache_root = Path(args.cache_dir or os.environ.get("VOCE_MODEL_CACHE") or (ROOT / "ml" / ".cache")).resolve()
    upstream_dir = cache_root / "upstream"
    out_dir = Path(args.out_dir or (ROOT / "ml" / "out")).resolve()
    archive_sha = str(manifest["model_archive_sha256"]).lower()
    archive_name = f"rnnoise_data-{archive_sha}.tar.gz"
    archive_path = upstream_dir / archive_name
    ckpt_name = manifest.get("checkpoint_file", "rnnoise10Ga_12.pth")
    ckpt_path = upstream_dir / ckpt_name

    download_archive(
        str(manifest.get("modelArchiveUrl", "")),
        archive_path,
        archive_sha,
        args.offline,
        Path(args.archive).resolve() if args.archive else None,
    )
    if not ckpt_path.is_file() or args.force_extract:
        extract_checkpoint(archive_path, f"models/{ckpt_name}", ckpt_path)
    ml_python = find_ml_python(args.python)
    out_dir.mkdir(parents=True, exist_ok=True)
    env = os.environ.copy()
    env["VOCE_MODEL_CACHE"] = str(cache_root)
    env["VOCE_EXPORT_OUT"] = str(out_dir)
    for script in ("export_rnnoise_litert.py", "export_rnnoise_int8.py"):
        cmd = [str(ml_python), str(ROOT / "ml" / script)]
        print("Eseguo:", " ".join(cmd))
        result = subprocess.run(cmd, cwd=str(ROOT / "ml"), env=env)
        if result.returncode != 0:
            raise SystemExit(f"Export fallito: {script} (exit={result.returncode})")

    manifest = load_manifest(manifest_path)
    artifacts = manifest.get("artifacts", {})
    ok = True
    for name in ("rnnoise_fp32.tflite", "rnnoise_fp16.tflite", "rnnoise_int8.tflite"):
        expected = artifacts.get(name, {})
        path = out_dir / name
        if not path.is_file():
            print(f"ERRORE: output mancante {path}", file=sys.stderr)
            ok = False
            continue
        sha = sha256_file(path)
        size = path.stat().st_size
        match = sha.lower() == str(expected.get("sha256", "")).lower() and size == int(expected.get("size_bytes", size))
        print(f"  [{'OK' if match else 'DIFF'}] {name} {size} bytes sha256={sha}")
        if not match:
            print(f"       manifest atteso: {expected.get('size_bytes')} bytes sha256={expected.get('sha256')}", file=sys.stderr)
            ok = False
    if not ok:
        raise SystemExit("Gli artefatti esportati non corrispondono al manifest; non promuoverli al runtime.")
    print(f"Export riproducibile verificato in {out_dir}. Gli asset runtime in ml/runtime/models non sono stati modificati.")
    print("Nota: la distribuzione dei pesi RNNoise/TFLite resta soggetta alla decisione di licenza del maintainer.")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", type=Path, default=DEFAULT_MANIFEST)
    sub = parser.add_subparsers(dest="command", required=True)

    rt = sub.add_parser("runtime", help="Verifica/cache e prepara i tre modelli TFLite runtime.")
    rt.add_argument("--cache-dir", type=Path, default=None)
    rt.add_argument("--source-dir", type=Path, default=None)
    rt.add_argument("--stage-dir", type=Path, default=None)
    rt.add_argument("--no-bootstrap", action="store_true", help="Non usare ml/runtime/models come sorgente bootstrap.")
    rt.set_defaults(func=cmd_runtime)

    ex = sub.add_parser("export", help="Scarica l'archivio upstream verificato ed esegue l'export ML riproducibile.")
    ex.add_argument("--cache-dir", type=Path, default=None)
    ex.add_argument("--out-dir", type=Path, default=None)
    ex.add_argument("--python", type=str, default=None)
    ex.add_argument("--archive", type=Path, default=None, help="Archivio upstream locale già verificato (opzionale).")
    ex.add_argument("--offline", action="store_true")
    ex.add_argument("--force-extract", action="store_true")
    ex.set_defaults(func=cmd_export)

    args = parser.parse_args()
    return args.func(args)


if __name__ == "__main__":
    raise SystemExit(main())
