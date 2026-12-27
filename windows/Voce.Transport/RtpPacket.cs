// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Buffers.Binary;

namespace Voce.Transport;

public readonly record struct RtpHeader(
    int Version,
    bool Marker,
    int PayloadType,
    ushort SequenceNumber,
    uint Timestamp,
    uint Ssrc,
    int HeaderLength = RtpPacket.HeaderSize,
    long CaptureNs = 0);

/// <summary>
/// Codifica/decodifica RTP v2 (RFC 3550 + estensione RFC 8285 1-byte captureNs):
/// - PT 111: OPUS 48 kHz (default)
/// - PT 97: APV 4:2:2 10-bit (header privato 32 byte)
/// - PT 98: HEVC Main 10 (RFC 7798 Single NAL / FU)
/// - PT 96: L16 mono 48 kHz (solo diagnostica esplicita)
/// </summary>
public static class RtpPacket
{
    public const int HeaderSize = 12;
    public const int ExtCaptureNsSize = 16;
    public const int FrameSamples = 480;
    public const int PayloadSize = FrameSamples * 2; // 960 byte (solo L16 diagnostico)
    public const int PacketSize = HeaderSize + PayloadSize;
    public const int PayloadTypeL16 = 96;
    public const int PayloadTypeApv = 97;
    public const int PayloadTypeHevc = 98;
    public const int PayloadTypeOpus = 111;
    public const ushort Rfc8285OneByteProfile = 0xBEDE;

    public static void WriteHeader(Span<byte> dst, ushort sequenceNumber, uint timestamp, uint ssrc, bool marker = false, int payloadType = PayloadTypeOpus)
    {
        dst[0] = 0x80; // V=2, P=0, X=0, CC=0
        dst[1] = (byte)((marker ? 0x80 : 0x00) | (payloadType & 0x7F));
        dst[2] = (byte)(sequenceNumber >> 8);
        dst[3] = (byte)(sequenceNumber & 0xFF);
        dst[4] = (byte)(timestamp >> 24);
        dst[5] = (byte)(timestamp >> 16);
        dst[6] = (byte)(timestamp >> 8);
        dst[7] = (byte)(timestamp & 0xFF);
        dst[8] = (byte)(ssrc >> 24);
        dst[9] = (byte)(ssrc >> 16);
        dst[10] = (byte)(ssrc >> 8);
        dst[11] = (byte)(ssrc & 0xFF);
    }

    public static byte[] WriteHeaderWithCaptureNs(ushort sequenceNumber, uint timestamp, uint ssrc, long captureNs, bool marker = false, int payloadType = PayloadTypeOpus)
    {
        byte[] dst = new byte[HeaderSize + ExtCaptureNsSize];
        WriteHeader(dst, sequenceNumber, timestamp, ssrc, marker, payloadType);
        dst[0] = 0x90; // V=2, P=0, X=1, CC=0
        dst[12] = 0xBE;
        dst[13] = 0xDE;
        dst[14] = 0x00;
        dst[15] = 0x03; // 3 words = 12 byte
        dst[16] = 0x17; // ID=1, L=7 (8 byte)
        BinaryPrimitives.WriteInt64BigEndian(dst.AsSpan(17, 8), captureNs);
        return dst;
    }

    public static bool TryParseHeader(ReadOnlySpan<byte> src, out RtpHeader header)
    {
        header = default;
        if (src.Length < HeaderSize) return false;
        int version = (src[0] >> 6) & 0x03;
        if (version != 2) return false;
        bool hasExt = (src[0] & 0x10) != 0;
        int cc = src[0] & 0x0F;
        bool marker = (src[1] & 0x80) != 0;
        int pt = src[1] & 0x7F;
        ushort seq = (ushort)((src[2] << 8) | src[3]);
        uint ts = ((uint)src[4] << 24) | ((uint)src[5] << 16) | ((uint)src[6] << 8) | src[7];
        uint ssrc = ((uint)src[8] << 24) | ((uint)src[9] << 16) | ((uint)src[10] << 8) | src[11];

        int hdrLen = HeaderSize + cc * 4;
        long capNs = 0;
        if (hasExt && src.Length >= hdrLen + 4)
        {
            ushort profile = BinaryPrimitives.ReadUInt16BigEndian(src.Slice(hdrLen, 2));
            ushort extWords = BinaryPrimitives.ReadUInt16BigEndian(src.Slice(hdrLen + 2, 2));
            int extBytes = extWords * 4;
            if (src.Length >= hdrLen + 4 + extBytes)
            {
                if (profile == Rfc8285OneByteProfile && extBytes >= 9)
                {
                    int p = hdrLen + 4;
                    int end = p + extBytes;
                    while (p < end)
                    {
                        byte b = src[p];
                        if (b == 0) { p++; continue; }
                        int id = (b >> 4) & 0x0F;
                        int len = (b & 0x0F) + 1;
                        if (id == 15 || p + 1 + len > end) break;
                        if (id == 1 && len == 8)
                        {
                            capNs = BinaryPrimitives.ReadInt64BigEndian(src.Slice(p + 1, 8));
                        }
                        p += 1 + len;
                    }
                }
                hdrLen += 4 + extBytes;
            }
        }

        header = new RtpHeader(version, marker, pt, seq, ts, ssrc, hdrLen, capNs);
        return true;
    }

    public static void WritePcmBigEndian(ReadOnlySpan<short> pcmSamples, Span<byte> dst)
    {
        for (int i = 0; i < pcmSamples.Length; i++)
        {
            short s = pcmSamples[i];
            dst[i * 2] = (byte)((s >> 8) & 0xFF);
            dst[i * 2 + 1] = (byte)(s & 0xFF);
        }
    }

    public static void ReadPcmBigEndian(ReadOnlySpan<byte> src, Span<short> dst)
    {
        for (int i = 0; i < dst.Length; i++)
        {
            dst[i] = (short)((src[i * 2] << 8) | src[i * 2 + 1]);
        }
    }
}
