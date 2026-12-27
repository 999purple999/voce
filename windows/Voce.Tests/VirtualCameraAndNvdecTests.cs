// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Video;
using Voce.VirtualCamera;
using Xunit;
using Xunit.Abstractions;

namespace Voce.Tests;

public class VirtualCameraAndNvdecTests
{
    private readonly ITestOutputHelper _output;

    public VirtualCameraAndNvdecTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void VirtualCamera_ProbeAvailability_ReportsWindows11MfCreateVirtualCamera()
    {
        var status = VirtualCameraManager.ProbeAvailability();
        _output.WriteLine($"OS build={status.WindowsBuild}, export={status.ApiExportPresent}, details={status.DetailsIt}");
        Assert.True(status.OsSupportsMfVirtualCamera, "MFCreateVirtualCamera deve essere presente su Windows 11 26H2.");
    }

    [Fact]
    public void SharedFrameBus_PublishesNumberedFrames_AndClearsOnOffline()
    {
        string busName = $@"Local\VoceCamTest_{Guid.NewGuid():N}";
        using var bus = new SharedCameraFrameBus(busName);

        byte[] pattern1 = SharedCameraFrameBus.GenerateNumberedNv12Pattern(320, 180, frameNumber: 42);
        bus.PublishFrame(1, 320, 180, 320, VirtualCameraPixelFormat.Nv12Rec709, VirtualCameraState.Live, 42, 1000, pattern1);

        byte[] readBuf = new byte[pattern1.Length];
        Assert.True(bus.TryReadFrame(out var hdr, readBuf, out int read));
        Assert.Equal(VirtualCameraState.Live, hdr.State);
        Assert.Equal(42UL, hdr.FrameId);
        Assert.Equal(pattern1.Length, read);
        Assert.Equal(42UL, BitConverter.ToUInt64(readBuf, 0));

        // Stop deve pubblicare stato Offline senza conservare l'ultimo frame
        bus.PublishOfflineNeutral(epoch: 2);
        Assert.True(bus.TryReadFrame(out var offHdr, readBuf, out int offRead));
        Assert.Equal(VirtualCameraState.Offline, offHdr.State);
        Assert.Equal(0, offRead);
    }

    [Fact]
    public void NvdecHevcProbe_ReportsHardwareMftStatus()
    {
        var info = NvdecHevcProbe.ProbeHevcMain10Decoder();
        _output.WriteLine($"NVDEC/HEVC MFT: hw={info.IsHardwareAccelerated}, name={info.Name}, msg={info.StatusMessageIt}");
        Assert.False(string.IsNullOrWhiteSpace(info.StatusMessageIt));
    }
}
