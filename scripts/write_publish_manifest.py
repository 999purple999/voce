#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Write a reproducible publish manifest (version, build id, files, SHA-256)."""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import subprocess
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def read_version() -> tuple[str, str]:
    proj = (ROOT / "windows" / "Voce.Desktop" / "Voce.Desktop.csproj").read_text(encoding="utf-8")
    version = re.search(r"<Version>([^<]+)</Version>", proj)
    assembly = re.search(r"<AssemblyVersion>([^<]+)</AssemblyVersion>", proj)
    info = (ROOT / "windows" / "Voce.Desktop" / "Services" / "BuildInfo.cs").read_text(encoding="utf-8")
    build_id = re.search(r'BuildId\s*=\s*"([^"]+)"', info)
    return (
        version.group(1) if version else "",
        assembly.group(1) if assembly else "",
    )


def git_commit() -> str:
    try:
        return subprocess.check_output(["git", "-C", str(ROOT), "rev-parse", "HEAD"], text=True).strip()
    except Exception:
        return ""


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--publish-dir", type=Path, default=ROOT / "windows" / "bin" / "voce-publish")
    parser.add_argument("--out", type=Path, default=ROOT / "artifacts" / "windows" / "publish-manifest.json")
    parser.add_argument("--msix", type=Path, default=None)
    args = parser.parse_args()
    publish_dir = args.publish_dir.resolve()
    if not publish_dir.is_dir():
        raise SystemExit(f"Publish dir non trovata: {publish_dir}")
    version, assembly_version = read_version()
    info = (ROOT / "windows" / "Voce.Desktop" / "Services" / "BuildInfo.cs").read_text(encoding="utf-8")
    build_id_match = re.search(r'BuildId\s*=\s*"([^"]+)"', info)
    files = []
    for path in sorted(publish_dir.rglob("*")):
        if path.is_file():
            files.append(
                {
                    "path": path.relative_to(publish_dir).as_posix(),
                    "bytes": path.stat().st_size,
                    "sha256": sha256_file(path),
                }
            )
    manifest: dict = {
        "schema": 1,
        "version": version,
        "numericVersion": assembly_version,
        "buildId": build_id_match.group(1) if build_id_match else "",
        "commit": git_commit(),
        "generatedAtUtc": datetime.now(timezone.utc).isoformat(),
        "publishDir": "windows/bin/voce-publish",
        "fileCount": len(files),
        "files": files,
    }
    if args.msix is not None and args.msix.exists():
        manifest["msix"] = {
            "path": args.msix.name,
            "bytes": args.msix.stat().st_size,
            "sha256": sha256_file(args.msix),
        }
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"Manifest publish: {args.out} ({len(files)} file, version={version}, buildId={manifest['buildId']})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
