// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;
using Voce.Color;
using Voce.Transport;
using Voce.Video;
using Xunit;
using Xunit.Abstractions;

namespace Voce.Tests;

public sealed class Rc9RotationAndColorTests
{
    private readonly ITestOutputHelper _output;

    public Rc9RotationAndColorTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(0, 4, 2, 4, 2)]
    [InlineData(90, 4, 2, 2, 4)]
    [InlineData(180, 4, 2, 4, 2)]
    [InlineData(270, 4, 2, 2, 4)]
    public void RotateBgra32_All4Orientations_ProduceExpectedDimensionsAndPixelPositions(
        int rot, int srcW, int srcH, int expW, int expH)
    {
        byte[] src = new byte[srcW * srcH * 4];
        // Pixel (0, 0) rosso
        src[0] = 0; src[1] = 0; src[2] = 255; src[3] = 255;
        byte[] dst = [];

        var outBuf = VideoFrameTransform.RotateBgra32(src, srcW, srcH, rot, ref dst, out int outW, out int outH);
        Assert.Equal(expW, outW);
        Assert.Equal(expH, outH);

        var (tx, ty) = rot switch
        {
            90 => (srcH - 1, 0),
            180 => (srcW - 1, srcH - 1),
            270 => (0, srcW - 1),
            _ => (0, 0)
        };
        int p = (ty * outW + tx) * 4;
        Assert.Equal(255, outBuf[p + 2]);
        Assert.Equal(0, outBuf[p]);
    }

    [Fact]
    public void RotateAndFitNv12_Portrait90_AddsMattePillarboxWithoutStretch()
    {
        const int srcW = 160, srcH = 90;
        const int canvasW = 160, canvasH = 90;
        byte[] src = new byte[srcW * srcH * 3 / 2];
        Array.Fill(src, (byte)200, 0, srcW * srcH); // frame luminoso
        Array.Fill(src, (byte)128, srcW * srcH, srcW * srcH / 2);

        byte[] dst = [];
        var outBuf = VideoFrameTransform.RotateAndFitNv12ToCanvas(src, srcW, srcH, 90, ref dst, canvasW, canvasH);

        // Bordi sinistro/destro devono essere pillarbox nero limited (Y=16)
        Assert.Equal(16, outBuf[45 * canvasW + 2]);
        Assert.Equal(16, outBuf[45 * canvasW + (canvasW - 3)]);
        // Centro deve contenere il frame ruotato (Y=200)
        Assert.Equal(200, outBuf[45 * canvasW + (canvasW / 2)]);
    }

    [Fact]
    public void QrPairingPayload_AcceptsWpa3TransitionMode()
    {
        string raw = "voce://v2?ssid=Voce-TEST01&sec=WPA3T&pwd=TestPassphrase123&ip=192.168.137.1&port=48720&fp=" +
                     new string('a', 64) + "&sid=s_0123456789abcdef&tok=" + new string('b', 40) +
                     $"&exp={DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 120}&pc=TestPC";
        bool ok = QrPairingPayload.TryParse(raw, out var payload, out _, out _);
        Assert.True(ok);
        Assert.Equal("WPA3T", payload!.Security);
    }

    [Fact]
    public void GpuColorPipeline_P010Lut1080p_SinglePassAndThroughput()
    {
        const int w = 1920, h = 1080;
        byte[] p010 = new byte[w * h * 3];
        // Rampa Y 10-bit MSB-aligned (valore limited 64..940 << 6)
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                ushort code10 = (ushort)(64 + (x * 876) / (w - 1));
                ushort msb = (ushort)(code10 << 6);
                int idx = (y * w + x) * 2;
                p010[idx] = (byte)(msb & 0xFF);
                p010[idx + 1] = (byte)(msb >> 8);
            }
        }
        int uvOff = w * h * 2;
        ushort neutral = 512 << 6;
        for (int i = uvOff; i < p010.Length; i += 2)
        {
            p010[i] = (byte)(neutral & 0xFF);
            p010[i + 1] = (byte)(neutral >> 8);
        }

        byte[] bgra = new byte[w * h * 4];
        using var gpu = new GpuColorPipeline(allowWarpFallback: true);
        gpu.UploadLut(CubeLut3D.CreateIdentity(65));
        var grade = new ColorGradeParams(1.0f, 0f, 1.0f, Bypass: false);

        // Warm-up
        gpu.ProcessP010ToBgraFrame(p010, bgra, w, h, grade, inputIsHlg: false, isFullRange: false, isBt601: false);
        // Rampa deve essere monotonicamente crescente (bordo scuro < centro < bordo chiaro)
        int dark = bgra[(540 * w + 10) * 4 + 2];
        int mid = bgra[(540 * w + 960) * 4 + 2];
        int bright = bgra[(540 * w + 1900) * 4 + 2];
        Assert.True(dark < mid && mid < bright, $"Ramp non monotona: {dark}, {mid}, {bright}");

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        const int frames = 30;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < frames; i++)
        {
            gpu.ProcessP010ToBgraFrame(p010, bgra, w, h, grade, inputIsHlg: false, isFullRange: false, isBt601: false);
        }
        sw.Stop();
        long allocPerFrame = (GC.GetAllocatedBytesForCurrentThread() - allocBefore) / frames;
        double avgMs = sw.Elapsed.TotalMilliseconds / frames;
        double fps = 1000.0 / avgMs;

        _output.WriteLine($"P010->GPU LUT 65^3->BGRA8 1080p ({gpu.AdapterName}): avg={avgMs:0.00} ms ({fps:0.0} fps), alloc={allocPerFrame} B/frame");
        Assert.True(allocPerFrame < 4096, $"Troppe allocazioni per frame: {allocPerFrame} B");
    }
}
