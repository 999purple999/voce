// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Audio;
using Voce.Color;
using Voce.Sync;
using Xunit;

namespace Voce.Tests;

public sealed class Rc13SteelSyncAndHwTests
{
    [Fact]
    public void JointAvScheduler_ThreeStreams_ConvergesAudioCameraAndScreenWithin5Ms()
    {
        var aligner = new AffineClockAligner();
        // Aligner identità con 12 scambi RTT 2 ms
        for (int i = 0; i < 12; i++)
        {
            long t = 1_000_000_000L + i * 100_000_000L;
            aligner.AddSample(new ClockSyncSample(t, t + 1_000_000L, t + 1_100_000L, t + 2_100_000L));
        }

        var sched = new JointAvScheduler(aligner);
        sched.Configure(VoceSessionMode.StudioAv, opusLookaheadSamples: 312, sampleRateHz: 48_000);
        sched.SetEndpointDelays(qaNs: 20_000_000L, qvNs: 8_333_333L, jitterMarginNs: 12_000_000L);

        // Simula 20 campioni: Audio veloce (15 ms), Schermo medio (40 ms), Camera lenta (85 ms)
        for (int i = 0; i < 20; i++)
        {
            long cap = 5_000_000_000L + i * 16_666_667L;
            sched.RecordAudioReady(cap, cap + 15_000_000L);
            sched.RecordScreenReady(cap, cap + 40_000_000L);
            sched.RecordVideoReady(cap, cap + 85_000_000L);
        }

        long testCap = 6_000_000_000L;
        long audioSend = sched.ComputeAudioSendTimePcNs(testCap);
        long camRelease = sched.ComputeCameraReleaseTimePcNs(testCap);
        long scrRelease = sched.ComputeScreenReleaseTimePcNs(testCap);

        // Al punto di presentazione effettivo (audio + qa + lookahead vs video + qv)
        long opusLaNs = (long)Math.Round(312 * 1_000_000_000.0 / 48_000);
        long audioPresent = audioSend + 20_000_000L + opusLaNs;
        long camPresent = camRelease + 8_333_333L;
        long scrPresent = scrRelease + 8_333_333L;

        Assert.InRange(Math.Abs(audioPresent - camPresent), 0, 5_000_000L);
        Assert.InRange(Math.Abs(camPresent - scrPresent), 0, 1_000_000L);

        // Il buffer audio desiderato deve poter superare i vecchi 40 ms per attendere la Camera!
        double desiredAudioBufMs = sched.ComputeDesiredAudioBufferMs();
        Assert.True(desiredAudioBufMs > 45.0, $"Atteso > 45 ms per sync con Camera 85 ms, ottenuto {desiredAudioBufMs:0.0} ms");

        // Asimmetria smoothing: dopo spike, la discesa è dolce (non crolla di colpo)
        double peakDelayMs = sched.GetSnapshot(testCap).CommonDelayNs / 1_000_000.0;
        for (int i = 0; i < 5; i++)
        {
            long cap = 7_000_000_000L + i * 16_666_667L;
            sched.RecordVideoReady(cap, cap + 20_000_000L);
        }
        double afterShortDropMs = sched.GetSnapshot(testCap).CommonDelayNs / 1_000_000.0;
        Assert.True(afterShortDropMs >= peakDelayMs * 0.90, $"Discesa troppo brusca: {peakDelayMs:0.0} -> {afterShortDropMs:0.0} ms");
    }

    [Fact]
    public void AdaptiveJitterBuffer_TracksSyncTargetUpAndDown_AndTriggersAudioNack()
    {
        var jb = new AdaptiveJitterBuffer(initialTargetMs: 10, autoAdapt: false);
        int nackCalls = 0;
        ushort missStart = 0, missEnd = 0;
        jb.MissingAudioRangeDetected = (s, e) =>
        {
            nackCalls++;
            missStart = s;
            missEnd = e;
        };

        // Sync target sale oltre 40 ms fino a ~120 ms
        for (int i = 0; i < 30; i++) jb.SetSyncedTargetBufferMs(120.0);
        Assert.True(jb.GetStats().TargetBufferMs > 100.0);

        // Sync target può anche scendere dolcemente verso 50 ms
        double prev = jb.GetStats().TargetBufferMs;
        for (int i = 0; i < 40; i++) jb.SetSyncedTargetBufferMs(50.0);
        double lowered = jb.GetStats().TargetBufferMs;
        Assert.True(lowered < prev, $"Attesa discesa target: {prev:0.0} -> {lowered:0.0}");

        // Push frame con gap 11..12 -> trigger Audio NACK
        short[] pcm = new short[AdaptiveJitterBuffer.FrameSamples];
        jb.PushPacket(10, 4800, pcm, captureNs: 123_456_789L);
        jb.PushPacket(13, 6240, pcm, captureNs: 153_456_789L);
        Assert.Equal(1, nackCalls);
        Assert.Equal((ushort)11, missStart);
        Assert.Equal((ushort)12, missEnd);
    }

    [Fact]
    public void SyncedVideoPlayoutQueue_ReleasesAtScheduledQpcAndMatchesNearestTimestamps()
    {
        using var pacer = new SyncedVideoPlayoutQueue();
        var tcs = new TaskCompletionSource<(long scrCap, long camCap, long relNs)>(TaskCreationOptions.RunContinuationsAsynchronously);
        pacer.OnCompositeReady = (scr, cam) => tcs.TrySetResult((scr.CaptureNs, cam.CaptureNs, QpcClock.NowNs()));

        int w = 64, h = 64;
        byte[] nv12 = new byte[w * h * 3 / 2];
        long nowNs = QpcClock.NowNs();
        long targetRelNs = nowNs + 25_000_000L; // +25 ms

        // Camera ha due candidati: uno lontano (100 ms), uno vicino (102 ms)
        pacer.EnqueueCamera(nv12, w, h, 1, captureNs: 100_000_000L, releasePcNs: targetRelNs);
        pacer.EnqueueCamera(nv12, w, h, 2, captureNs: 102_000_000L, releasePcNs: targetRelNs);
        pacer.EnqueueScreen(nv12, w, h, 10, captureNs: 102_500_000L, releasePcNs: targetRelNs);

        bool completed = tcs.Task.Wait(TimeSpan.FromSeconds(2));
        Assert.True(completed, "Il pacer sincronizzato non ha rilasciato la coppia Camera+Schermo.");
        var (scrCap, camCap, relNs) = tcs.Task.Result;
        Assert.Equal(102_500_000L, scrCap);
        Assert.Equal(102_000_000L, camCap); // ha scelto il frame Camera più vicino al timestamp dello Schermo!
        Assert.True(relNs >= targetRelNs - 3_000_000L, $"Rilascio troppo anticipato: delta={(relNs - targetRelNs) / 1e6:0.0} ms");
    }

    [Fact]
    public void GpuVideoCompositor_RotateScaleAndPipNv12_ProducesValidOutput()
    {
        GpuVideoCompositor? gpu = null;
        try
        {
            gpu = new GpuVideoCompositor(allowWarpFallback: true);
            int srcW = 320, srcH = 180;
            int dstW = 640, dstH = 360;
            byte[] src = new byte[srcW * srcH * 3 / 2];
            Array.Fill(src, (byte)180, 0, srcW * srcH);
            Array.Fill(src, (byte)140, srcW * srcH, srcW * srcH / 2);

            byte[] rotated = [];
            Assert.True(gpu.TryRotateAndFitNv12(src, srcW, srcH, 90, dstW, dstH, ref rotated));
            Assert.Equal(dstW * dstH * 3 / 2, rotated.Length);
            // Pillarboxing nero laterale (Y=16)
            Assert.Equal(16, rotated[10 * dstW + 4]);
            // Centro contenuto ruotato (Y=180)
            Assert.InRange(rotated[(dstH / 2) * dstW + (dstW / 2)], 175, 185);

            // Test PiP su GPU
            byte[] main = new byte[dstW * dstH * 3 / 2];
            Array.Fill(main, (byte)45, 0, dstW * dstH);
            Array.Fill(main, (byte)128, dstW * dstH, dstW * dstH / 2);
            byte[] pipOut = [];
            Assert.True(gpu.TryCompositePipNv12(main, dstW, dstH, src, srcW, srcH, ref pipOut, pipScale: 0.25, marginPx: 16));
            Assert.Equal(dstW * dstH * 3 / 2, pipOut.Length);
            Assert.InRange(pipOut[10 * dstW + 10], 43, 47);
            Assert.InRange(pipOut[(dstH - 40) * dstW + (dstW - 40)], 175, 185);
        }
        finally
        {
            gpu?.Dispose();
        }
    }
}
