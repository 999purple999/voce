// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Voce.Transport;
using Xunit;

namespace Voce.Tests;

public sealed class DtlsSrtpHandshakeTests
{
    [Fact]
    public void DtlsSrtpServer_FullLoopback_BlocksUnauthSrtp_VerifiesPin_AndDecrypts480SamplesBitExact()
    {
        using var server = new DtlsSrtpServer("PC-Test");
        server.StartListening("127.0.0.1", port: 0);
        int port = server.BoundPort;
        var qr = server.CreatePairingSession("Voce-LOOP", "WPA3", "LoopbackPass123!", ttlSeconds: 60);

        var pairedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var frameTcs = new TaskCompletionSource<AudioFrameEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.PhonePaired += dev => pairedTcs.TrySetResult(dev);
        server.AudioFrameReceived += ev => frameTcs.TrySetResult(ev);

        using var clientUdp = new UdpClient(0);
        clientUdp.Connect("127.0.0.1", port);
        var serverEp = new IPEndPoint(IPAddress.Loopback, port);

        // 1. Invia un pacchetto SRTP finto PRIMA di auth -> deve essere scartato!
        byte[] fakeSrtp = new byte[988];
        fakeSrtp[0] = 0x80;
        fakeSrtp[1] = 0x60;
        clientUdp.Send(fakeSrtp, fakeSrtp.Length);
        Thread.Sleep(60);
        Assert.True(server.DroppedUnauthenticatedSrtp >= 1, "SRTP pre-auth non scartato!");

        // 2. Avvia demux RX DTLS client
        using var rxQueue = new BlockingCollection<byte[]>(64);
        using var cts = new CancellationTokenSource();
        var rxTask = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    IPEndPoint ep = new(IPAddress.Any, 0);
                    byte[] data = clientUdp.Receive(ref ep);
                    if (data.Length > 0 && data[0] is >= 20 and <= 63) rxQueue.TryAdd(data);
                }
                catch { break; }
            }
        });

        var crypto = new BcTlsCrypto(new SecureRandom());
        byte[]? exportedEkm = null;
        string actualServerFp = "";

        var tlsClient = new TestDtlsClient(
            crypto,
            serverCertDer =>
            {
                actualServerFp = Convert.ToHexString(SHA256.HashData(serverCertDer)).ToLowerInvariant();
                if (!string.Equals(actualServerFp, server.CertFingerprintSha256Hex, StringComparison.OrdinalIgnoreCase))
                    throw new TlsFatalAlert(AlertDescription.bad_certificate);
            },
            ekm => exportedEkm = ekm);

        var dtlsProto = new DtlsClientProtocol();
        var transport = new ClientUdpMux(clientUdp, rxQueue);
        var dtls = dtlsProto.Connect(tlsClient, transport);

        Assert.Equal(server.CertFingerprintSha256Hex, actualServerFp);
        Assert.NotNull(exportedEkm);
        Assert.True(exportedEkm!.Length >= 56);

        // 3. Autenticazione con segreto monouso nel canale DTLS cifrato
        string authMsg = JsonSerializer.Serialize(new
        {
            type = "auth",
            sid = qr.SessionId,
            tok = qr.Token,
            device = "25102PCBEG-Test",
            wifiFreqMhz = 5180,
            wifiStd = "802.11ax (Wi-Fi 6)",
        }) + "\n";
        byte[] authBytes = Encoding.UTF8.GetBytes(authMsg);
        dtls.Send(authBytes, 0, authBytes.Length);

        byte[] rxBuf = new byte[1024];
        int n = dtls.Receive(rxBuf, 0, rxBuf.Length, 3000);
        string reply = Encoding.UTF8.GetString(rxBuf, 0, n);
        Assert.Contains("\"type\":\"ready\"", reply);
        using var replyDoc = JsonDocument.Parse(reply.Trim());
        uint ssrc = replyDoc.RootElement.GetProperty("ssrc").GetUInt32();

        Assert.True(pairedTcs.Task.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal("25102PCBEG-Test", pairedTcs.Task.Result);

        // 4. Deriva chiavi SRTP client -> server e invia un blocco noto di 480 campioni
        var (kE, kS) = SrtpAesGcmCipher.DeriveSessionKeys(exportedEkm[..16], exportedEkm[32..44]);
        var srtpOut = new SrtpAesGcmCipher(kE, kS);

        short[] expectedSamples = new short[480];
        for (int i = 0; i < 480; i++) expectedSamples[i] = (short)((i * 37) - 9000);
        byte[] payloadBe = new byte[960];
        RtpPacket.WritePcmBigEndian(expectedSamples, payloadBe);
        byte[] hdr = new byte[12];
        RtpPacket.WriteHeader(hdr, sequenceNumber: 42, timestamp: 480 * 42, ssrc: ssrc, marker: true, payloadType: RtpPacket.PayloadTypeL16);

        byte[] srtpPacket = srtpOut.Protect(hdr, payloadBe, roc: 0);
        clientUdp.Send(srtpPacket, srtpPacket.Length);

        Assert.True(frameTcs.Task.Wait(TimeSpan.FromSeconds(3)), "Frame SRTP non ricevuto!");
        var rxFrame = frameTcs.Task.Result;
        Assert.Equal((ushort)42, rxFrame.SequenceNumber);
        Assert.True(rxFrame.Marker);
        Assert.Equal(expectedSamples, rxFrame.PcmSamples480);

        // 5. Duplicato (replay) scartato
        clientUdp.Send(srtpPacket, srtpPacket.Length);
        Thread.Sleep(60);
        Assert.True(server.DroppedReplayOrAuth >= 1, "Pacchetto replay non scartato!");

        // 6. Stop pulito
        cts.Cancel();
        try { dtls.Close(); } catch { }
        try { clientUdp.Close(); } catch { }
        try { rxTask.Wait(300); } catch { }
    }

    private sealed class TestDtlsClient : DefaultTlsClient
    {
        private readonly Action<byte[]> _verifyCert;
        private readonly Action<byte[]> _onEkm;

        public TestDtlsClient(BcTlsCrypto crypto, Action<byte[]> verifyCert, Action<byte[]> onEkm)
            : base(crypto)
        {
            _verifyCert = verifyCert;
            _onEkm = onEkm;
        }

        protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();

        protected override int[] GetSupportedCipherSuites() =>
        [
            CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
        ];

        public override IDictionary<int, byte[]> GetClientExtensions()
        {
            var exts = base.GetClientExtensions() ?? new Dictionary<int, byte[]>();
            TlsSrtpUtilities.AddUseSrtpExtension(exts, new UseSrtpData([SrtpProtectionProfile.SRTP_AEAD_AES_128_GCM], []));
            return exts;
        }

        public override void ProcessServerExtensions(IDictionary<int, byte[]> serverExtensions)
        {
            base.ProcessServerExtensions(serverExtensions);
            var srtp = TlsSrtpUtilities.GetUseSrtpExtension(serverExtensions);
            if (srtp is null || !srtp.ProtectionProfiles.Contains(SrtpProtectionProfile.SRTP_AEAD_AES_128_GCM))
                throw new TlsFatalAlert(AlertDescription.illegal_parameter);
        }

        public override TlsAuthentication GetAuthentication() => new PinAuth(_verifyCert);

        public override void NotifyHandshakeComplete()
        {
            base.NotifyHandshakeComplete();
            _onEkm(m_context.ExportKeyingMaterial(ExporterLabel.dtls_srtp, null, 56));
        }

        private sealed class PinAuth(Action<byte[]> verify) : TlsAuthentication
        {
            public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
            {
                verify(serverCertificate.Certificate.GetCertificateAt(0).GetEncoded());
            }

            public TlsCredentials? GetClientCredentials(CertificateRequest certificateRequest) => null;
        }
    }

    private sealed class ClientUdpMux(UdpClient udp, BlockingCollection<byte[]> rxQueue) : DatagramTransport
    {
        public int GetReceiveLimit() => 1450;
        public int GetSendLimit() => 1400;

        public int Receive(byte[] buf, int off, int len, int waitMillis)
        {
            if (!rxQueue.TryTake(out byte[]? pkt, Math.Max(1, waitMillis)))
                throw new SocketException((int)SocketError.TimedOut);
            int copy = Math.Min(len, pkt.Length);
            Buffer.BlockCopy(pkt, 0, buf, off, copy);
            return copy;
        }

        public int Receive(Span<byte> buf, int waitMillis)
        {
            if (!rxQueue.TryTake(out byte[]? pkt, Math.Max(1, waitMillis)))
                throw new SocketException((int)SocketError.TimedOut);
            int copy = Math.Min(buf.Length, pkt.Length);
            pkt.AsSpan(0, copy).CopyTo(buf);
            return copy;
        }

        public void Send(byte[] buf, int off, int len)
        {
            byte[] data = off == 0 && len == buf.Length ? buf : buf[off..(off + len)];
            udp.Send(data, data.Length);
        }

        public void Send(ReadOnlySpan<byte> buf)
        {
            byte[] data = buf.ToArray();
            udp.Send(data, data.Length);
        }

        public void Close() { }
    }
}
