// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Tls;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Voce.Hotspot;
using Voce.Transport;
using Xunit;

namespace Voce.Tests;

public sealed class Rc11AutoConnectTests
{
    [Fact]
    public void HotspotProfileStore_PersistsStableCredentials_AndRotates()
    {
        string temp = Path.Combine(Path.GetTempPath(), $"voce_hs_profile_{Guid.NewGuid():N}.bin");
        try
        {
            var store = new HotspotProfileStore(temp);
            var p1 = store.GetOrCreate(() => "Voce-AAA111", () => "Passphrase-One-12345");
            var p2 = store.GetOrCreate(() => "Voce-BBB222", () => "Passphrase-Two-67890");
            Assert.Equal("Voce-AAA111", p1.Ssid);
            Assert.Equal(p1.Ssid, p2.Ssid);
            Assert.Equal(p1.Passphrase, p2.Passphrase);

            var p3 = store.Rotate(() => "Voce-CCC333", () => "Passphrase-Three-ABCDE");
            Assert.Equal("Voce-CCC333", p3.Ssid);
            Assert.NotEqual(p1.Passphrase, p3.Passphrase);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    [Fact]
    public void TrustedPeerStore_ValidatesReconnectSecret_InConstantTime()
    {
        string temp = Path.Combine(Path.GetTempPath(), $"voce_peers_rc11_{Guid.NewGuid():N}.dat");
        try
        {
            var store = new TrustedPeerStore(temp);
            Assert.False(store.HasAutoReconnectHotspotPeers());

            string secret = TrustedPeerStore.GenerateReconnectSecretHex();
            Assert.Equal(64, secret.Length);

            store.Upsert(new TrustedPeerRecord(
                PeerId: "android-test",
                Alias: "25102PCBEG",
                CertFingerprintHex: "abcd1234",
                LastSeenUtc: DateTimeOffset.UtcNow,
                SupportedTransports: ["Hotspot"],
                IsPreferred: true,
                ReconnectSecretHex: secret));

            Assert.True(store.HasAutoReconnectHotspotPeers());
            Assert.NotNull(store.FindByTrustedAuth("android-test", "abcd1234", secret));
            Assert.Null(store.FindByTrustedAuth("android-test", "abcd1234", "wrong-secret"));
            Assert.Null(store.FindByTrustedAuth("android-test", "other-fp", secret));

            Assert.True(store.Remove("android-test"));
            Assert.False(store.HasAutoReconnectHotspotPeers());
            Assert.Null(store.FindByTrustedAuth("android-test", "abcd1234", secret));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    [Fact]
    public async Task DtlsSrtpServer_IssuesReconnectSecret_ReconnectsWithoutQr_AndRejectsRevokedPeer()
    {
        string tempPeers = Path.Combine(Path.GetTempPath(), $"voce_peers_dtls_{Guid.NewGuid():N}.dat");
        try
        {
            var peerStore = new TrustedPeerStore(tempPeers);
            using var server = new DtlsSrtpServer("TEST-PC") { PeerStore = peerStore };
            server.StartListening("127.0.0.1", 0);
            int port = server.BoundPort;
            var qr = server.CreatePairingSession("Voce-TEST", "WPA3T", "SecretPassphrase123", ttlSeconds: 60);

            const string phonePeerId = "android-poco";
            const string phoneFp = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

            // 1) Primo abbinamento via token QR -> emette reconnectSecret
            string firstReady = await RunDtlsClientAuthAsync(
                "127.0.0.1", port, server.CertFingerprintSha256Hex,
                JsonSerializer.Serialize(new
                {
                    type = "auth",
                    sid = qr.SessionId,
                    tok = qr.Token,
                    peerId = phonePeerId,
                    phoneFp,
                    device = "POCO F8 Ultra",
                }));
            using var firstDoc = JsonDocument.Parse(firstReady);
            Assert.Equal("ready", firstDoc.RootElement.GetProperty("type").GetString());
            string secret = firstDoc.RootElement.GetProperty("reconnectSecret").GetString()!;
            Assert.Equal(64, secret.Length);

            // 2) Riavvio server SENZA creare nuovo QR -> auth_trusted deve funzionare!
            server.Stop();
            server.StartListening("127.0.0.1", 0);
            int port2 = server.BoundPort;

            string secondReady = await RunDtlsClientAuthAsync(
                "127.0.0.1", port2, server.CertFingerprintSha256Hex,
                JsonSerializer.Serialize(new
                {
                    type = "auth_trusted",
                    peerId = phonePeerId,
                    phoneFp,
                    reconnectSecret = secret,
                    device = "POCO F8 Ultra",
                }));
            using var secondDoc = JsonDocument.Parse(secondReady);
            Assert.Equal("ready", secondDoc.RootElement.GetProperty("type").GetString());
            Assert.True(secondDoc.RootElement.GetProperty("trustedReconnect").GetBoolean());

            // 3) Revoca su PC -> auth_trusted deve restituire ERR_PEER_REVOKED!
            peerStore.Remove(phonePeerId);
            server.InvalidateSession("test_revoke");
            string revokedResp = await RunDtlsClientAuthAsync(
                "127.0.0.1", port2, server.CertFingerprintSha256Hex,
                JsonSerializer.Serialize(new
                {
                    type = "auth_trusted",
                    peerId = phonePeerId,
                    phoneFp,
                    reconnectSecret = secret,
                    device = "POCO F8 Ultra",
                }));
            using var revokedDoc = JsonDocument.Parse(revokedResp);
            Assert.Equal("error", revokedDoc.RootElement.GetProperty("type").GetString());
            Assert.Equal("ERR_PEER_REVOKED", revokedDoc.RootElement.GetProperty("code").GetString());
        }
        finally
        {
            if (File.Exists(tempPeers)) File.Delete(tempPeers);
        }
    }

    [Fact]
    public void FirewallRuleService_BuildsPermanentLocalSubnetRule()
    {
        string cmd = FirewallRuleService.BuildPermanentLocalPortsNetshCommand();
        Assert.Contains(FirewallRuleService.PermanentRuleName, cmd);
        Assert.Contains("protocol=UDP", cmd);
        Assert.Contains("localport=48720,48721,48722", cmd);
        Assert.Contains("remoteip=localsubnet", cmd);
        Assert.Contains("enable=yes", cmd);
    }

    private static Task<string> RunDtlsClientAuthAsync(string ip, int port, string expectedFpHex, string authJson)
    {
        return Task.Run(() =>
        {
            using var udp = new UdpClient();
            udp.Client.ReceiveTimeout = 2000;
            udp.Connect(IPAddress.Parse(ip), port);

            var crypto = new BcTlsCrypto(new SecureRandom());
            var client = new TestDtlsClient(crypto, expectedFpHex);
            var proto = new DtlsClientProtocol();
            var dtls = proto.Connect(client, new SimpleUdpTransport(udp));
            try
            {
                byte[] tx = Encoding.UTF8.GetBytes(authJson + "\n");
                dtls.Send(tx, 0, tx.Length);
                byte[] rx = new byte[2048];
                int n = dtls.Receive(rx, 0, rx.Length, 3000);
                return Encoding.UTF8.GetString(rx, 0, n).Trim();
            }
            finally
            {
                try { dtls.Close(); } catch { }
            }
        });
    }

    private sealed class TestDtlsClient(BcTlsCrypto crypto, string expectedFpHex) : DefaultTlsClient(crypto)
    {
        protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();
        public override IDictionary<int, byte[]> GetClientExtensions()
        {
            var exts = base.GetClientExtensions() ?? new Dictionary<int, byte[]>();
            TlsSrtpUtilities.AddUseSrtpExtension(exts, new UseSrtpData([SrtpProtectionProfile.SRTP_AEAD_AES_128_GCM], []));
            return exts;
        }
        public override TlsAuthentication GetAuthentication() => new PinAuth(expectedFpHex);

        private sealed class PinAuth(string expectedFp) : TlsAuthentication
        {
            public void NotifyServerCertificate(TlsServerCertificate cert)
            {
                string actual = Convert.ToHexString(SHA256.HashData(cert.Certificate.GetCertificateAt(0).GetEncoded())).ToLowerInvariant();
                if (!string.Equals(actual, expectedFp, StringComparison.OrdinalIgnoreCase))
                    throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }
            public TlsCredentials? GetClientCredentials(CertificateRequest req) => null;
        }
    }

    private sealed class SimpleUdpTransport(UdpClient udp) : DatagramTransport
    {
        public int GetReceiveLimit() => 1450;
        public int GetSendLimit() => 1400;
        public int Receive(byte[] buf, int off, int len, int waitMillis)
        {
            udp.Client.ReceiveTimeout = Math.Max(10, waitMillis);
            IPEndPoint? ep = null;
            byte[] data = udp.Receive(ref ep);
            int copy = Math.Min(len, data.Length);
            Buffer.BlockCopy(data, 0, buf, off, copy);
            return copy;
        }
        public int Receive(Span<byte> buf, int waitMillis)
        {
            byte[] tmp = new byte[buf.Length];
            int n = Receive(tmp, 0, tmp.Length, waitMillis);
            tmp.AsSpan(0, n).CopyTo(buf);
            return n;
        }
        public void Send(byte[] buf, int off, int len)
        {
            byte[] data = off == 0 && len == buf.Length ? buf : buf[off..(off + len)];
            udp.Send(data, data.Length);
        }
        public void Send(ReadOnlySpan<byte> buf) => udp.Send(buf.ToArray(), buf.Length);
        public void Close() { }
    }
}
