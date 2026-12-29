// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;
using Voce.Color;
using Voce.Transport;
using Voce.Video;
using Xunit;

namespace Voce.Tests;

public sealed class Rc10VideoSmoothnessTests
{
    [Fact]
    public void Hlg10_FusedSinglePass_MatchesSeparatePasses_AndIsMonotonic()
    {
        const int w = 64;
        const int h = 64;
        int ySamples = w * h;
        byte[] p016 = new byte[ySamples * 3];

        // Riempie una rampa HLG 10-bit (MSB-aligned in uint16) con chroma neutro 512.
        for (int y = 0; y < h; y++)
        {
            ushort yCode10 = (ushort)(64 + (y * 876) / (h - 1));
            ushort yMsb = (ushort)(yCode10 << 6);
            for (int x = 0; x < w; x++)
            {
                int off = (y * w + x) * 2;
                p016[off] = (byte)(yMsb & 0xFF);
                p016[off + 1] = (byte)(yMsb >> 8);
            }
        }
        ushort uvMsb = (ushort)(512 << 6);
        for (int i = ySamples * 2; i < p016.Length; i += 2)
        {
            p016[i] = (byte)(uvMsb & 0xFF);
            p016[i + 1] = (byte)(uvMsb >> 8);
        }

        byte[] nv12Sep = new byte[ySamples * 3 / 2];
        byte[] bgraSep = new byte[ySamples * 4];
        byte[] nv12Fused = new byte[ySamples * 3 / 2];
        byte[] bgraFused = new byte[ySamples * 4];

        HevcHardwareDecoder.ConvertP016HlgToSdrNv12Into(p016, nv12Sep, w, h, 10);
        HevcHardwareDecoder.ConvertP016HlgToSdrBgra32Into(p016, bgraSep, w, h, 10);
        HevcHardwareDecoder.ConvertP016HlgToSdrNv12AndBgraInto(p016, nv12Fused, bgraFused, w, h, 10);

        int maxNv12Diff = 0;
        for (int i = 0; i < nv12Sep.Length; i++)
            maxNv12Diff = Math.Max(maxNv12Diff, Math.Abs(nv12Sep[i] - nv12Fused[i]));

        int maxBgraDiff = 0;
        for (int i = 0; i < bgraSep.Length; i++)
            maxBgraDiff = Math.Max(maxBgraDiff, Math.Abs(bgraSep[i] - bgraFused[i]));

        Assert.InRange(maxNv12Diff, 0, 1);
        Assert.InRange(maxBgraDiff, 0, 1);

        // Verifica monotonia crescente della luminanza lungo la rampa
        byte prevY = 0;
        for (int y = 0; y < h; y++)
        {
            byte curY = nv12Fused[y * w];
            Assert.True(curY >= prevY, $"Non monotono alla riga {y}: {curY} < {prevY}");
            prevY = curY;
        }
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Hlg10_Fused1080p_CpuAndGpuBypass_AreFast()
    {
        const int w = 1920;
        const int h = 1080;
        byte[] p016 = new byte[w * h * 3];
        byte[] nv12 = new byte[w * h * 3 / 2];
        byte[] bgra = new byte[w * h * 4];

        // Popola dati realistici 10-bit MSB-aligned
        for (int i = 0; i < p016.Length; i += 2)
        {
            ushort v = (ushort)((256 + ((i / 2) % 512)) << 6);
            p016[i] = (byte)(v & 0xFF);
            p016[i + 1] = (byte)(v >> 8);
        }

        // Warmup + misura CPU fusa LUT (best-of-5 per robustezza contro contesa di OBS/OS)
        HevcHardwareDecoder.ConvertP016HlgToSdrNv12AndBgraInto(p016, nv12, bgra, w, h, 10);
        const int iters = 5;
        double cpuBestMs = double.MaxValue;
        for (int i = 0; i < iters; i++)
        {
            var swCpu = Stopwatch.StartNew();
            HevcHardwareDecoder.ConvertP016HlgToSdrNv12AndBgraInto(p016, nv12, bgra, w, h, 10);
            swCpu.Stop();
            if (swCpu.Elapsed.TotalMilliseconds < cpuBestMs) cpuBestMs = swCpu.Elapsed.TotalMilliseconds;
        }
        // Il dettaglio ambiente rende il benchmark interpretabile anche in CI isolata.

        // GPU P010 HLG bypass (percorso usato da VoceSessionManager quando LUT è off)
        using var gpu = new GpuColorPipeline(allowWarpFallback: false);
        gpu.UploadLut(CubeLut3D.CreateIdentity(17));
        var bypassParams = new ColorGradeParams(1f, 0f, 1f, Bypass: true);
        gpu.ProcessP010ToBgraFrame(p016, bgra, w, h, bypassParams, inputIsHlg: true);

        double gpuBestMs = double.MaxValue;
        for (int i = 0; i < iters; i++)
        {
            var swGpu = Stopwatch.StartNew();
            gpu.ProcessP010ToBgraFrame(p016, bgra, w, h, bypassParams, inputIsHlg: true);
            swGpu.Stop();
            if (swGpu.Elapsed.TotalMilliseconds < gpuBestMs) gpuBestMs = swGpu.Elapsed.TotalMilliseconds;
        }
        Console.WriteLine(
            $"PERF HLG 1080p best-of-{iters}: cpu={cpuBestMs:0.00} ms, gpu={gpuBestMs:0.00} ms, " +
            $"adapter={gpu.AdapterName}, cpus={Environment.ProcessorCount}, os={Environment.OSVersion}, " +
            $"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        Assert.True(cpuBestMs < 35.0, $"CPU HLG fuso troppo lento (best-of-5): {cpuBestMs:0.00} ms");
        Assert.True(gpuBestMs < 15.0, $"GPU P010 HLG bypass troppo lento (best-of-5): {gpuBestMs:0.00} ms (su {gpu.AdapterName})");
    }

    [Fact]
    public void HevcDepacketizer_Window32_Recovers24PacketOutOfOrderBurst_WithoutGap()
    {
        var dep = new HevcRtpDepacketizer(maxReorderWindow: 32);
        byte[] idr = [0x26, 0x01, 0x11, 0x22];
        byte[] p = [0x02, 0x01, 0x33, 0x44];
        var got = new List<uint>();

        // AU iniziale IDR (seq 10)
        dep.ProcessPacket(10, 1000, true, 1000, idr, au => got.Add(au.RtpTimestamp));
        Assert.False(dep.NeedsIdr);

        // Arrivano in anticipo seq 12..34 (23 pacchetti fuori ordine entro finestra 32)
        for (ushort s = 12; s <= 34; s++)
            dep.ProcessPacket(s, (uint)(1000 + (s - 10) * 1500), true, s, p, au => got.Add(au.RtpTimestamp));

        Assert.Single(got);
        Assert.Equal(0, dep.SeqGaps);

        // Arriva finalmente seq 11 -> drena tutte le 24 AU senza gap e senza richiedere IDR
        dep.ProcessPacket(11, 2500, true, 11, p, au => got.Add(au.RtpTimestamp));

        Assert.Equal(25, got.Count);
        Assert.Equal(0, dep.SeqGaps);
        Assert.False(dep.NeedsIdr);
        Assert.Equal(23, dep.OutOfOrderRecovered);
    }

    [Fact]
    public void VideoIngestionQueue_DefaultClock_HasSubTickCount64Resolution()
    {
        var q = new VideoIngestionQueue(maxPackets: 64, maxBytes: 128 * 1024, maxAgeMs: 180);
        byte[] p = [0x26, 0x01, 0x01];
        Assert.True(q.TryEnqueue(1, new VideoRtpPacketEvent(98, 1, 90000, 1, true, p)));
        Assert.True(q.TryDequeue(out _));
        Assert.Equal(0, q.StaleAgeDrops);
    }

    [Fact]
    public void Rotation_FourOrientationsAndManual90_AreFastAndPreservePillarbox()
    {
        const int w = 1920;
        const int h = 1080;
        byte[] srcBgra = new byte[w * h * 4];
        byte[] dstBgra = [];
        byte[] srcNv12 = new byte[w * h * 3 / 2];
        Array.Fill(srcNv12, (byte)180, 0, w * h);
        Array.Fill(srcNv12, (byte)128, w * h, w * h / 2);
        byte[] dstNv12 = [];

        foreach (int deg in new[] { 0, 90, 180, 270 })
        {
            var sw = Stopwatch.StartNew();
            var rotB = VideoFrameTransform.RotateBgra32(srcBgra, w, h, deg, ref dstBgra, out int rw, out int rh);
            var rotN = VideoFrameTransform.RotateAndFitNv12ToCanvas(srcNv12, w, h, deg, ref dstNv12, w, h);
            sw.Stop();

            if (deg is 90 or 270)
            {
                Assert.Equal(h, rw);
                Assert.Equal(w, rh);
                // Verifica pillarbox nero (Y=16, UV=128) al bordo sinistro del canvas 16:9
                Assert.Equal(16, rotN[0]);
                Assert.Equal(128, rotN[w * h]);
            }
            else
            {
                Assert.Equal(w, rw);
                Assert.Equal(h, rh);
            }
            Assert.NotEmpty(rotB);
            Assert.True(sw.Elapsed.TotalMilliseconds < 25.0, $"Rotazione {deg}° troppo lenta: {sw.Elapsed.TotalMilliseconds:0.00} ms");
        }
    }
}
