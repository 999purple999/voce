// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.IO;
using System.Text.Json;
using Voce.Desktop.Services;
using Voce.Transport;
using Voce.Video;
using Xunit;

namespace Voce.Tests;

public sealed class Rc12MultiStreamAndSettingsTests
{
    [Fact]
    public void SrtpMultiStream_CameraAndScreenHaveIndependentReplayWindows()
    {
        byte[] key = new byte[SrtpAesGcmCipher.KeyLen];
        byte[] salt = new byte[SrtpAesGcmCipher.SaltLen];
        for (int i = 0; i < key.Length; i++) key[i] = (byte)(i + 7);
        for (int i = 0; i < salt.Length; i++) salt[i] = (byte)(0x50 + i);

        var txCam = new SrtpAesGcmCipher(key, salt);
        var txScr = new SrtpAesGcmCipher(key, salt);
        var rxCam = new SrtpAesGcmCipher(key, salt, replayWindowBits: 2048);
        var rxScr = new SrtpAesGcmCipher(key, salt, replayWindowBits: 2048);
        try
        {
            byte[] hdr = new byte[RtpPacket.HeaderSize];
            byte[] payload = new byte[64];

            // Camera manda seq 10..20, Screen manda seq 10..20 con SSRC diversi: zero collisione replay!
            for (ushort seq = 10; seq <= 20; seq++)
            {
                RtpPacket.WriteHeader(hdr, seq, (uint)seq * 900, ssrc: 1001, marker: true, payloadType: RtpPacket.PayloadTypeHevc);
                byte[] pCam = txCam.Protect(hdr, payload, 0);
                RtpPacket.WriteHeader(hdr, seq, (uint)seq * 900, ssrc: 2002, marker: true, payloadType: RtpPacket.PayloadTypeHevc);
                byte[] pScr = txScr.Protect(hdr, payload, 0);

                Assert.True(rxCam.TryUnprotect(pCam, out var hCam, out _));
                Assert.Equal(1001u, hCam.Ssrc);
                Assert.True(rxScr.TryUnprotect(pScr, out var hScr, out _));
                Assert.Equal(2002u, hScr.Ssrc);
            }
        }
        finally
        {
            txCam.ClearKeys();
            txScr.ClearKeys();
            rxCam.ClearKeys();
            rxScr.ClearKeys();
        }
    }

    [Fact]
    public void SessionNegotiation_ParsesParallelStreamRoleFields()
    {
        string json = """
        {
          "audioCodec":"OPUS","audioChannels":2,"opusLookaheadSamples":312,
          "videoCodec":"HEVC","videoSource":"SCREEN","streamRole":"screen",
          "cameraActive":true,"screenActive":true,"streamId":101,"generation":2,
          "width":1920,"height":1080,"rotationDeg":0,"fpsNum":60,"fpsDen":1,
          "colorRange":"limited","colorMatrix":"bt709","colorTransfer":"sdr",
          "videoProfile":"hevc_main","bitDepth":8,"preset":"screen_1080p60",
          "audioSource":"mic","timestampDomain":"monotonic-shared"
        }
        """;
        using var doc = JsonDocument.Parse(json);
        var neg = SessionNegotiationContract.Parse(doc.RootElement, out bool ok);
        Assert.True(ok);
        Assert.True(neg.IsAccepted);
        Assert.Equal("screen", neg.StreamRole);
        Assert.True(neg.CameraActive);
        Assert.True(neg.ScreenActive);
    }

    [Fact]
    public void CompositePipNv12_PlacesCameraOverlayWithoutError()
    {
        int w = 640, h = 360;
        int len = w * h * 3 / 2;
        byte[] screen = new byte[len];
        byte[] camera = new byte[len];
        Array.Fill(screen, (byte)40, 0, w * h);
        Array.Fill(screen, (byte)128, w * h, w * h / 2);
        Array.Fill(camera, (byte)200, 0, w * h);
        Array.Fill(camera, (byte)160, w * h, w * h / 2);

        byte[] dst = [];
        var res = VideoFrameTransform.CompositePipNv12(screen, w, h, camera, w, h, ref dst, pipScale: 0.25, marginPx: 16);
        Assert.Equal(len, res.Length);
        // Angolo in alto a sinistra resta sfondo schermo
        Assert.Equal(40, res[10 * w + 10]);
        // Interno PiP in basso a destra riflette luminanza camera (200)
        Assert.Equal(200, res[(h - 40) * w + (w - 40)]);
    }

    [Fact]
    public void PhoneLensCapability_Filters4k30AndFrontNo4kNoOis()
    {
        var lenses = PhoneLensCapability.DefaultFallbackLenses;
        var rear0 = lenses.First(l => l.CameraId == "0");
        Assert.Contains("4K", rear0.GetSupportedResolutions());
        Assert.DoesNotContain(60, rear0.GetSupportedFps("4K"));
        Assert.Contains(30, rear0.GetSupportedFps("4K"));
        Assert.Contains(60, rear0.GetSupportedFps("1080p"));
        Assert.Contains("OIS Only", rear0.GetSupportedStabilizationModes());

        var front1 = lenses.First(l => l.CameraId == "1");
        Assert.DoesNotContain("4K", front1.GetSupportedResolutions());
        Assert.DoesNotContain(60, front1.GetSupportedFps("1080p"));
        Assert.DoesNotContain("OIS Only", front1.GetSupportedStabilizationModes());

        var ultrawide3 = lenses.First(l => l.CameraId == "3");
        Assert.DoesNotContain("OIS Only", ultrawide3.GetSupportedStabilizationModes());
    }

    [Fact]
    public void DesktopSettingsStore_RoundTripsAndRecoversFromCorruption()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"voce-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new DesktopSettingsStore(tmp);
            store.Save(new DesktopSettings
            {
                CameraEnabled = true,
                ScreenEnabled = true,
                AudioEnabled = false,
                ObsOutputMode = "ScreenPipCamera",
                CameraBitrateMbps = 28,
                ScreenBitrateMbps = 14,
                ScreenFps = 30,
                ScreenResolution = "720p",
                SelectedLensId = "4"
            });

            var loaded = store.Load();
            Assert.True(loaded.CameraEnabled);
            Assert.True(loaded.ScreenEnabled);
            Assert.False(loaded.AudioEnabled);
            Assert.Equal("ScreenPipCamera", loaded.ObsOutputMode);
            Assert.Equal(28, loaded.CameraBitrateMbps);
            Assert.Equal(14, loaded.ScreenBitrateMbps);
            Assert.Equal(30, loaded.ScreenFps);
            Assert.Equal("720p", loaded.ScreenResolution);
            Assert.Equal("4", loaded.SelectedLensId);

            File.WriteAllText(tmp, "{CORRUPT_JSON!!!");
            var fallback = store.Load();
            Assert.True(fallback.CameraEnabled);
            Assert.Equal(16, fallback.CameraBitrateMbps);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
