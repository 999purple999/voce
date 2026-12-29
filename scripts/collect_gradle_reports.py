#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Collect Android unit-test XML/report evidence into artifacts/test-results/android."""
from __future__ import annotations

import argparse
import json
import shutil
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--android-dir", type=Path, default=ROOT / "android")
    parser.add_argument("--out-dir", type=Path, default=ROOT / "artifacts" / "test-results" / "android")
    args = parser.parse_args()
    android = args.android_dir.resolve()
    out = args.out_dir.resolve()
    out.mkdir(parents=True, exist_ok=True)
    suites = []
    copied = 0
    for xml_path in sorted(android.rglob("build/test-results/testDebugUnitTest/*.xml")):
        rel = xml_path.relative_to(android)
        dest = out / "xml" / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(xml_path, dest)
        copied += 1
        try:
            root = ET.parse(xml_path).getroot()
            suites.append(
                {
                    "suite": root.attrib.get("name", ""),
                    "tests": int(root.attrib.get("tests", "0")),
                    "failures": int(root.attrib.get("failures", "0")),
                    "errors": int(root.attrib.get("errors", "0")),
                    "skipped": int(root.attrib.get("skipped", "0")),
                }
            )
        except Exception:
            pass
    for html_dir in sorted(android.rglob("build/reports/tests/testDebugUnitTest")):
        rel = html_dir.relative_to(android)
        dest = out / "html" / rel
        if dest.exists():
            shutil.rmtree(dest)
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copytree(html_dir, dest)
    summary = {
        "xmlFiles": copied,
        "tests": sum(s["tests"] for s in suites),
        "failures": sum(s["failures"] for s in suites),
        "errors": sum(s["errors"] for s in suites),
        "skipped": sum(s["skipped"] for s in suites),
        "suites": suites,
    }
    (out / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(f"Android evidence: {out} (xml={copied}, tests={summary['tests']}, failures={summary['failures']})")
    return 0 if summary["failures"] == 0 and summary["errors"] == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
