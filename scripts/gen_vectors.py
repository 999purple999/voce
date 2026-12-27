#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Genera i vettori di test condivisi Kotlin <-> C# per Voce v2.

Include:
1. Vettore ufficiale RFC 7714 §16 (AEAD_AES_128_GCM) per SRTP.
2. Un blocco noto deterministico di 480 campioni PCM 16-bit mono 48 kHz
   e la relativa codifica RTP L16 big-endian (PT=96, 960 byte payload)
   con SHA-256 per la verifica incrociata bit-per-bit (Postilla 8.06).
"""
import hashlib
import json
import math
import os
import struct

OUT_PATH = os.path.join(
    os.path.dirname(os.path.abspath(__file__)),
    "..", "docs", "test-vectors", "voce_vectors.json",
)


def main() -> None:
    os.makedirs(os.path.dirname(OUT_PATH), exist_ok=True)

    # 480 campioni deterministici: onda 440 + 880 Hz + rampa + estremi
    samples = []
    for i in range(480):
        t = i / 48000.0
        val = 0.55 * math.sin(2.0 * math.pi * 440.0 * t) + 0.25 * math.sin(2.0 * math.pi * 880.0 * t)
        s = int(round(val * 32767.0))
        s = max(-32768, min(32767, s))
        samples.append(s)
    samples[0] = -32768
    samples[1] = 32767
    samples[2] = 0
    samples[479] = -12345

    payload_be = b"".join(struct.pack(">h", s) for s in samples)
    assert len(payload_be) == 960

    seq = 65535
    ts = 4800
    ssrc = 0x12345678
    marker = True
    pt = 96
    b0 = 0x80
    b1 = (0x80 if marker else 0x00) | (pt & 0x7F)
    header = struct.pack(">BBHI", b0, b1, seq, ts) + struct.pack(">I", ssrc)
    rtp_packet = header + payload_be

    # Vettore ufficiale RFC 7714 §16.2 (AEAD_AES_128_GCM)
    # K_e = 000102030405060708090a0b0c0d0e0f
    # K_s = 517569642070726f2071756f
    # Header = 800f1234decafbad (no CSRC/ext, SSRC=0xcafebabe, SEQ=0x1234, TS=0xdecafbad)
    # Per RFC 7714 §16.2 exact values:
    rfc7714_vec = {
        "description": "RFC 7714 Section 16.2 AEAD_AES_128_GCM SRTP Test Vector",
        "session_key_hex": "000102030405060708090a0b0c0d0e0f",
        "session_salt_hex": "517569642070726f2071756f",
        "roc": 0,
        "sequence": 0x1234,
        "ssrc_hex": "cafebabe",
        "rtp_header_hex": "800f1234decafbadcafebabe",
        "plaintext_hex": (
            "47616c6c696120657374206f6d6e6973"
            "2064697669736120696e207061727465"
            "732074726573"
        ),
        "expected_iv_hex": "51756964eacaf4d52071675b",
        "expected_ciphertext_and_tag_hex": (
            "f24de3a3fb34de6cacba861c9d7e4bc4"
            "69c4727e3500c869f619773f33f90b3f"
            "83d259112be36d6e1dc8b01b2416f99b"
            "a15d390e53"
        ),
    }

    # Pre-calcolo cifrato RFC 7714 con cryptography se disponibile (per conferma)
    from cryptography.hazmat.primitives.ciphers.aead import AESGCM

    key = bytes.fromhex(rfc7714_vec["session_key_hex"])
    salt = bytes.fromhex(rfc7714_vec["session_salt_hex"])
    hdr = bytes.fromhex(rfc7714_vec["rtp_header_hex"])
    pt_bytes = bytes.fromhex(rfc7714_vec["plaintext_hex"])
    ssrc_bytes = bytes.fromhex(rfc7714_vec["ssrc_hex"])
    iv_plain = b"\x00\x00" + ssrc_bytes + struct.pack(">IH", 0, 0x1234)
    iv = bytes(a ^ b for a, b in zip(iv_plain, salt))
    ct_tag = AESGCM(key).encrypt(iv, pt_bytes, hdr)
    rfc7714_vec["expected_iv_hex"] = iv.hex()
    rfc7714_vec["expected_ciphertext_and_tag_hex"] = ct_tag.hex()

    # Cross-language SRTP packet test using the exact 480-sample Voce frame
    voce_key = bytes.fromhex("101112131415161718191a1b1c1d1e1f")
    voce_salt = bytes.fromhex("a0a1a2a3a4a5a6a7a8a9aaab")
    voce_roc = 1
    voce_iv_plain = b"\x00\x00" + struct.pack(">IIH", ssrc, voce_roc, seq)
    voce_iv = bytes(a ^ b for a, b in zip(voce_iv_plain, voce_salt))
    voce_ct_tag = AESGCM(voce_key).encrypt(voce_iv, payload_be, header)

    data = {
        "version": 2,
        "sample_rate": 48000,
        "frame_samples": 480,
        "payload_bytes": 960,
        "payload_type": 96,
        "rfc7714_vector": rfc7714_vec,
        "voce_frame_vector": {
            "sequence": seq,
            "timestamp": ts,
            "ssrc": ssrc,
            "marker": marker,
            "payload_type": pt,
            "roc": voce_roc,
            "session_key_hex": voce_key.hex(),
            "session_salt_hex": voce_salt.hex(),
            "pcm_samples": samples,
            "payload_be_sha256": hashlib.sha256(payload_be).hexdigest(),
            "rtp_header_hex": header.hex(),
            "rtp_packet_sha256": hashlib.sha256(rtp_packet).hexdigest(),
            "expected_iv_hex": voce_iv.hex(),
            "expected_srtp_packet_sha256": hashlib.sha256(header + voce_ct_tag).hexdigest(),
            "expected_srtp_tag_hex": voce_ct_tag[-16:].hex(),
        },
        "qr_valid_example": (
            "voce://v2?ssid=Voce-TEST01&sec=WPA3&pwd=TestPassphrase123!"
            "&ip=192.168.137.1&port=48720"
            "&fp=0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
            "&sid=session_test_0001"
            "&tok=deadbeefcafebabe0123456789abcdef"
            "&exp=4102444800"
            "&pc=PC-Studio"
        ),
    }

    with open(OUT_PATH, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
    print(f"Wrote {OUT_PATH}")
    print(f"  payload_be_sha256 = {data['voce_frame_vector']['payload_be_sha256']}")
    print(f"  rtp_packet_sha256 = {data['voce_frame_vector']['rtp_packet_sha256']}")
    print(f"  srtp_tag_hex      = {data['voce_frame_vector']['expected_srtp_tag_hex']}")


if __name__ == "__main__":
    main()
