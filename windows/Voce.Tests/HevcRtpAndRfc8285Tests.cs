// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Transport;
using Voce.Video;
using Xunit;

namespace Voce.Tests;

public class HevcRtpAndRfc8285Tests
{
    [Fact]
    public void RtpPacket_Rfc8285CaptureNsExtension_RoundTrips()
    {
        const long expectedNs = 987_654_321_123_456L;
        byte[] hdr = RtpPacket.WriteHeaderWithCaptureNs(42, 48000, 0x11223344, expectedNs, marker: true, payloadType: RtpPacket.PayloadTypeOpus);
        Assert.Equal(28, hdr.Length);
        Assert.True(RtpPacket.TryParseHeader(hdr, out var parsed));
        Assert.Equal(RtpPacket.PayloadTypeOpus, parsed.PayloadType);
        Assert.True(parsed.Marker);
        Assert.Equal((ushort)42, parsed.SequenceNumber);
        Assert.Equal(48000u, parsed.Timestamp);
        Assert.Equal(0x11223344u, parsed.Ssrc);
        Assert.Equal(28, parsed.HeaderLength);
        Assert.Equal(expectedNs, parsed.CaptureNs);
    }

    [Fact]
    public void HevcRtpDepacketizer_ReassemblesSingleNalAndFragmentedFu()
    {
        var dep = new HevcRtpDepacketizer();

        // Single NAL (SPS type 33 -> h0 = 33 << 1 = 0x42, h1 = 0x01)
        byte[] sps = [0x42, 0x01, 0xAA, 0xBB];
        Assert.Null(dep.ProcessPacket(10, 90000, marker: false, captureNs: 555L, sps));

        // FU (type 49 -> h0 = 49 << 1 = 0x62, h1 = 0x01) carrying IDR (type 19)
        byte[] fuStart = [0x62, 0x01, 0x80 | 19, 1, 2, 3];
        byte[] fuEnd = [0x62, 0x01, 0x40 | 19, 4, 5, 6];
        Assert.Null(dep.ProcessPacket(11, 90000, marker: false, captureNs: 555L, fuStart));
        var au = dep.ProcessPacket(12, 90000, marker: true, captureNs: 555L, fuEnd);

        Assert.NotNull(au);
        Assert.True(au!.IsKeyFrame);
        Assert.Equal(555L, au.CaptureNs);
        byte[] expectedIdr = [0x26, 0x01, 1, 2, 3, 4, 5, 6];
        Assert.Equal(4 + sps.Length + 4 + expectedIdr.Length, au.AnnexBBytes.Length);
        Assert.True(au.AnnexBBytes.AsSpan(4, sps.Length).SequenceEqual(sps));
        Assert.True(au.AnnexBBytes.AsSpan(4 + sps.Length + 4, expectedIdr.Length).SequenceEqual(expectedIdr));
    }

    [Fact]
    public void HevcRtpDepacketizer_DetectsGapAcrossAu_AndDiscardsNonIdrUntilIdr()
    {
        var dep = new HevcRtpDepacketizer();
        byte[] idr = [0x26, 0x01, 1, 2, 3]; // IDR type 19
        byte[] pFrame = [0x02, 0x01, 4, 5, 6]; // TRAIL_R type 1

        Assert.NotNull(dep.ProcessPacket(10, 90000, marker: true, captureNs: 100L, idr));
        Assert.False(dep.NeedsIdr);

        // Simuliamo perdita del pacchetto 11 e arrivo di 12 (attesa breve nel reorder buffer) poi 22 (oltre finestra 8 -> gap confermato!)
        Assert.Null(dep.ProcessPacket(12, 91500, marker: true, captureNs: 200L, pFrame));
        Assert.Null(dep.ProcessPacket(22, 93000, marker: true, captureNs: 300L, pFrame));
        Assert.True(dep.SeqGaps >= 1);
        Assert.True(dep.NeedsIdr);
        Assert.True(dep.IsDiscardingUntilIdr);

        // Altro P-frame consecutivo: deve essere scartato fino all'arrivo di un IDR integro
        Assert.Null(dep.ProcessPacket(23, 94500, marker: true, captureNs: 350L, pFrame));
        Assert.Equal(2, dep.DiscardedUntilIdr);

        // Arrivo IDR integro -> sblocca la pipeline
        var recovered = dep.ProcessPacket(24, 96000, marker: true, captureNs: 400L, idr);
        Assert.NotNull(recovered);
        Assert.True(recovered!.IsKeyFrame);
        Assert.False(dep.NeedsIdr);
        Assert.False(dep.IsDiscardingUntilIdr);
    }

    [Fact]
    public void HevcRtpDepacketizer_HandlesWrap65535To0_Duplicates_AndOutOfOrder()
    {
        var dep = new HevcRtpDepacketizer();
        byte[] idr = [0x26, 0x01, 1, 2, 3];
        byte[] p1 = [0x02, 0x01, 10, 11];
        byte[] p2 = [0x02, 0x01, 12, 13];

        Assert.NotNull(dep.ProcessPacket(65534, 90000, marker: true, captureNs: 1L, idr));
        // Duplicato
        Assert.Null(dep.ProcessPacket(65534, 90000, marker: true, captureNs: 1L, idr));
        Assert.Equal(1, dep.DuplicatesDropped);

        // Fuori ordine attraverso wrap 65535 -> 0
        Assert.Null(dep.ProcessPacket(0, 91500, marker: true, captureNs: 2L, p2));
        var au = dep.ProcessPacket(65535, 91500, marker: false, captureNs: 2L, p1);
        Assert.NotNull(au);
        Assert.Equal(1, dep.OutOfOrderRecovered);
        Assert.Equal(0, dep.SeqGaps);
    }

    [Fact]
    public void HevcRtpDepacketizer_RejectsInvalidFuTransitions()
    {
        var dep = new HevcRtpDepacketizer();
        byte[] fuStartIdr = [0x62, 0x01, 0x80 | 19, 1, 2, 3];
        byte[] fuStartOther = [0x62, 0x01, 0x80 | 1, 4, 5, 6];
        byte[] fuContWrongType = [0x62, 0x01, 0x40 | 1, 7, 8, 9];
        byte[] singleNal = [0x02, 0x01, 1, 2];

        // Start duplicato senza End
        Assert.Null(dep.ProcessPacket(1, 90000, marker: false, captureNs: 1L, fuStartIdr));
        Assert.Null(dep.ProcessPacket(2, 90000, marker: true, captureNs: 1L, fuStartOther));
        Assert.Equal(1, dep.IncompleteAccessUnitsDropped);
        Assert.True(dep.NeedsIdr);

        // Cambio origType in mezzo alla FU
        Assert.Null(dep.ProcessPacket(3, 91500, marker: false, captureNs: 2L, fuStartIdr));
        Assert.Null(dep.ProcessPacket(4, 91500, marker: true, captureNs: 2L, fuContWrongType));
        Assert.Equal(2, dep.IncompleteAccessUnitsDropped);

        // Single NAL durante FU aperta
        Assert.Null(dep.ProcessPacket(5, 93000, marker: false, captureNs: 3L, fuStartIdr));
        Assert.Null(dep.ProcessPacket(6, 93000, marker: true, captureNs: 3L, singleNal));
        Assert.Equal(3, dep.IncompleteAccessUnitsDropped);
    }

    [Fact]
    public void LibSwScaleConverter_WhenAvailable_MatchesManagedConversion()
    {
        using var sw = new LibSwScaleConverter();
        if (!sw.IsAvailable) return; // Non fallisce su macchine senza OBS Studio

        int w = 64, h = 64;
        byte[] nv12 = new byte[w * h * 3 / 2];
        Array.Fill(nv12, (byte)160, 0, w * h);
        Array.Fill(nv12, (byte)128, w * h, w * h / 2);

        byte[] bgraSw = new byte[w * h * 4];
        byte[] bgraRef = new byte[w * h * 4];
        Assert.True(sw.TryConvertNv12ToBgra32(nv12, bgraSw, w, h));
        HevcHardwareDecoder.ConvertNv12ToBgra32Into(nv12, bgraRef, w, h);

        // Tolleranza minima per rounding / matrice BT.601 vs BT.709 di default
        int maxDiff = 0;
        for (int i = 0; i < w * h * 4; i += 4)
        {
            maxDiff = Math.Max(maxDiff, Math.Abs(bgraSw[i] - bgraRef[i]));
            maxDiff = Math.Max(maxDiff, Math.Abs(bgraSw[i + 1] - bgraRef[i + 1]));
            maxDiff = Math.Max(maxDiff, Math.Abs(bgraSw[i + 2] - bgraRef[i + 2]));
        }
        Assert.InRange(maxDiff, 0, 12);
    }
}
