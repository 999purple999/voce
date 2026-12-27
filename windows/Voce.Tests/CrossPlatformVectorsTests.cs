// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Security.Cryptography;
using System.Text.Json;
using Voce.Hotspot;
using Voce.Transport;
using Xunit;
using Xunit.Abstractions;

namespace Voce.Tests;

public sealed class CrossPlatformVectorsTests
{
    private readonly ITestOutputHelper _output;

    public CrossPlatformVectorsTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Voce480SampleFrame_MatchesSharedVectorsBitForBit()
    {
        string[] candidates =
        [
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "docs", "test-vectors", "voce_vectors.json")),
            @"C:\Users\franc\Documents\github\voce\docs\test-vectors\voce_vectors.json",
        ];
        string path = candidates.First(File.Exists);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var v = doc.RootElement.GetProperty("voce_frame_vector");

        short[] samples = v.GetProperty("pcm_samples").EnumerateArray().Select(e => e.GetInt16()).ToArray();
        Assert.Equal(480, samples.Length);

        byte[] payloadBe = new byte[960];
        RtpPacket.WritePcmBigEndian(samples, payloadBe);
        string payloadHash = Convert.ToHexString(SHA256.HashData(payloadBe)).ToLowerInvariant();
        Assert.Equal(v.GetProperty("payload_be_sha256").GetString(), payloadHash);

        byte[] header = new byte[12];
        RtpPacket.WriteHeader(
            header,
            sequenceNumber: (ushort)v.GetProperty("sequence").GetInt32(),
            timestamp: v.GetProperty("timestamp").GetUInt32(),
            ssrc: v.GetProperty("ssrc").GetUInt32(),
            marker: v.GetProperty("marker").GetBoolean(),
            payloadType: RtpPacket.PayloadTypeL16);

        byte[] rtp = new byte[header.Length + payloadBe.Length];
        Buffer.BlockCopy(header, 0, rtp, 0, header.Length);
        Buffer.BlockCopy(payloadBe, 0, rtp, header.Length, payloadBe.Length);
        string rtpHash = Convert.ToHexString(SHA256.HashData(rtp)).ToLowerInvariant();
        Assert.Equal(v.GetProperty("rtp_packet_sha256").GetString(), rtpHash);

        byte[] key = Convert.FromHexString(v.GetProperty("session_key_hex").GetString()!);
        byte[] salt = Convert.FromHexString(v.GetProperty("session_salt_hex").GetString()!);
        uint roc = v.GetProperty("roc").GetUInt32();

        var cipher = new SrtpAesGcmCipher(key, salt);
        byte[] srtp = cipher.Protect(header, payloadBe, roc);
        Assert.Equal(988, srtp.Length);
        Assert.Equal(v.GetProperty("expected_srtp_packet_sha256").GetString(), Convert.ToHexString(SHA256.HashData(srtp)).ToLowerInvariant());
        Assert.Equal(v.GetProperty("expected_srtp_tag_hex").GetString(), Convert.ToHexString(srtp[^16..]).ToLowerInvariant());

        Assert.True(cipher.TryUnprotect(srtp, out var parsedHdr, out byte[] plain, forcedRoc: roc));
        Assert.Equal(payloadBe, plain);
        Assert.Equal(RtpPacket.PayloadTypeL16, parsedHdr.PayloadType);

        // Tag manomesso rifiutato
        byte[] tampered = (byte[])srtp.Clone();
        tampered[^1] ^= 0xFF;
        Assert.False(cipher.TryUnprotect(tampered, out _, out _, forcedRoc: roc));
    }

    [Fact]
    public void QrPayload_ValidatesExpiry_AndRedactsSecrets()
    {
        var qr = QrPairingPayload.CreateNew(
            "Voce-TEST01",
            "WPA3",
            "SuperSecretPassphrase99",
            "192.168.137.1",
            48720,
            new string('a', 64),
            "PC-Studio",
            ttlSeconds: 120);

        string uri = qr.ToUriString();
        Assert.True(QrPairingPayload.TryParse(uri, out var parsed, out _, out _));
        Assert.NotNull(parsed);
        Assert.Equal(qr.Ssid, parsed!.Ssid);

        // Scaduto
        Assert.False(QrPairingPayload.TryParse(uri, out _, out string code, out _, nowEpochSec: qr.ExpiresAtEpochSec + 10));
        Assert.Equal("ERR_QR_EXPIRED", code);

        // Redazione log
        string str = qr.ToString();
        Assert.DoesNotContain("SuperSecretPassphrase99", str);
        Assert.DoesNotContain(qr.Token, str);
        Assert.Contains("pwd=***", str);
    }

    [Fact]
    public void QrPayload_SupportsSpecialCharsAndLanMode()
    {
        var special = QrPairingPayload.CreateNew(
            "Voce Studio #1",
            "WPA3",
            "P@ss&w0rd=100%!",
            "192.168.137.1",
            48720,
            new string('b', 64),
            "PC Studio",
            ttlSeconds: 120);
        string uri = special.ToUriString();
        Assert.True(QrPairingPayload.TryParse(uri, out var p1, out _, out _));
        Assert.Equal("Voce Studio #1", p1!.Ssid);
        Assert.Equal("P@ss&w0rd=100%!", p1.Passphrase);

        var lan = QrPairingPayload.CreateNew("", "LAN", "", "192.168.1.50", 48720, new string('c', 64), "PC-LAN", ttlSeconds: 120);
        Assert.True(QrPairingPayload.TryParse(lan.ToUriString(), out var p2, out _, out _));
        Assert.Equal("LAN", p2!.Security);
        Assert.Equal("192.168.1.50", p2.Ip);

        Assert.False(QrPairingPayload.TryParse("not-a-voce-uri", out _, out _, out _));
    }

    [Fact]
    public void HotspotManager_ProbeCapabilities_ReportsRealAdapterState()
    {
        var mgr = new HotspotManager();
        var caps = mgr.ProbeCapabilities();
        _output.WriteLine($"Profile={caps.ProfileName}, Running={caps.IsAlreadyRunning}, 6G={caps.Supports6Ghz}, 5G={caps.Supports5Ghz}, 2.4G={caps.Supports24Ghz}, WPA3={caps.SupportsWpa3}/{caps.SupportsWpa3Transition}, SessionCfg={caps.SupportsSessionConfig}, MainWifi={caps.MainWifiConnected} ({caps.MainWifiName})");
        Assert.True(caps.Supports5Ghz || caps.Supports24Ghz || !caps.HasInternetProfile);

        string fwCmd = FirewallRuleService.BuildNetshCommand(@"C:\Voce\Voce.Desktop.exe", "192.168.137.1", "192.168.137.0/24", 48720);
        Assert.Contains("profile=private,domain", fwCmd);
        Assert.DoesNotContain("public", fwCmd, StringComparison.OrdinalIgnoreCase);
    }
}
