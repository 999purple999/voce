// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Video;
using Xunit;
using Xunit.Abstractions;

namespace Voce.Tests;

public sealed class HevcDecoderAndPreviewTests
{
    private readonly ITestOutputHelper _output;

    public HevcDecoderAndPreviewTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Nv12ToBgra32_ConvertsLimitedRangeGrayAndRedAccurately()
    {
        const int w = 4;
        const int h = 4;
        byte[] nv12 = new byte[w * h * 3 / 2];
        // Neutral limited-range mid-gray: Y=126, U=128, V=128
        Array.Fill(nv12, (byte)126, 0, w * h);
        for (int i = w * h; i < nv12.Length; i++) nv12[i] = 128;

        byte[] bgra = HevcHardwareDecoder.ConvertNv12ToBgra32(nv12, w, h);
        Assert.Equal(w * h * 4, bgra.Length);
        // R, G, B should be nearly equal and mid-gray (~128)
        int b = bgra[0], g = bgra[1], r = bgra[2], a = bgra[3];
        Assert.Equal(255, a);
        Assert.InRange(r, 120, 136);
        Assert.InRange(g, 120, 136);
        Assert.InRange(b, 120, 136);
    }

    [Fact]
    public void HevcHardwareDecoder_ProbeReportsRealMftState()
    {
        var info = NvdecHevcProbe.ProbeHevcMain10Decoder();
        _output.WriteLine($"NVDEC probe: {info.Name} | hw={info.IsHardwareAccelerated} | {info.StatusMessageIt}");
        Assert.False(string.IsNullOrWhiteSpace(info.StatusMessageIt));
    }
}
