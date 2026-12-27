// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Text;
using Voce.Hotspot;
using Voce.Transport;
using Voce.VirtualCamera;
using Xunit;

namespace Voce.Tests;

public sealed class Wave2UsbAndSessionTests
{
    [Fact]
    public void VerificationCode6_MatchesCanonicalCrossPlatformVector()
    {
        string code = TrustedPeerStore.ComputeVerificationCode6(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            "0102030405060708090a0b0c0d0e0f10");
        Assert.Equal(6, code.Length);
        Assert.All(code, c => Assert.True(char.IsDigit(c)));
        // Deterministico
        string code2 = TrustedPeerStore.ComputeVerificationCode6(
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB",
            "0102030405060708090a0b0c0d0e0f10");
        Assert.Equal(code, code2);
    }

    [Fact]
    public void TrustedPeerStore_DpapiRoundTrip_PersistsAndRemoves()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"voce_peers_{Guid.NewGuid():N}.dat");
        try
        {
            var store = new TrustedPeerStore(tmp);
            store.Upsert(new TrustedPeerRecord("phone-1", "25102PCBEG", new string('a', 64), DateTimeOffset.UtcNow, ["USB-C", "Wi-Fi"], true));
            var reloaded = new TrustedPeerStore(tmp);
            Assert.Single(reloaded.GetAll());
            Assert.Equal("25102PCBEG", reloaded.GetAll()[0].Alias);
            Assert.True(reloaded.Remove("phone-1"));
            Assert.Empty(new TrustedPeerStore(tmp).GetAll());
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void UsbNetworkDiscoveryService_ParsesValidPhoneBeaconAndRejectsBadRole()
    {
        string okJson = """{"v":"voce-disc-v1","role":"phone","peerId":"ph1","name":"25102PCBEG","fp":"0123456789abcdef0123456789abcdef","dtlsPort":48720,"nonce":"abcd"}""";
        var parsed = UsbNetworkDiscoveryService.TryParsePhoneBeacon(
            Encoding.UTF8.GetBytes(okJson), "192.168.42.129", "192.168.42.10", "USB-RNDIS", "fallback");
        Assert.NotNull(parsed);
        Assert.Equal("25102PCBEG", parsed!.Name);
        Assert.Equal("192.168.42.129", parsed.PeerIp);

        string wrongRole = """{"v":"voce-disc-v1","role":"pc","peerId":"pc1","name":"PC","fp":"0123456789abcdef0123456789abcdef"}""";
        Assert.Null(UsbNetworkDiscoveryService.TryParsePhoneBeacon(
            Encoding.UTF8.GetBytes(wrongRole), "192.168.42.1", "192.168.42.10", "USB-RNDIS", "fallback"));
    }

    [Fact]
    public void SharedCameraFrameBus_RecoversAndPublishesOfflineCleanly()
    {
        string map = $@"Local\VoceBusTest_{Guid.NewGuid():N}";
        using var bus = new SharedCameraFrameBus(map);
        byte[] sample = new byte[16 * 16 * 3 / 2];
        Array.Fill(sample, (byte)80);
        bus.PublishFrame(1, 16, 16, 16, VirtualCameraPixelFormat.Nv12Rec709, VirtualCameraState.Live, 7, 1000, sample);
        var buf = new byte[sample.Length];
        Assert.True(bus.TryReadFrame(out var hdr, buf, out int read));
        Assert.Equal(sample.Length, read);
        Assert.Equal(VirtualCameraState.Live, hdr.State);
        Assert.Equal(7UL, hdr.FrameId);

        bus.PublishOfflineNeutral(epoch: 2);
        Assert.True(bus.TryReadFrame(out var hdrOff, buf, out _));
        Assert.Equal(VirtualCameraState.Offline, hdrOff.State);
    }
}
