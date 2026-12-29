// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Linux.PipeWire;
using Voce.Platform;
using Xunit;

namespace Voce.Tests;

public sealed class PlatformContractTests
{
    [Fact]
    public void SimulatedPipeWireAudioOutput_PublishesMeterAndCountsFrames()
    {
        using var output = new SimulatedPipeWireAudioOutput();
        var statuses = new List<PlatformOutputStatus>();
        output.StatusChanged += statuses.Add;

        output.Start("pipewire:voce_cable_input");
        Assert.True(output.IsRunning);
        Assert.Equal("pipewire:voce_cable_input", output.ActiveDeviceId);

        var samples = new float[480];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / 48_000f);
        }
        output.WriteDecodedAudio(samples);

        Assert.Equal(480, output.FramesWritten);
        Assert.Equal(480 * sizeof(float), output.BytesWritten);
        Assert.InRange(output.LastMeter.RmsDbfs, -12f, -8f);
        Assert.InRange(output.LastMeter.PeakDbfs, -7f, -5f);
        Assert.False(output.LastMeter.Clipping);

        output.WriteDecodedAudio(new[] { 1.0f, -1.0f });
        Assert.True(output.LastMeter.Clipping);

        output.Stop();
        Assert.False(output.IsRunning);
        output.WriteDecodedAudio(new[] { 0.25f, 0.25f });
        Assert.Equal(482, output.FramesWritten);
        Assert.Collection(
            statuses,
            first => Assert.True(first.IsConnected),
            second => Assert.False(second.IsConnected));
    }

    [Fact]
    public void SimulatedPipeWireVideoSink_TracksFramesDropsAndOfflineEpoch()
    {
        using var sink = new SimulatedPipeWireVideoSink();
        var valid = new PlatformVideoFrame(
            Width: 1920,
            Height: 1080,
            Format: PlatformVideoPixelFormat.Nv12,
            PresentationTimeNs: 1_000_000,
            Data: new byte[16],
            IsKeyFrame: true);
        sink.PublishFrame(valid);
        sink.PublishFrame(valid with { Data = ReadOnlyMemory<byte>.Empty });

        var telemetry = sink.Telemetry;
        Assert.Equal(1, telemetry.FramesPublished);
        Assert.Equal(1, telemetry.FramesDropped);
        Assert.Equal("frame vuoto", telemetry.LastError);

        sink.PublishOffline(epoch: 7);
        Assert.Equal(7u, sink.Telemetry.LastEpoch);
    }

    [Fact]
    public async Task SimulatedLinuxPlatform_ExposesExplicitUnsupportedHotspotAndDisposesCleanly()
    {
        var services = SimulatedLinuxPlatform.Create();
        Assert.True(services.Environment.Info.IsSimulated);
        Assert.StartsWith("Linux", services.Environment.Info.PlatformName);

        var probe = await services.Hotspot.ProbeCapabilitiesAsync();
        Assert.False(probe.Supports5Ghz);
        var start = await services.Hotspot.StartAsync(PlatformHotspotBand.Prefer6Ghz);
        Assert.False(start.Success);
        Assert.Contains("non implementato", start.Message, StringComparison.OrdinalIgnoreCase);

        services.Secrets.Save("peer", new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, services.Secrets.Load("peer"));
        services.Secrets.Delete("peer");
        Assert.Null(services.Secrets.Load("peer"));

        services.AudioOutput.Start(services.AudioEndpoints.FindPreferredCableInput()!.Id);
        Assert.True(services.AudioOutput.IsRunning);
        Assert.True(services.AudioEndpoints.IsVirtualCableInstalled());
        services.Dispose();
        services.Dispose();
        Assert.False(services.AudioOutput.IsRunning);
    }
}
