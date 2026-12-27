// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Sync;
using Xunit;

namespace Voce.Tests;

public class AvSyncStressTests
{
    [Fact]
    public void AffineClockAligner_ConvergesUnder100PpmDriftAndJitter()
    {
        var aligner = new AffineClockAligner();
        long pcBase = 10_000_000_000L;
        long phoneOffset = 500_000_000L;
        double trueSlope = 1.0001; // +100 ppm
        var rng = new Random(123);

        for (int i = 0; i < 20; i++)
        {
            long pcSend = pcBase + i * 500_000_000L;
            long oneWay = 2_000_000L + rng.Next(0, 800_000);
            long phoneRecv = pcSend + phoneOffset + (long)((pcSend - pcBase) * (trueSlope - 1.0)) + oneWay;
            long phoneSend = phoneRecv + 200_000L;
            long pcRecv = pcSend + 2 * oneWay + 200_000L;
            aligner.AddSample(new ClockSyncSample(pcSend, phoneRecv, phoneSend, pcRecv));
        }

        Assert.True(aligner.IsInitialized);
        Assert.True(aligner.LastMinRttNs < 6_000_000L);
    }

    [Fact]
    public void JointScheduler_IntegratesOpusLookaheadOnce_AndClearsOnStop()
    {
        var aligner = new AffineClockAligner();
        var sched = new JointAvScheduler(aligner);
        // 156 campioni lookahead Opus @ 48 kHz = 3.25 ms
        sched.Configure(VoceSessionMode.StudioAv, opusLookaheadSamples: 156, sampleRateHz: 48_000);
        sched.SetEndpointDelays(qaNs: 10_000_000L, qvNs: 8_000_000L, jitterMarginNs: 10_000_000L);

        sched.RecordAudioReady(0, 18_000_000L);
        sched.RecordVideoReady(0, 42_000_000L);

        var snap = sched.GetSnapshot(50_000_000L);
        Assert.True(snap.OpusLookaheadNs >= 3_200_000L && snap.OpusLookaheadNs <= 3_300_000L);
        Assert.False(snap.VideoSignalLost);

        // Oltre 250 ms senza video -> VideoSignalLost
        var snapLost = sched.GetSnapshot(400_000_000L);
        Assert.True(snapLost.VideoSignalLost);

        // Solo Microfono rimuove budget video
        sched.Configure(VoceSessionMode.SoloMicrofono, opusLookaheadSamples: 156, sampleRateHz: 48_000);
        var snapMic = sched.GetSnapshot(400_000_000L);
        Assert.Equal(0L, snapMic.BudgetVideoNs);
        Assert.False(snapMic.VideoSignalLost);

        sched.ResetOnStop();
        var snapStop = sched.GetSnapshot(500_000_000L);
        Assert.Equal(0L, snapStop.VideoRepeatsCount);
    }

    [Fact]
    public void FractionalResampler_ClampsTo200PpmAndRunsSmoothly()
    {
        var rs = new FractionalResampler();
        rs.SetDriftPpm(999.0);
        Assert.Equal(200.0, rs.CurrentPpm);

        float[] inp = new float[480];
        float[] outp = new float[480];
        for (int i = 0; i < inp.Length; i++) inp[i] = MathF.Sin(2f * MathF.PI * 440f * i / 48000f);
        int written = rs.ProcessMono(inp, outp);
        Assert.True(written >= 475);
    }
}
