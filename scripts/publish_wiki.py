#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Publish docs/wiki/*.md to the repository's GitHub Wiki (explicit, never part of build/test)."""
from __future__ import annotations

import argparse
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_SOURCE = ROOT / "docs" / "wiki"
DEFAULT_REMOTE = "https://github.com/999purple999/voce.wiki.git"


def run(cmd: list[str], cwd: Path | None = None) -> subprocess.CompletedProcess[str]:
    return subprocess.run(cmd, cwd=str(cwd) if cwd else None, text=True, capture_output=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=DEFAULT_SOURCE)
    parser.add_argument("--remote", default=DEFAULT_REMOTE)
    parser.add_argument("--message", default="docs: sync wiki pages from repository")
    parser.add_argument("--dry-run", action="store_true", help="Validate source pages without touching the wiki remote.")
    args = parser.parse_args()

    source = args.source.resolve()
    pages = sorted(source.glob("*.md"))
    if not pages:
        print(f"ERRORE: nessuna pagina Markdown in {source}", file=sys.stderr)
        return 1
    if args.dry_run:
        print(f"Dry run: {len(pages)} pagine pronte in {source}: {', '.join(p.name for p in pages)}")
        return 0

    with tempfile.TemporaryDirectory(prefix="voce-wiki-") as temp:
        checkout = Path(temp) / "wiki"
        clone = run(["git", "clone", "--depth", "1", args.remote, str(checkout)])
        if clone.returncode != 0:
            print(
                "ERRORE: clone della Wiki fallito. GitHub non crea il repository .wiki.git "
                "finché non viene creata la prima pagina dalla UI web della Wiki.\n"
                "Crea una pagina iniziale su https://github.com/999purple999/voce/wiki e riprova.\n"
                f"Dettaglio Git: {(clone.stderr or clone.stdout).strip()}",
                file=sys.stderr,
            )
            return 2
        for page in pages:
            shutil.copy2(page, checkout / page.name)
        status = run(["git", "status", "--porcelain"], cwd=checkout)
        if not status.stdout.strip():
            print("Wiki già aggiornata: nessuna modifica da pubblicare.")
            return 0
        run(["git", "add", "-A"], cwd=checkout)
        commit = run(
            ["git", "-c", "user.name=Voce Wiki Sync", "-c", "user.email=voce-wiki@localhost", "commit", "-m", args.message],
            cwd=checkout,
        )
        if commit.returncode != 0:
            print(f"ERRORE: commit Wiki fallito: {(commit.stderr or commit.stdout).strip()}", file=sys.stderr)
            return 3
        push = run(["git", "push", "origin", "HEAD"], cwd=checkout)
        if push.returncode != 0:
            print(f"ERRORE: push Wiki fallito: {(push.stderr or push.stdout).strip()}", file=sys.stderr)
            return 4
        print(f"Wiki pubblicata: {len(pages)} pagine da {source}.")
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
