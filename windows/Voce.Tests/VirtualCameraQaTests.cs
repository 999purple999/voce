// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.VirtualCamera;
using Voce.VirtualCamera.Source;
using Xunit;

namespace Voce.Tests;

public sealed class VirtualCameraQaTests
{
    [Fact]
    public void AllSevenCameraQaScenarios_PassViaDiWithoutReflection()
    {
        using var bus = new SharedCameraFrameBus("Local\\VOCE_UNIT_QA_" + Guid.NewGuid().ToString("N"));
        var source = new VoceCameraMediaSource(null, frameBus: bus, width: 1920, height: 1080, fpsNum: 60, fpsDen: 1);
        try
        {
            var stream = source.Stream;
            long prior = -1;

            void Write(uint w, uint h, uint epoch, ulong id, long pts)
            {
                var px = SharedCameraFrameBus.GenerateNumberedNv12Pattern((int)w, (int)h, id);
                bus.PublishFrame(epoch, w, h, w, VirtualCameraPixelFormat.Nv12Rec709, VirtualCameraState.Live, id, pts, px);
            }

            void PullAndAssert(string label, bool expectedLive, bool expectDiscontinuity = false)
            {
                Assert.True(stream.TryPullNextNv12Frame(out _, out int len, out long pts, out bool live), label);
                Assert.Equal(expectedLive, live);
                Assert.Equal(1920 * 1080 * 3 / 2, len);
                Assert.True(pts > prior, $"{label}: pts={pts} <= prior={prior}");
                if (expectDiscontinuity) Assert.True(stream.LastFrameDiscontinuity, $"{label}: expected discontinuity flag");
                prior = pts;
            }

            Write(1920, 1080, 1, 1, 10_000_000);
            PullAndAssert("1080p", true);

            Thread.Sleep(18);
            PullAndAssert("repeat", true);
            Assert.True(stream.DuplicateFramesCount >= 1);

            Write(3840, 2160, 1, 2, 10_333_333);
            PullAndAssert("UHD-to-1080", true);

            Write(1920, 1080, 1, 3, 10_500_000);
            PullAndAssert("return", true);

            Thread.Sleep(600);
            PullAndAssert("stale-producer", false);

            bus.PublishOfflineNeutral(2);
            PullAndAssert("offline", false);

            Write(1920, 1080, 3, 4, 1_000_000);
            PullAndAssert("new-clock", true, expectDiscontinuity: true);
        }
        finally
        {
            source.Shutdown();
        }
    }

    [Fact]
    public void ScaleNv12_Uhd4KTo1080p_PreservesContentAndBorderPixels()
    {
        int sw = 3840, sh = 2160, dw = 1920, dh = 1080;
        byte[] src = new byte[sw * sh * 3 / 2];
        byte[] dst = new byte[dw * dh * 3 / 2];

        // Sfondo medio e angoli distintivi (rosso-chiaro top-left, bianco bottom-right)
        Array.Fill(src, (byte)40, 0, sw * sh);
        Array.Fill(src, (byte)128, sw * sh, sw * sh / 2);
        src[0] = 200; src[1] = 200; src[sw] = 200; src[sw + 1] = 200;
        int br = (sh - 2) * sw + (sw - 2);
        src[br] = 240; src[br + 1] = 240; src[br + sw] = 240; src[br + sw + 1] = 240;

        VoceCameraMediaStream.ScaleNv12(src, sw, sh, sw, dst, dw, dh);
        Assert.Equal(200, dst[0]);
        Assert.Equal(240, dst[(dh - 1) * dw + (dw - 1)]);
        Assert.Equal(40, dst[(dh / 2) * dw + (dw / 2)]);
    }

    [Fact]
    public void TryReadFrame_RejectsBufferTooSmallWithoutFalseTrue()
    {
        using var bus = new SharedCameraFrameBus("Local\\VOCE_UNIT_SMALL_" + Guid.NewGuid().ToString("N"));
        byte[] full = SharedCameraFrameBus.GenerateNumberedNv12Pattern(1920, 1080, 1);
        bus.PublishFrame(1, 1920, 1080, 1920, VirtualCameraPixelFormat.Nv12Rec709, VirtualCameraState.Live, 1, 100, full);

        byte[] tiny = new byte[1024];
        Assert.False(bus.TryReadFrame(out _, tiny, out int read));
        Assert.Equal(0, read);
        Assert.Equal(FrameBusReadStatus.BufferTooSmall, bus.TryReadFrameDetailed(out _, tiny, out _));
    }
}
