// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;
using Voce.Color;
using Voce.Sync;
using Voce.VirtualCamera;
using Voce.VirtualCamera.Source;
using Xunit;

namespace Voce.Tests;

public sealed class Wave3IntegrationTests
{
    [Fact]
    public void VirtualCameraManager_ProbeReportsExactHonestState()
    {
        var st = VirtualCameraManager.ProbeAvailability();
        Assert.Equal("Voce Camera", st.FriendlyName);
        Assert.Equal("{a7e3c9b2-4f18-4d7a-9c21-5e8b3d0f1a62}", st.SourceClsid);
        Assert.False(string.IsNullOrWhiteSpace(st.DetailsIt));
        Assert.True(st.WindowsBuild >= 19041);
    }

    [Fact]
    public void VoceCameraActivate_ActivatesMediaSource_AndPullsOfflineNeutralFrame()
    {
        var activate = new VoceCameraActivate();
        Guid iidSource = typeof(IMFMediaSource).GUID;
        int hr = activate.ActivateObject(ref iidSource, out nint ppv);
        Assert.True(hr >= 0, $"ActivateObject fallito: 0x{hr:X8}");
        Assert.NotEqual(0, ppv);

        try
        {
            var srcObj = Marshal.GetObjectForIUnknown(ppv);
            var src = Assert.IsAssignableFrom<IMFMediaSource>(srcObj);
            int charHr = src.GetCharacteristics(out uint chars);
            Assert.Equal(0, charHr);
            Assert.Equal(0x1u, chars & 0x1u); // MFMEDIASOURCE_IS_LIVE

            var managedSrc = Assert.IsType<VoceCameraMediaSource>(srcObj);
            // Verifica interfacce richieste da Windows 11 Camera Frame Server (prevenzione E_NOINTERFACE)
            Assert.IsAssignableFrom<IMFMediaSourceEx>(managedSrc);
            Assert.IsAssignableFrom<IMFGetService>(managedSrc);
            Assert.IsAssignableFrom<IKsControl>(managedSrc);
            Assert.IsAssignableFrom<IMFMediaStream2>(managedSrc.Stream);
            Assert.IsAssignableFrom<IKsControl>(managedSrc.Stream);
            Assert.Equal(0, managedSrc.GetSourceAttributes(out var srcAttrs));
            Assert.NotNull(srcAttrs);
            Assert.Equal(0, managedSrc.GetStreamAttributes(0, out var streamAttrs));
            Assert.NotNull(streamAttrs);
            Assert.Equal(0, managedSrc.Stream.SetStreamState(2));
            Assert.Equal(0, managedSrc.Stream.GetStreamState(out int stVal));
            Assert.Equal(2, stVal);
            bool pulled = managedSrc.Stream.TryPullNextNv12Frame(out byte[] data, out int len, out long pts, out _);
            Assert.True(pulled);
            Assert.Equal(1920 * 1080 * 3 / 2, len);
            Assert.True(data.Length >= len);
            Assert.True(pts > 0);
        }
        finally
        {
            Marshal.Release(ppv);
            activate.ShutdownObject();
        }
    }

    [Fact]
    public void JointAvScheduler_ManualTrimAndResetWork()
    {
        var aligner = new AffineClockAligner();
        var sched = new JointAvScheduler(aligner);
        sched.Configure(VoceSessionMode.StudioAv, opusLookaheadSamples: 312, sampleRateHz: 48_000);
        sched.SetManualTrimMs(audioTrimMs: 25, videoTrimMs: -10);
        var snap = sched.GetSnapshot(QpcClock.NowNs());
        Assert.Equal(25, snap.ManualTrimAudioMs);
        Assert.Equal(-10, snap.ManualTrimVideoMs);
        Assert.Equal(35, snap.EstimatedErrorMs);
        Assert.True(snap.OpusLookaheadNs > 6_000_000L);
        sched.SetManualTrimMs(0, 0);
        Assert.Equal(0, sched.GetSnapshot(QpcClock.NowNs()).EstimatedErrorMs);
    }

    [Fact]
    public void GpuColorPipeline_BgraReusableBuffer_MatchesIdentityAndLut()
    {
        var lut = CubeLut3D.CreateIdentity(17);
        using var pipe = new GpuColorPipeline(allowWarpFallback: true);
        pipe.UploadLut(lut);
        byte[] bgra =
        [
            0, 0, 255, 255,
            0, 255, 0, 255,
            255, 0, 0, 255,
            128, 128, 128, 255
        ];
        byte[] dst = new byte[bgra.Length];
        pipe.ProcessBgraFrame(bgra, dst, 2, 2, new ColorGradeParams(1f, 0f, 1f, Bypass: false));
        for (int i = 0; i < bgra.Length; i++)
        {
            Assert.InRange(Math.Abs(dst[i] - bgra[i]), 0, 2);
        }
    }
}
