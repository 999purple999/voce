// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Numerics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Voce.Audio;
using Xunit;
using Xunit.Abstractions;

namespace Voce.Tests;

public sealed class VbCableAndAudioTests
{
    private readonly ITestOutputHelper _output;

    public VbCableAndAudioTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void AdaptiveJitterBuffer_HandlesWraparound_Duplicates_And_Loss()
    {
        var jb = new AdaptiveJitterBuffer(initialTargetMs: 10, autoAdapt: false);
        short[] frame = new short[AdaptiveJitterBuffer.FrameSamples];
        Array.Fill(frame, (short)1000);

        // Push 65534, 65535, duplicate 65535, skip 0 (loss), push 1
        jb.PushPacket(65534, 0, frame);
        jb.PushPacket(65535, 480, frame);
        jb.PushPacket(65535, 480, frame); // duplicate
        jb.PushPacket(1, 1440, frame);    // 0 missing -> loss

        float[] outBuf = new float[AdaptiveJitterBuffer.FrameSamples];
        jb.ReadFrame(outBuf); // 65534
        jb.ReadFrame(outBuf); // 65535
        jb.ReadFrame(outBuf); // PLC for 0
        jb.ReadFrame(outBuf); // 1

        var stats = jb.GetStats();
        Assert.Equal(3, stats.PacketsReceived);
        Assert.Equal(1, stats.PacketsDuplicate);
        Assert.Equal(1, stats.PacketsLost);
    }

    [Fact]
    public void AdaptiveJitterBuffer_MarkerClearsStaleFrames()
    {
        var jb = new AdaptiveJitterBuffer(initialTargetMs: 10, autoAdapt: false);
        short[] loud = new short[AdaptiveJitterBuffer.FrameSamples];
        Array.Fill(loud, (short)10000);
        short[] quiet = new short[AdaptiveJitterBuffer.FrameSamples];

        jb.PushPacket(1, 480, loud);
        jb.PushPacket(2, 960, loud);
        // Marker on packet 100 after unmute must discard stale loud frames
        jb.PushPacket(100, 48000, quiet, marker: true);

        float[] outBuf = new float[AdaptiveJitterBuffer.FrameSamples];
        jb.ReadFrame(outBuf);
        Assert.All(outBuf, s => Assert.Equal(0f, s));
    }

    [Fact]
    public void AudioMeterSnapshot_Minus24DbfsTone_MatchesExpected()
    {
        float amp = MathF.Pow(10f, -24f / 20f);
        float[] samples = new float[4800];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = amp * MathF.Sin(2f * MathF.PI * 440f * i / 48000f);

        var meter = AudioMeterSnapshot.Compute(samples);
        Assert.False(meter.Clipping);
        Assert.InRange(meter.PeakDbfs, -24.2f, -23.8f);
        Assert.InRange(meter.RmsDbfs, -27.3f, -26.8f);
    }

    [Fact]
    public void VbCable_LiveTestTone_Minus24Dbfs_ArrivesOnCableOutput_AndReturnsToSilence()
    {
        var endpoints = new AudioEndpointService();
        var cableIn = endpoints.FindPreferredVbCableInput();
        var cableOut = endpoints.FindPreferredVbCableOutput();

        Assert.NotNull(cableIn);
        Assert.NotNull(cableOut);
        _output.WriteLine($"Render:  {cableIn!.FriendlyName}");
        _output.WriteLine($"Capture: {cableOut!.FriendlyName}");

        using var enumerator = new MMDeviceEnumerator();
        using var capDevice = enumerator.GetDevice(cableOut.Id);
        using var capture = new WasapiCapture(capDevice);
        var capFmt = capture.WaveFormat;
        _output.WriteLine($"Capture MixFormat: {capFmt.SampleRate} Hz, {capFmt.Channels} ch, {capFmt.BitsPerSample} bit, {capFmt.Encoding}");

        var capturedMono = new List<float>(capFmt.SampleRate * 3);
        object listLock = new();
        capture.DataAvailable += (_, e) =>
        {
            lock (listLock)
            {
                if (capFmt.Encoding == WaveFormatEncoding.IeeeFloat && capFmt.BitsPerSample == 32)
                {
                    int frames = e.BytesRecorded / (4 * capFmt.Channels);
                    for (int f = 0; f < frames; f++)
                    {
                        float s = BitConverter.ToSingle(e.Buffer, f * 4 * capFmt.Channels);
                        capturedMono.Add(s);
                    }
                }
                else if (capFmt.BitsPerSample == 16)
                {
                    int frames = e.BytesRecorded / (2 * capFmt.Channels);
                    for (int f = 0; f < frames; f++)
                    {
                        short s = BitConverter.ToInt16(e.Buffer, f * 2 * capFmt.Channels);
                        capturedMono.Add(s / 32768f);
                    }
                }
            }
        };

        var jb = new AdaptiveJitterBuffer(initialTargetMs: 10, autoAdapt: false);
        using var output = new WasapiCableOutput(jb);
        output.Start(cableIn.Id);
        _output.WriteLine($"Output MixFormat:  {output.OutputSampleRate} Hz, {output.OutputChannels} ch");

        capture.StartRecording();
        Thread.Sleep(250); // baseline silence
        output.TriggerTestTone(frequencyHz: 440.0, durationMs: 1200, levelDbfs: -24f);
        Thread.Sleep(1550); // tone + tail
        Thread.Sleep(500);  // trailing silence
        capture.StopRecording();
        output.Stop();

        float[] allSamples;
        lock (listLock) allSamples = capturedMono.ToArray();

        int sr = capFmt.SampleRate;
        Assert.True(allSamples.Length > sr * 1.5, $"Troppi pochi campioni catturati: {allSamples.Length}");

        // Analyze active window (0.5s .. 1.2s) and trailing silence (last 0.25s)
        int activeStart = (int)(sr * 0.5);
        int activeLen = Math.Min((int)(sr * 0.6), allSamples.Length - activeStart);
        var active = allSamples.AsSpan(activeStart, activeLen);
        var activeMeter = AudioMeterSnapshot.Compute(active);

        int tailLen = Math.Min((int)(sr * 0.25), allSamples.Length);
        var tail = allSamples.AsSpan(allSamples.Length - tailLen, tailLen);
        var tailMeter = AudioMeterSnapshot.Compute(tail);

        // Estimate dominant frequency via Goertzel / DFT around 440 Hz
        double peakMag = 0;
        double peakFreq = 0;
        int n = Math.Min(sr / 2, active.Length);
        for (double f = 420; f <= 460; f += 1.0)
        {
            double re = 0, im = 0;
            for (int i = 0; i < n; i++)
            {
                double ang = 2.0 * Math.PI * f * i / sr;
                re += active[i] * Math.Cos(ang);
                im -= active[i] * Math.Sin(ang);
            }
            double mag = Math.Sqrt(re * re + im * im);
            if (mag > peakMag) { peakMag = mag; peakFreq = f; }
        }

        _output.WriteLine($"Active window: RMS={activeMeter.RmsDbfs:F2} dBFS, Peak={activeMeter.PeakDbfs:F2} dBFS, PeakFreq={peakFreq:F1} Hz");
        _output.WriteLine($"Tail silence:  RMS={tailMeter.RmsDbfs:F2} dBFS, Peak={tailMeter.PeakDbfs:F2} dBFS");

        Assert.InRange(peakFreq, 437.0, 443.0);
        Assert.InRange(activeMeter.PeakDbfs, -30.0f, -20.0f); // allow Windows mixer attenuation if any
        Assert.True(tailMeter.RmsDbfs < -70.0f, $"Coda non tornata a silenzio: {tailMeter.RmsDbfs:F2} dBFS");
    }
}
