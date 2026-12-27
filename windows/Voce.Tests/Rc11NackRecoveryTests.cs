// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Transport;
using Xunit;

namespace Voce.Tests;

public sealed class Rc11NackRecoveryTests
{
    private static void AddRange(HashSet<int> missing, ushort start, ushort end)
    {
        int s = start;
        while (true)
        {
            missing.Add(s);
            if (s == end) break;
            s = (s + 1) & 0xFFFF;
        }
    }

    [Fact]
    public void HevcDepacketizer_NacksLargeGapAfterGrace_RetriesAndRecoversWithoutIdr()
    {
        long now = 1000;
        var dep = new HevcRtpDepacketizer(
            maxReorderWindow: 1024, reorderTimeoutMs: 300, clockMsProvider: () => now,
            nackDelayMs: 10, nackRetryMs: 30);
        var missing = new HashSet<int>();
        int nackEvents = 0;
        dep.MissingRangeDetected = (start, end) =>
        {
            nackEvents++;
            AddRange(missing, start, end);
        };
        var got = new List<uint>();
        byte[] idr = [0x26, 0x01, 0x11, 0x22];
        byte[] p = [0x02, 0x01, 0x33, 0x44];

        dep.ProcessPacket(10, 1000, true, 1000, idr, au => got.Add(au.RtpTimestamp));
        Assert.Single(got);
        Assert.False(dep.NeedsIdr);

        // Arriva in ritardo il futuro 171..190 (dopo un blackout di 160 pacchetti 11..170).
        for (ushort seq = 171; seq <= 190; seq++)
            dep.ProcessPacket(seq, seq, true, seq, p, au => got.Add(au.RtpTimestamp));

        // Il NACK non parte subito: rispetta la grazia di riordino Wi-Fi.
        Assert.Empty(missing);
        Assert.Equal(0, nackEvents);
        Assert.Equal(0, dep.SeqGaps);
        Assert.False(dep.NeedsIdr);
        Assert.Equal(20, dep.PendingReorderCount);

        now += 10;
        dep.FlushDueNacks();
        Assert.Equal(160, missing.Count);
        Assert.Contains(11, missing);
        Assert.Contains(170, missing);
        Assert.DoesNotContain(171, missing);
        Assert.Equal(1, nackEvents);

        // Nessun nuovo NACK prima dell'intervallo di retry.
        dep.FlushDueNacks();
        Assert.Equal(1, nackEvents);

        // Dopo nackRetryMs il NACK viene ritentato.
        now += 30;
        dep.FlushDueNacks();
        Assert.Equal(2, nackEvents);

        now += 50; // entro il timeout di riordino/NACK (90 ms totali)
        for (ushort seq = 11; seq <= 170; seq++)
            dep.ProcessPacket(seq, seq, true, seq, p, au => got.Add(au.RtpTimestamp));

        Assert.Equal(181, got.Count);
        Assert.Equal(0, dep.SeqGaps);
        Assert.Equal(0, dep.ReorderTimeouts);
        Assert.False(dep.NeedsIdr);
        Assert.False(dep.HasPendingReorder);
        Assert.Equal(20, dep.OutOfOrderRecovered);
        Assert.Equal(1000u, got[0]);
        Assert.Equal(11u, got[1]);
        Assert.Equal(170u, got[160]);
        Assert.Equal(171u, got[161]);
        Assert.Equal(190u, got[180]);
    }

    [Fact]
    public void HevcDepacketizer_NackRangeAcrossSequenceWrap_IsDetectedAndRecovered()
    {
        long now = 2000;
        var dep = new HevcRtpDepacketizer(
            maxReorderWindow: 1024, reorderTimeoutMs: 300, clockMsProvider: () => now,
            nackDelayMs: 10, nackRetryMs: 30);
        var missing = new HashSet<int>();
        dep.MissingRangeDetected = (start, end) => AddRange(missing, start, end);
        var got = new List<uint>();
        byte[] idr = [0x26, 0x01, 0x11, 0x22];
        byte[] p = [0x02, 0x01, 0x33, 0x44];

        dep.ProcessPacket(65534, 100, true, 1, idr, au => got.Add(au.RtpTimestamp));
        // Persi 65535, 0, 1; arriva 2.
        dep.ProcessPacket(2, 200, true, 2, p, au => got.Add(au.RtpTimestamp));
        now += 10;
        dep.FlushDueNacks();
        Assert.Equal(3, missing.Count);
        Assert.Contains(65535, missing);
        Assert.Contains(0, missing);
        Assert.Contains(1, missing);

        foreach (ushort seq in new ushort[] { 65535, 0, 1 })
            dep.ProcessPacket(seq, (uint)(100 + seq), true, seq, p, au => got.Add(au.RtpTimestamp));
        dep.ProcessPacket(3, 300, true, 3, p, au => got.Add(au.RtpTimestamp));
        dep.ProcessPacket(4, 400, true, 4, p, au => got.Add(au.RtpTimestamp));

        Assert.Equal(7, got.Count);
        Assert.Equal(0, dep.SeqGaps);
        Assert.False(dep.NeedsIdr);
        Assert.False(dep.HasPendingReorder);
    }

    [Fact]
    public void HevcDepacketizer_WhenNackFails_TimeoutConfirmsGapAndRequiresIdr()
    {
        long now = 3000;
        var dep = new HevcRtpDepacketizer(
            maxReorderWindow: 1024, reorderTimeoutMs: 300, clockMsProvider: () => now,
            nackDelayMs: 10, nackRetryMs: 30);
        var missing = new HashSet<int>();
        dep.MissingRangeDetected = (start, end) => AddRange(missing, start, end);
        byte[] idr = [0x26, 0x01, 0x11, 0x22];
        byte[] p = [0x02, 0x01, 0x33, 0x44];
        var got = new List<uint>();

        dep.ProcessPacket(10, 1000u, true, 1, idr, au => got.Add(au.RtpTimestamp));
        dep.ProcessPacket(200, 2000u, true, 2, p, au => got.Add(au.RtpTimestamp));

        now += 301;
        dep.FlushExpiredReorder(au => got.Add(au.RtpTimestamp));

        Assert.Single(got);
        Assert.NotEmpty(missing);
        Assert.Equal(1, dep.SeqGaps);
        Assert.Equal(1, dep.ReorderTimeouts);
        Assert.True(dep.NeedsIdr);
        Assert.True(dep.IsDiscardingUntilIdr);
        Assert.False(dep.HasPendingReorder);
    }

    [Fact]
    public void SrtpExtendedReplayWindow_WithDepacketizerNack_RecoversDroppedBurstEndToEnd()
    {
        byte[] key = new byte[SrtpAesGcmCipher.KeyLen];
        byte[] salt = new byte[SrtpAesGcmCipher.SaltLen];
        for (int i = 0; i < key.Length; i++) key[i] = (byte)(i + 1);
        for (int i = 0; i < salt.Length; i++) salt[i] = (byte)(0xA0 + i);
        var tx = new SrtpAesGcmCipher(key, salt);
        var rx = new SrtpAesGcmCipher(key, salt, replayWindowBits: 2048);
        try
        {
            long now = 5000;
            var dep = new HevcRtpDepacketizer(
                maxReorderWindow: 1024, reorderTimeoutMs: 300, clockMsProvider: () => now,
                nackDelayMs: 18, nackRetryMs: 45);
            var missing = new HashSet<ushort>();
            dep.MissingRangeDetected = (start, end) =>
            {
                ushort s = start;
                while (true) { missing.Add(s); if (s == end) break; s = unchecked((ushort)(s + 1)); }
            };
            var got = new List<uint>();
            byte[] idr = [0x26, 0x01, 0x11, 0x22];
            byte[] p = [0x02, 0x01, 0x33, 0x44];
            var protectedPackets = new Dictionary<ushort, byte[]>();
            var header = new byte[RtpPacket.HeaderSize];
            for (ushort seq = 0; seq <= 200; seq++)
            {
                RtpPacket.WriteHeader(header, seq, (uint)(seq + 1) * 1500u, 0x12345678, marker: true, payloadType: 98);
                protectedPackets[seq] = tx.Protect(header, seq == 0 ? idr : p, 0);
            }

            void Deliver(ushort seq)
            {
                Assert.True(rx.TryUnprotect(protectedPackets[seq], out var hdr, out var plain));
                dep.ProcessPacket(seq, hdr.Timestamp, hdr.Marker, seq, plain, au => got.Add(au.RtpTimestamp));
            }

            Deliver(0);
            for (ushort seq = 1; seq <= 200; seq++)
            {
                if (seq is >= 50 and <= 150) continue; // burst di 101 pacchetti perso
                Deliver(seq);
            }
            Assert.Equal(0, dep.SeqGaps);
            Assert.Empty(missing);
            now += 18;
            dep.FlushDueNacks();
            Assert.Equal(101, missing.Count);

            // Simula ritrasmissione NACK dopo che il ricevitore SRTP ha gia' accettato seq 151..200.
            for (ushort seq = 50; seq <= 150; seq++)
                Deliver(seq);

            Assert.Equal(201, got.Count);
            Assert.Equal(0, dep.SeqGaps);
            Assert.Equal(0, dep.ReorderTimeouts);
            Assert.False(dep.NeedsIdr);
            Assert.False(dep.HasPendingReorder);
            Assert.Equal(50, dep.OutOfOrderRecovered);
        }
        finally
        {
            tx.ClearKeys();
            rx.ClearKeys();
        }
    }

    [Fact]
    public void SrtpAesGcmCipher_ExtendedVideoReplayWindow_AcceptsNackOutOfOrderAndRejectsReplay()
    {
        byte[] key = new byte[SrtpAesGcmCipher.KeyLen];
        byte[] salt = new byte[SrtpAesGcmCipher.SaltLen];
        for (int i = 0; i < key.Length; i++) key[i] = (byte)(i + 1);
        for (int i = 0; i < salt.Length; i++) salt[i] = (byte)(0xA0 + i);
        var tx = new SrtpAesGcmCipher(key, salt);
        var rx = new SrtpAesGcmCipher(key, salt, replayWindowBits: 2048);
        try
        {
            byte[] payload = new byte[1130];
            byte[] hdr = new byte[RtpPacket.HeaderSize];
            byte[] Protect(ushort seq)
            {
                RtpPacket.WriteHeader(hdr, sequenceNumber: seq, timestamp: seq, ssrc: 0x12345678, marker: false, payloadType: RtpPacket.PayloadTypeHevc);
                return tx.Protect(hdr, payload, 0);
            }

            byte[] p6000 = Protect(6000);
            byte[] p5800 = Protect(5800);
            byte[] p5000 = Protect(5000);
            byte[] p3900 = Protect(3900);

            Assert.True(rx.TryUnprotect(p6000, out _, out _));
            Assert.True(rx.TryUnprotect(p5800, out _, out _)); // diff 200: accettato con finestra 2048
            Assert.False(rx.TryUnprotect(p5800, out _, out _)); // replay rifiutato
            Assert.True(rx.TryUnprotect(p5000, out _, out _)); // diff 1000: accettato
            Assert.False(rx.TryUnprotect(p3900, out _, out _)); // diff 2100: fuori finestra
        }
        finally
        {
            tx.ClearKeys();
            rx.ClearKeys();
        }
    }
}
