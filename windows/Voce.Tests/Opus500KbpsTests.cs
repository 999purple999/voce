// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Audio;
using Xunit;
using Xunit.Abstractions;

namespace Voce.Tests;

public class Opus500KbpsTests
{
    private readonly ITestOutputHelper _output;

    public Opus500KbpsTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(1)] // Mono
    [InlineData(2)] // Stereo
    public void Opus500Kbps_Cbr10msFullband_RoundTripLookaheadAndMtu(int channels)
    {
        _output.WriteLine($"libopus version: {OpusNative.GetVersionString()} (channels={channels})");

        var cfg = new OpusConfig(
            SampleRateHz: 48_000,
            Channels: channels,
            BitrateBps: 500_000,
            FrameDurationMs: 10,
            Complexity: 10,
            UseCbr: true,
            UseDtx: false);

        using var enc = new OpusAudioEncoder(cfg);
        using var dec = new OpusAudioDecoder(cfg.SampleRateHz, cfg.Channels, cfg.FrameDurationMs);

        Assert.True(enc.LookaheadSamples > 0, "OPUS_GET_LOOKAHEAD deve essere > 0");
        // Limite interno effettivo verificato su libopus 1.5.2:
        // stereo supporta fino a 510 kbps (500.000 bps accettati esattamente);
        // mono e' limitato dal codec a 300.000 bps (300 kbps).
        int expectedBitrate = channels == 1 ? 300_000 : 500_000;
        int actualConfigured = enc.GetConfiguredBitrateBps();
        _output.WriteLine($"Configured bitrate reported by libopus: {actualConfigured} bps (requested 500000 bps)");
        Assert.Equal(expectedBitrate, actualConfigured);

        int samplesPerFrame = cfg.FrameSizePerChannel * channels;
        float[] pcmIn = new float[samplesPerFrame];
        float[] pcmOut = new float[samplesPerFrame];
        byte[] packet = new byte[1275];

        double sumBytes = 0;
        int frames = 20;
        double lastRms = 0;

        for (int f = 0; f < frames; f++)
        {
            for (int i = 0; i < cfg.FrameSizePerChannel; i++)
            {
                double t = (f * cfg.FrameSizePerChannel + i) / 48_000.0;
                float sL = (float)(0.5 * Math.Sin(2.0 * Math.PI * 1000.0 * t));
                if (channels == 1)
                {
                    pcmIn[i] = sL;
                }
                else
                {
                    float sR = (float)(0.5 * Math.Sin(2.0 * Math.PI * 1500.0 * t));
                    pcmIn[i * 2] = sL;
                    pcmIn[i * 2 + 1] = sR;
                }
            }

            int encodedLen = enc.EncodeFloat(pcmIn, packet);
            sumBytes += encodedLen;

            // Compatibilità MTU (IPv4 20 + UDP 8 + RTP 12 + ext 12 + SRTP tag 16 = 68 B overhead -> < 1200 B)
            Assert.True(encodedLen + 68 <= 1200, $"Pacchetto Opus troppo grande per MTU: {encodedLen} B");

            int decodedSamples = dec.DecodeFloat(packet.AsSpan(0, encodedLen), pcmOut);
            Assert.Equal(cfg.FrameSizePerChannel, decodedSamples);

            double sq = 0;
            for (int i = 0; i < samplesPerFrame; i++) sq += pcmOut[i] * pcmOut[i];
            lastRms = Math.Sqrt(sq / samplesPerFrame);
        }

        double avgBytes = sumBytes / frames;
        double avgKbps = (avgBytes * 8.0) / 0.010 / 1000.0;
        _output.WriteLine($"ch={channels}: lookahead={enc.LookaheadSamples} samples ({enc.LookaheadMs:F2} ms), avgBytes={avgBytes:F1} B/frame, effective={avgKbps:F2} kbps, encMs={enc.LastEncodeMs:F3}, decMs={dec.LastDecodeMs:F3}, lastRms={lastRms:F3}");

        // Con segnalazione audio piena ci aspettiamo segnale ricostruito non silenzioso
        Assert.True(lastRms > 0.2, $"Segnale decodificato troppo basso: {lastRms}");

        // Test PLC su pacchetto perso
        int plcSamples = dec.DecodeFloat(ReadOnlySpan<byte>.Empty, pcmOut);
        Assert.Equal(cfg.FrameSizePerChannel, plcSamples);
        Assert.Equal(1, dec.PlcPackets);
    }

    [Fact]
    public void OpusDualMono500Kbps_IntoJitterBuffer_PreservesMinus24DbfsToneLevel()
    {
        var cfg = new OpusConfig(48_000, Channels: 2, BitrateBps: 500_000, FrameDurationMs: 10, Complexity: 10, UseCbr: true, UseDtx: false);
        using var enc = new OpusAudioEncoder(cfg);
        using var dec = new OpusAudioDecoder(48_000, 2, 10);
        var jb = new AdaptiveJitterBuffer(initialTargetMs: 10, autoAdapt: false);

        float gain = MathF.Pow(10f, -24f / 20f);
        float[] inStereo = new float[480 * 2];
        float[] outStereo = new float[480 * 2];
        float[] outMono = new float[480];
        byte[] pkt = new byte[1275];

        for (int f = 0; f < 15; f++)
        {
            for (int i = 0; i < 480; i++)
            {
                double t = (f * 480 + i) / 48_000.0;
                float s = (float)(Math.Sin(2.0 * Math.PI * 440.0 * t) * gain);
                inStereo[i * 2] = s;
                inStereo[i * 2 + 1] = s;
            }
            int len = enc.EncodeFloat(inStereo, pkt);
            int decoded = dec.DecodeFloat(pkt.AsSpan(0, len), outStereo);
            Assert.Equal(480, decoded);
            for (int i = 0; i < 480; i++) outMono[i] = 0.5f * (outStereo[i * 2] + outStereo[i * 2 + 1]);
            jb.PushFloatFrame((ushort)f, (uint)(f * 480), outMono, marker: f == 0);
        }

        float[] readBuf = new float[480];
        AudioMeterSnapshot lastMeter = AudioMeterSnapshot.Silent;
        for (int f = 0; f < 10; f++)
        {
            jb.ReadFrame(readBuf);
            lastMeter = AudioMeterSnapshot.Compute(readBuf);
        }
        _output.WriteLine($"Opus->JB 440 Hz @ -24 dBFS: RMS={lastMeter.RmsDbfs:F2} dBFS, Peak={lastMeter.PeakDbfs:F2} dBFS");
        Assert.InRange(lastMeter.RmsDbfs, -28.5f, -25.5f);
        Assert.InRange(lastMeter.PeakDbfs, -25.5f, -22.5f);
    }
}
