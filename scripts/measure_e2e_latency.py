#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Misura la latenza end-to-end reale per correlazione incrociata su impulsi.

Supporta tre modalita':
  1. `--loopback`: riproduce 100 chirp/impulsi su `CABLE Input` e registra su
     `CABLE Output` a 48 kHz usando `sounddevice` (extra opzionale, non installato
     dal requirements base) per verificare il solo percorso PC -> VB-CABLE.
  2. `--generate-ref out.wav`: genera il file WAV di riferimento con gli impulsi.
  3. `--wav-pair ref.wav rec.wav`: analizza due tracce gia' registrate con clock comune
     (es. impulso riprodotto su altoparlante -> microfono telefono -> Voce -> OBS -> file).

Output: p50 / p95 / p99 in ms e numero di impulsi persi (dropout).
"""
import argparse
import json
import sys
import numpy as np
import scipy.signal as sps
import soundfile as sf


def make_chirp(sr: int = 48000, duration_s: float = 0.015) -> np.ndarray:
    n = int(sr * duration_s)
    t = np.arange(n, dtype=np.float32) / sr
    # Chirp lineare 1-8 kHz, -18 dBFS, finestra Hann
    sig = sps.chirp(t, f0=1000.0, f1=8000.0, t1=duration_s, method="linear")
    win = np.hanning(n)
    return (0.125 * sig * win).astype(np.float32)


def analyze_pair(ref: np.ndarray, rec: np.ndarray, sr: int, pulse_starts: list[int], max_lag_ms: float = 250.0) -> dict:
    template = make_chirp(sr)
    max_lag_samples = int(sr * max_lag_ms / 1000.0)
    latencies_ms = []
    dropouts = 0

    for start in pulse_starts:
        end = min(len(rec), start + max_lag_samples + len(template))
        if end - start < len(template):
            dropouts += 1
            continue
        seg = rec[start:end]
        corr = sps.correlate(seg, template, mode="valid", method="fft")
        peak_idx = int(np.argmax(np.abs(corr)))
        peak_val = float(np.abs(corr[peak_idx]))
        # Soglia minima SNR rispetto al rumore della finestra
        med = float(np.median(np.abs(corr))) + 1e-9
        if peak_val / med < 5.0:
            dropouts += 1
            continue
        latencies_ms.append(peak_idx * 1000.0 / sr)

    if not latencies_ms:
        return {"pulses": len(pulse_starts), "detected": 0, "dropouts": dropouts, "error": "Nessun impulso rilevato"}

    arr = np.array(latencies_ms, dtype=np.float64)
    return {
        "pulses": len(pulse_starts),
        "detected": len(latencies_ms),
        "dropouts": dropouts,
        "p50_ms": round(float(np.percentile(arr, 50)), 2),
        "p95_ms": round(float(np.percentile(arr, 95)), 2),
        "p99_ms": round(float(np.percentile(arr, 99)), 2),
        "min_ms": round(float(arr.min()), 2),
        "max_ms": round(float(arr.max()), 2),
    }


def make_reference(sr: int, pulses: int, period_ms: int) -> tuple[np.ndarray, list[int]]:
    period = int(sr * period_ms / 1000)
    tpl = make_chirp(sr)
    lead = int(sr * 0.5)
    buf = np.zeros(lead + pulses * period + sr, dtype=np.float32)
    starts: list[int] = []
    for i in range(pulses):
        s = lead + i * period
        buf[s:s + len(tpl)] = tpl
        starts.append(s)
    return buf, starts


def run_loopback(sr: int, args: argparse.Namespace) -> None:
    try:
        import sounddevice as sd
    except ImportError as exc:
        raise SystemExit(
            "--loopback richiede il pacchetto opzionale 'sounddevice' e VB-CABLE a 48 kHz. "
            "Installalo con: python -m pip install sounddevice. In alternativa usa "
            "'--generate-ref' e '--wav-pair'."
        ) from exc

    devices = list(sd.query_devices())
    out_idx = next(
        (i for i, d in enumerate(devices) if "CABLE Input" in str(d.get("name", "")) and d.get("max_output_channels", 0) > 0),
        None,
    )
    in_idx = next(
        (i for i, d in enumerate(devices) if "CABLE Output" in str(d.get("name", "")) and d.get("max_input_channels", 0) > 0),
        None,
    )
    if out_idx is None or in_idx is None:
        raise SystemExit("Dispositivi VB-CABLE non trovati (servono 'CABLE Input' e 'CABLE Output').")

    out_info = devices[out_idx]
    in_info = devices[in_idx]
    if (
        int(round(float(out_info.get("default_samplerate", 0)))) != sr
        or int(round(float(in_info.get("default_samplerate", 0)))) != sr
    ):
        raise SystemExit(
            f"VB-CABLE deve essere configurato a {sr} Hz su entrambi gli endpoint "
            f"(trovati: CABLE Input={out_info.get('default_samplerate')}, "
            f"CABLE Output={in_info.get('default_samplerate')})."
        )

    ref, starts = make_reference(sr, args.pulses, args.period_ms)
    rec = np.zeros(len(ref), dtype=np.float32)
    pos = {"read": 0, "write": 0}

    def callback(indata, outdata, frames, _time, status):
        if status:
            print(f"audio status: {status}", file=sys.stderr)
        r0 = pos["read"]
        r1 = min(len(rec), r0 + frames)
        if r1 > r0:
            rec[r0:r1] = indata[: r1 - r0, 0]
        pos["read"] = min(len(rec), r0 + frames)
        w0 = pos["write"]
        w1 = min(len(ref), w0 + frames)
        if w1 > w0:
            outdata[: w1 - w0, 0] = ref[w0:w1]
        if w1 - w0 < frames:
            outdata[w1 - w0 :, 0] = 0.0
        pos["write"] = min(len(ref), w0 + frames)

    try:
        with sd.Stream(
            device=(in_idx, out_idx),
            samplerate=sr,
            channels=1,
            dtype="float32",
            callback=callback,
        ):
            while pos["write"] < len(ref) and pos["read"] < len(ref):
                sd.sleep(20)
            sd.sleep(200)
    except Exception as exc:
        raise SystemExit(f"Loopback WASAPI fallito: {exc}") from exc

    result = analyze_pair(ref, rec, sr, starts)
    result["mode"] = "loopback"
    print(json.dumps(result, indent=2))


def main() -> None:
    parser = argparse.ArgumentParser(description="Misura latenza end-to-end Voce via correlazione su impulsi.")
    parser.add_argument("--wav-pair", nargs=2, metavar=("REF", "REC"), help="Analizza coppia di file WAV con clock comune.")
    parser.add_argument("--pulses", type=int, default=100, help="Numero impulsi attesi (default 100).")
    parser.add_argument("--period-ms", type=int, default=350, help="Intervallo tra impulsi in ms (default 350).")
    parser.add_argument("--generate-ref", metavar="OUT_WAV", help="Genera file WAV di riferimento con 100 impulsi.")
    parser.add_argument(
        "--loopback",
        action="store_true",
        help="Misura il loopback WASAPI PC -> VB-CABLE (richiede sounddevice e CABLE a 48 kHz).",
    )
    args = parser.parse_args()

    if sum(bool(x) for x in (args.generate_ref, args.wav_pair, args.loopback)) > 1:
        parser.error("Scegli una sola modalita': --generate-ref, --wav-pair oppure --loopback.")

    sr = 48000
    if args.loopback:
        run_loopback(sr, args)
        return

    if args.generate_ref:
        buf, _ = make_reference(sr, args.pulses, args.period_ms)
        sf.write(args.generate_ref, buf, sr, subtype="PCM_16")
        print(f"Generato {args.generate_ref} ({len(buf)/sr:.1f} s, {args.pulses} impulsi)")
        return

    if args.wav_pair:
        ref, sr_ref = sf.read(args.wav_pair[0], dtype="float32")
        rec, sr_rec = sf.read(args.wav_pair[1], dtype="float32")
        if ref.ndim > 1:
            ref = ref[:, 0]
        if rec.ndim > 1:
            rec = rec[:, 0]
        assert sr_ref == sr_rec, "I due file devono avere lo stesso sample rate"
        # Individua gli onset in ref
        tpl = make_chirp(sr_ref)
        corr_ref = sps.correlate(ref, tpl, mode="valid", method="fft")
        peaks, _ = sps.find_peaks(
            np.abs(corr_ref),
            distance=int(sr_ref * 0.2),
            prominence=float(np.max(np.abs(corr_ref)) * 0.4),
        )
        result = analyze_pair(ref, rec, sr_ref, [int(p) for p in peaks[: args.pulses]])
        print(json.dumps(result, indent=2))
        return

    parser.print_help()


if __name__ == "__main__":
    main()
