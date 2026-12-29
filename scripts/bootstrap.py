#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Verify the local toolchain required by the justfile recipes.

Exit code 0 means the required Windows + Android build tools were found.
Optional ML/license tools are reported as warnings.
"""
from __future__ import annotations

import os
import platform
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
errors: list[str] = []
warnings: list[str] = []


def run(cmd: list[str]) -> str:
    try:
        out = subprocess.check_output(cmd, stderr=subprocess.STDOUT, text=True, timeout=20)
        return out.strip()
    except Exception as exc:  # pragma: no cover - environment dependent
        return f"ERROR: {exc}"


def require_tool(name: str, *args: str) -> str | None:
    path = shutil.which(name)
    if not path:
        errors.append(f"{name} non trovato nel PATH")
        return None
    output = run([path, *args]) if args else path
    first = output.splitlines()[0] if output else path
    print(f"  [OK] {name}: {first}")
    return path


def detect_android_sdk() -> Path | None:
    candidates = []
    for env_name in ("ANDROID_HOME", "ANDROID_SDK_ROOT"):
        value = os.environ.get(env_name)
        if value:
            candidates.append(Path(value))
    local_props = ROOT / "android" / "local.properties"
    if local_props.exists():
        for line in local_props.read_text(encoding="utf-8", errors="ignore").splitlines():
            if line.strip().startswith("sdk.dir="):
                candidates.append(Path(line.split("=", 1)[1].replace("\\:", ":").strip()))
    default_local = Path.home() / "AppData" / "Local" / "Android" / "Sdk"
    candidates.append(default_local)
    for candidate in candidates:
        if (candidate / "platforms").is_dir():
            return candidate
    return None


def main() -> int:
    print(f"VOCE bootstrap check — root={ROOT}")
    print(f"  host={platform.system()} {platform.release()} python={sys.version.split()[0]}")

    require_tool("git", "--version")
    if not (ROOT / "third_party" / "opus" / "CMakeLists.txt").exists() or not (
        ROOT / "third_party" / "openapv" / "CMakeLists.txt"
    ).exists():
        errors.append(
            "Submoduli non inizializzati: esegui 'git submodule update --init --recursive' "
            "oppure clona con --recurse-submodules"
        )

    dotnet = require_tool("dotnet", "--version")
    if dotnet:
        version_text = run(["dotnet", "--version"])
        match = re.match(r"(\d+)\.", version_text)
        if not match or int(match.group(1)) < 10:
            errors.append(f".NET 10 richiesto, trovato: {version_text}")

    if sys.version_info < (3, 12):
        errors.append("Python 3.12 o successivo richiesto dagli script del repository")

    is_windows = platform.system().lower() == "windows"
    if is_windows:
        require_tool("cmake", "--version")
        require_tool("ninja", "--version")
        sdk_dirs = [
            Path(os.environ.get("WindowsSdkDir", "")),
            Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Windows Kits" / "10" / "bin",
        ]
        sdk_ok = any(path.is_dir() for path in sdk_dirs if str(path) not in ("", "."))
        if not sdk_ok:
            errors.append("Windows SDK non trovato (atteso Windows Kits 10 / SDK 10.0.26100)")
        else:
            print("  [OK] Windows SDK rilevato")
        # MSVC compiler is only needed for build-native; CMake/Ninja locate it via VS environment.
        if not (shutil.which("cl") or shutil.which("vswhere")):
            vswhere = Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Microsoft Visual Studio" / "Installer" / "vswhere.exe"
            if not vswhere.exists():
                warnings.append("Visual Studio C++ Build Tools non rilevati: serve per 'just build-native'")
    else:
        print("  [INFO] Host non Windows: build-windows/package-windows non sono disponibili")

    java_home = os.environ.get("JAVA_HOME")
    java_cmd = str(Path(java_home) / "bin" / ("java.exe" if is_windows else "java")) if java_home else shutil.which("java")
    if java_cmd and Path(java_cmd).exists():
        print(f"  [OK] java: {run([java_cmd, '-version'])}")
    else:
        errors.append("JDK non trovato (imposta JAVA_HOME o usa il JDK di Android Studio)")

    sdk = detect_android_sdk()
    if sdk is None:
        errors.append("Android SDK non trovato (imposta ANDROID_HOME/ANDROID_SDK_ROOT o android/local.properties)")
    else:
        local_props = ROOT / "android" / "local.properties"
        if not local_props.exists():
            local_props.write_text(f"sdk.dir={sdk.as_posix()}\n", encoding="utf-8")
            print(f"  [OK] creato android/local.properties -> {sdk.as_posix()}")
        platforms = sorted(p.name for p in (sdk / "platforms").iterdir() if p.is_dir()) if (sdk / "platforms").is_dir() else []
        has_37 = any(p.startswith("android-37") for p in platforms)
        print(f"  [OK] Android SDK: {sdk} (platforms: {', '.join(platforms[-4:]) or 'nessuna'})")
        if not has_37:
            errors.append("Android SDK Platform 37 non installata (richiesta da compileSdk/targetSdk 37)")

    if shutil.which("just"):
        print(f"  [OK] just: {run(['just', '--version'])}")
    else:
        warnings.append("just non trovato: installalo da https://just.systems/ (es. winget install Casey.Just)")

    reuse_cmd = shutil.which("reuse")
    reuse_version = run([reuse_cmd, "--version"]) if reuse_cmd else run([sys.executable, "-m", "reuse", "--version"])
    if reuse_cmd or ("No module named" not in reuse_version and "ERROR" not in reuse_version):
        print(f"  [OK] reuse: {reuse_version.splitlines()[0]}")
    else:
        warnings.append("reuse non trovato: opzionale, serve per 'just lint-license' (pip install reuse)")

    if warnings:
        print("\nAvvisi:")
        for item in warnings:
            print(f"  - {item}")
    if errors:
        print("\nErrori bloccanti:")
        for item in errors:
            print(f"  - {item}")
        return 1
    print("\nToolchain minimo verificato.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
